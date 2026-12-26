using System;
using System.IO;
using System.ComponentModel;
using HwpSaveHook.Launcher.Inspection;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Platform;

/// <summary>
/// GUI [저장 자가 진단…]과 같은 검사. 고른 .hwp의 복사본을 HWP 저장 고정으로 열고,
/// 사용자가 저장하고 한글을 닫으면 결과를 판정한다. 원본은 바뀌지 않는다.
/// 종료 코드: 0 통과, 3 저장하지 않음, 4 HWPX로 바뀜(변환 감지 포함), 5 적용 불가·판정 불가, 2 사용법 오류.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SelfTestCommand
{
    internal const string Usage =
        "       hwp-save-hook self-test --file DOCUMENT.hwp [--hwp PATH] [--profiler DLL] [--work-dir DIR] [--json-out FILE] [--allow-compatible]";

    public static int Run(string[] args)
    {
        string? file = null, hwp = null, profiler = null, workDir = null, jsonOut = null;
        bool allowCompatible = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--allow-compatible")
            {
                allowCompatible = true;
                continue;
            }
            if (args[i] is not ("--file" or "--hwp" or "--profiler" or "--work-dir" or "--json-out") || i + 1 == args.Length ||
                string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("Usage:\n" + Usage);
                return 2;
            }
            string value = args[++i];
            switch (args[i - 1])
            {
                case "--file": file = value; break;
                case "--hwp": hwp = value; break;
                case "--profiler": profiler = value; break;
                case "--work-dir": workDir = value; break;
                default: jsonOut = value; break;
            }
        }
        if (file is null)
        {
            Console.Error.WriteLine("Usage:\n" + Usage);
            return 2;
        }

        if (jsonOut is not null)
        {
            try
            {
                jsonOut = Path.GetFullPath(jsonOut);
                file = Path.GetFullPath(file);
                EnsureSeparateOutput(file, jsonOut);
            }
            catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException
                                          or UnauthorizedAccessException or SecurityException)
            {
                InstallDiagnostics.WriteJson(new JsonObject
                {
                    ["command"] = "self-test", ["status"] = "invalid-output", ["error"] = error.Message,
                });
                return 2;
            }
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, cancelArgs) =>
        {
            cancelArgs.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        LaunchPlan? plan = null;
        SelfTestSnapshot? snapshot = null;
        try
        {
            string? settings = SettingsCommands.GetSettingsDirectory();
            bool compatible = allowCompatible || SaveHookSettings.ReadCompatibleEnabled(settings);
            var resolved = HwpInstallations.InspectWithTimeoutAsync<(LaunchPlan? Plan, string? ErrorStatus, string? ErrorNote)>(token =>
            {
                string? path;
                if (hwp is not null)
                {
                    path = HwpInstallations.FindPreferred(hwp, token, settings, profiler);
                }
                else
                {
                    var (selected, automatic) = SaveHookSettings.ReadPathPreference(settings);
                    if (selected is not null)
                    {
                        path = HwpInstallations.TryValidateSavedPath(selected, token);
                        if (path is null)
                        {
                            return (null, "configured-hwp-missing",
                                $"Configured Hwp.exe was not found: {selected}. Pass --hwp PATH or update the configured path.");
                        }
                    }
                    else
                    {
                        var found = HwpInstallations.FindAll(token);
                        if (HwpInstallations.RequiresPathChoice(found, automatic))
                        {
                            return (null, "multiple-installations",
                                "Multiple Hangul installations found and no preferred path is configured. Pass --hwp PATH.");
                        }
                        path = HwpInstallations.ChoosePreferred(found, token, settings, profiler);
                    }
                }
                token.ThrowIfCancellationRequested();
                return path is null
                    ? (null, null, null)
                    : (SaveHookLauncher.CreateUserPlan(path, forceRunWithoutHook: false,
                        allowCompatible: compatible, profilerDllPath: profiler, settingsDirectory: settings), null, null);
            }, cancellationToken: cts.Token).GetAwaiter().GetResult();

            if (resolved.ErrorStatus is not null)
            {
                EmitJson(new JsonObject
                {
                    ["command"] = "self-test",
                    ["status"] = resolved.ErrorStatus,
                    ["error"] = resolved.ErrorNote,
                }, file, jsonOut);
                return 5;
            }
            plan = resolved.Plan;
            if (plan is null)
            {
                EmitJson(new JsonObject
                {
                    ["command"] = "self-test", ["status"] = "hwp-not-found", ["note"] = "No readable Hwp.exe found. Pass --hwp PATH.",
                }, file, jsonOut);
                return 3;
            }

            // 적용할 수 없는 빌드이거나 한글이 실행 중이면 문서 사본을 만들지 않는다.
            SelfTestOutcome? blocked = SaveSelfTest.CheckCanStart(plan);
            SelfTestOutcome outcome;
            if (blocked is not null)
            {
                outcome = blocked;
            }
            else
            {
                snapshot = SaveSelfTest.Prepare(file, workDir);
                Console.Error.WriteLine($"Opened a copy of the document: {snapshot.CopyPath}");
                Console.Error.WriteLine("Edit it a little, save it (Ctrl+S), then close Hangul. Waiting...");
                // 자식 Hwp.exe(HncOfficeEngine.dll 등)의 stdout/stderr 출력을 별도 파이프로 격리해 JSON 출력 오염을 막는다.
                outcome = SaveSelfTest.RunAsync(plan, snapshot, ResolveInstallDirectory(plan.ProfilerPath),
                        cancellationToken: cts.Token, isolateConsole: true)
                    .GetAwaiter().GetResult();
            }
            EmitJson(new JsonObject
            {
                ["command"] = "self-test",
                ["status"] = outcome.Verdict switch
                {
                    SelfTestVerdict.Passed => "passed",
                    SelfTestVerdict.NotSaved => "not-saved",
                    SelfTestVerdict.ConvertedToHwpx => "converted-to-hwpx",
                    SelfTestVerdict.ConversionObserved => "conversion-observed",
                    SelfTestVerdict.NotHooked => "not-hooked",
                    SelfTestVerdict.HookNotReached => "hook-not-reached",
                    _ => "unknown",
                },
                ["hwp"] = plan.HwpPath,
                ["build"] = plan.BuildLabel,
                ["reason"] = plan.Reason,
                // 통과하거나 시작하지 않았으면 사본을 지우므로 남은 경우에만 경로를 알린다.
                ["copy"] = snapshot is not null && File.Exists(snapshot.CopyPath) ? snapshot.CopyPath : null,
                ["evidence"] = outcome.EvidencePath,
                ["note"] = outcome.Message,
            }, file, jsonOut);
            return outcome.ExitCode;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            TryWriteJsonOut(new JsonObject
            {
                ["command"] = "self-test",
                ["status"] = "canceled",
                ["hwp"] = plan?.HwpPath,
                ["build"] = plan?.BuildLabel,
                ["copy"] = snapshot is not null && File.Exists(snapshot.CopyPath) ? snapshot.CopyPath : null,
                ["note"] = LauncherWindowController.SelfTestCanceledMessage,
            }, file, jsonOut);
            return 5;
        }
        catch (HangulAlreadyRunningException error)
        {
            TryWriteJsonOut(new JsonObject { ["command"] = "self-test", ["status"] = "already-running", ["error"] = error.Message }, file, jsonOut);
            return 5;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                      or SecurityException or TimeoutException or ArgumentException or Win32Exception or InvalidOperationException)
        {
            TryWriteJsonOut(new JsonObject { ["command"] = "self-test", ["status"] = "failed", ["error"] = error.Message }, file, jsonOut);
            return 5;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static void TryWriteJsonOut(JsonNode node, string file, string? jsonOut)
    {
        try { EmitJson(node, file, jsonOut); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            InstallDiagnostics.WriteJson(node);
        }
    }

    private static void EnsureSeparateOutput(string input, string output)
    {
        if (string.IsNullOrEmpty(Path.GetFileName(output)) || Directory.Exists(output))
            throw new IOException("--json-out must be a file path.");
        if (FileIdentity.SameFile(input, output))
            throw new IOException("--json-out must not refer to the input document.");
    }

    private static void EmitJson(JsonNode node, string file, string? jsonOut)
    {
        if (!string.IsNullOrWhiteSpace(jsonOut))
        {
            string full = Path.GetFullPath(jsonOut);
            string directory = Path.GetDirectoryName(full)!;
            Directory.CreateDirectory(directory);
            string serialized = node.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }) + Environment.NewLine;
            // Never truncate the destination. Recheck aliases after the interactive wait.
            string pending = Path.Combine(directory, $".self-test-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(pending, serialized, new UTF8Encoding(false));
                EnsureSeparateOutput(file, full);
                File.Move(pending, full, overwrite: true);
            }
            finally
            {
                try { File.Delete(pending); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        InstallDiagnostics.WriteJson(node);
    }

    /// <summary>
    /// 프로파일러가 GUI 배포 폴더(<c>&lt;dir&gt;\profiler\HwpSaveHookProfiler.dll</c>) 안에 있을 때만
    /// 그 배포 폴더의 업데이트 잠금을 잡는다. CLI 빌드 출력 폴더에는 잠금 파일을 만들지 않는다.
    /// </summary>
    internal static string? ResolveInstallDirectory(string? profilerPath)
    {
        if (string.IsNullOrWhiteSpace(profilerPath)) return null;
        try
        {
            string? profilerDir = Path.GetDirectoryName(Path.GetFullPath(profilerPath));
            if (profilerDir is null ||
                !string.Equals(Path.GetFileName(profilerDir), "profiler", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            string? installDir = Path.GetDirectoryName(profilerDir);
            if (installDir is null) return null;
            return File.Exists(Path.Combine(installDir, "HwpSaveHook.exe")) ? installDir : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
