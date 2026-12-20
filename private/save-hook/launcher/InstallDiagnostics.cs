using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using HwpSaveHook.Launcher;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

/// <summary>설치 목록·빌드 진단 명령. LauncherCli에서 분리.</summary>
internal static class InstallDiagnostics
{
        /// <summary>이 PC에서 찾은 한글 설치본을 모두 나열하고, 자동 선택될 설치본을 표시한다.</summary>
        internal static int ListInstallations()
        {
            string? settings;
            try { settings = SettingsCommands.GetSettingsDirectory(); }
            catch (ArgumentException error)
            {
                Console.Error.WriteLine(error.Message);
                return 2;
            }
            try
            {
                var (output, count) = HwpInstallations.InspectWithTimeoutAsync(token => ReadInstallations(token, settings), TimeSpan.FromSeconds(20))
                    .GetAwaiter().GetResult();
                WriteJson(output);
                return count == 0 ? 3 : 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or TimeoutException
                                          or ArgumentException or InvalidDataException or NotSupportedException)
            {
                // 손상된 실행 파일의 파서 실패(ArgumentException 등)도 진단 코드로 반환한다.
                WriteJson(new JsonObject { ["status"] = "inspection-failed", ["error"] = error.Message });
                return 5;
            }
        }

        /// <summary>
        /// 배포 폴더(x86 프로파일러가 함께 배치된 환경)에서는 실제 x64 프로파일러 DLL 존재 여부를 따르고,
        /// 프로파일러가 배치되지 않은 개발용 CLI 출력 폴더에서는 구조 진단이 GUI [빌드 정보 복사]와 일치하도록 true로 본다.
        /// </summary>
        private static bool HasX64ProfilerForDiagnostics() =>
            SaveHookLauncher.HasX64Profiler() || !File.Exists(SaveHookLauncher.DefaultProfilerPath);

        private static (JsonObject Output, int Count) ReadInstallations(CancellationToken token, string? settings)
        {
            string? configuredPath = SaveHookSettings.ReadSelectedPathRaw(settings);
            IReadOnlyList<KnownHwpBuild> distributedBuilds = SignedBuildCatalog.LoadCachedBuilds(settings);
            var all = HwpInstallations.FindAll(token);
            string? preferred = HwpInstallations.ChoosePreferred(all, token, settings, distributedBuilds: distributedBuilds);
            string? configured = configuredPath is null ? null : HwpInstallations.TryValidateSavedPath(configuredPath, token);
            if (configured is not null && !all.Contains(configured, StringComparer.OrdinalIgnoreCase))
                all = all.Concat(new[] { configured }).ToArray();
            var items = new JsonArray();
            foreach (string path in all)
            {
                token.ThrowIfCancellationRequested();
                string? hash = SaveHookLauncher.TryHashFile(path);
                token.ThrowIfCancellationRequested();
                KnownHwpBuild? known = HwpBuildCatalog.Find(hash);
                HwpBuildInfo build = HwpBuildInspector.Inspect(path);
                KnownHwpBuild? distributed = known is null && hash is not null
                    ? distributedBuilds.FirstOrDefault(entry => string.Equals(entry.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                    : null;
                bool distributedMatch = distributed is not null && SaveHookLauncher.MatchesDistributed(build, distributed);
                items.Add(new JsonObject
                {
                    ["hwp"] = path,
                    ["selected"] = string.Equals(path, preferred, StringComparison.OrdinalIgnoreCase),
                    ["manuallySelected"] = string.Equals(path, configured, StringComparison.OrdinalIgnoreCase),
                    ["product"] = known?.Product ?? (distributedMatch ? distributed!.Product : null) ?? build.ProductName,
                    ["fileVersion"] = build.FileVersion,
                    ["verified"] = known is not null,
                    ["distributedCatalog"] = distributedMatch,
                    ["kind"] = build.Kind.ToString().ToLowerInvariant(),
                    ["compatible"] = build.HasCompatibleTarget,
                    ["reason"] = known is not null ? "build-hash-match" :
                        distributedMatch ? SaveHookLauncher.CatalogHashMatchReason :
                        SaveHookLauncher.EvaluateStructure(build, hash, allowCompatible: false,
                            x64ProfilerAvailable: HasX64ProfilerForDiagnostics()).Reason,
                    ["error"] = build.Error,
                });
            }
            var automation = new JsonObject();
            foreach (var (view, path) in HwpInstallations.GetAutomationServers())
            {
                token.ThrowIfCancellationRequested();
                automation[view.ToString()] = new JsonObject
                {
                    ["hwp"] = path,
                    ["exists"] = File.Exists(path),
                };
            }
            return (new JsonObject
            {
                ["count"] = all.Count,
                ["configuredPath"] = configuredPath,
                ["configuredPathUsable"] = configuredPath is null ? null : JsonValue.Create(configured is not null),
                ["installations"] = items,
                ["automation"] = automation,
            }, all.Count);
        }

        /// <summary>새 한글 빌드를 카탈로그에 추가할 때 필요한 값을 출력한다. 실행 파일은 읽기만 한다.</summary>
        internal static int Inspect(string? hwp)
        {
            string? settings;
            try { settings = SettingsCommands.GetSettingsDirectory(); }
            catch (ArgumentException error)
            {
                Console.Error.WriteLine(error.Message);
                return 2;
            }
            JsonObject? output;
            try
            {
                output = HwpInstallations.InspectWithTimeoutAsync(token =>
                {
                    string? path = HwpInstallations.FindPreferred(hwp, token, settings);
                    return path is null ? null : InspectBuild(path, settings, token);
                })
                    .GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine(error.Message);
                return 2;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or TimeoutException)
            {
                WriteJson(new JsonObject { ["status"] = "inspection-failed", ["error"] = error.Message });
                return 5;
            }
            if (output is null)
            {
                WriteJson(new JsonObject { ["status"] = "hwp-not-found", ["note"] = "No readable Hwp.exe found. Pass --hwp PATH." });
                return 3;
            }

            WriteJson(output);
            return 0;
        }

        private static JsonObject InspectBuild(string path, string? settings, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string? hash = SaveHookLauncher.TryHashFile(path);
            token.ThrowIfCancellationRequested();
            HwpBuildInfo build = HwpBuildInspector.Inspect(path);
            KnownHwpBuild? known = HwpBuildCatalog.Find(hash);
            KnownHwpBuild? distributed = known is null && hash is not null
                ? SignedBuildCatalog.LoadCachedBuilds(settings).FirstOrDefault(entry =>
                    string.Equals(entry.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                : null;
            bool distributedMatch = distributed is not null && SaveHookLauncher.MatchesDistributed(build, distributed);
            // 구조 판정을 통과한 빌드면 검증 목록 세 곳(온라인 목록 원본·C# 목록·Target.h)에 넣을 줄을 만들어 준다.
            // N-1: GUI [빌드 정보 복사]와 같은 조립(BuildReport)을 쓴다.
            KnownHwpBuild? entry = BuildReport.BuildCatalogEntry(hash, build,
                BuildReport.ResolveProductName(known, build));
            JsonObject? catalogEntry = entry is null ? null : new JsonObject
            {
                ["source"] = SignedBuildCatalog.FormatEntry(entry),
                ["csharp"] = HwpBuildCatalog.FormatCSharpEntry(entry),
                ["targetH"] = HwpBuildCatalog.FormatProfilerEntry(entry),
            };
            return new JsonObject
            {
                ["hwp"] = path,
                ["sha256"] = hash,
                ["fileVersion"] = build.FileVersion,
                ["product"] = known?.Product ?? (distributedMatch ? distributed!.Product : null) ?? build.ProductName,
                ["kind"] = build.Kind.ToString().ToLowerInvariant(),
                ["x86"] = build.IsX86,
                ["architecture"] = build.Architecture.ToString().ToLowerInvariant(),
                ["managed64"] = build.Is64BitManaged,
                ["appHostAssembly"] = build.AppHostAssemblyPath,
                ["runtime"] = build.RuntimeVersion,
                ["mvid"] = build.Mvid?.ToString(),
                ["targetMethod"] = build.TargetType is string targetType
                    ? $"{targetType}::{HwpBuildInspector.TargetMethodName}"
                    : $"{HwpBuildInspector.TargetTypeNamespace}.{{{string.Join(",", HwpBuildInspector.TargetTypeNames)}}}::{HwpBuildInspector.TargetMethodName}",
                ["targetToken"] = build.TargetToken is int targetToken ? $"0x{targetToken:X8}" : null,
                ["targetFoundByScan"] = build.TargetFoundByScan,
                ["additionalConversionCallers"] = new JsonArray(build.AdditionalConversionCallers
                    .Select(caller => (JsonNode?)JsonValue.Create(caller)).ToArray()),
                ["verified"] = known is not null,
                ["distributedCatalog"] = distributedMatch,
                ["targetCalls"] = new JsonArray(build.TargetCalls.Select(call => (JsonNode?)JsonValue.Create(call)).ToArray()),
                ["targetSemanticsMatch"] = build.TargetSemanticsMatch,
                ["compatible"] = build.HasCompatibleTarget,
                ["forcedHwpxCode"] = build.ForcedHwpxCode,
                ["reason"] = known is not null ? "build-hash-match" :
                    distributedMatch ? SaveHookLauncher.CatalogHashMatchReason :
                    SaveHookLauncher.EvaluateStructure(build, hash, allowCompatible: false,
                        x64ProfilerAvailable: HasX64ProfilerForDiagnostics()).Reason,
                ["error"] = build.Error,
                ["catalogEntry"] = catalogEntry,
            };
        }

        internal static JsonObject ToJson(IReadOnlyDictionary<string, string> map)
        {
            var node = new JsonObject();
            foreach ((string key, string value) in map)
            {
                node[key] = value;
            }

            return node;
        }

        internal static void WriteJson(JsonNode node) =>
            Console.WriteLine(node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
}
