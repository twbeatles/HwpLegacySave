using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HwpSaveHook.Launcher;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Launcher.Tests;

/// <summary>버전 호환: 실행 파일 구조 판정 (원본 Program.cs 1351-1516에서 분리).</summary>
internal static class BuildInspectionTests
{
    public static async Task RunAsync(TestHarness h)
    {
        // --- 버전 호환: 실행 파일 구조 판정 ---
        {
            HwpBuildInfo native = HwpBuildInspector.Inspect(Environment.ProcessPath!);
            h.Check("inspect: native apphost is classified as native", native.Kind == HwpBuildKind.Native && !native.HasCompatibleTarget);

            HwpBuildInfo anyCpu = HwpBuildInspector.Inspect(typeof(SaveHookLauncher).Assembly.Location);
            h.Check("inspect: managed AnyCPU library has no target and is not x86-only",
                anyCpu.Kind == HwpBuildKind.Managed && anyCpu.TargetToken is null && !anyCpu.IsX86 && anyCpu.Mvid is not null);

            h.Check("inspect: garbage bytes are unreadable",
                HwpBuildInspector.InspectImage([0x4D, 0x5A, 0x00]).Kind == HwpBuildKind.Unreadable);

            // ISSUE-001: 변조된 바이너리가 파서 예외를 밖으로 흘리면 안 된다.
            byte[] coreImage = File.ReadAllBytes(typeof(SaveHookLauncher).Assembly.Location);
            bool parserSurvives = true;
            for (int mutation = 0; mutation < 64 && parserSurvives; mutation++)
            {
                byte[] mutated = (byte[])coreImage.Clone();
                mutated[(mutation * 997) % mutated.Length] ^= 0xFF;
                try { HwpBuildInspector.InspectImage(mutated); }
                catch { parserSurvives = false; }
            }
            h.Check("inspect: single-byte mutations never escape the parser", parserSurvives);
            bool truncatedSurvives = true;
            try { HwpBuildInspector.InspectImage(coreImage[..1024]); }
            catch { truncatedSurvives = false; }
            h.Check("inspect: truncated image is unreadable, not fatal",
                truncatedSurvives && HwpBuildInspector.InspectImage(coreImage[..1024]).Kind == HwpBuildKind.Unreadable);

            h.Check("inspect: product names follow the HOffice major version",
                HwpBuildInspector.DescribeProduct("10.0.0.1") == "한글 2018" &&
                HwpBuildInspector.DescribeProduct("11.0.0.2") == "한글 2020" &&
                HwpBuildInspector.DescribeProduct("12.0.0.4645") == "한글 2022" &&
                HwpBuildInspector.DescribeProduct("13.0.0.100") == "한글 2024");

            // 실제 한글 2022가 설치된 PC에서는 실기 빌드로 카탈로그 값을 교차 확인한다.
            string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "HNC", "Office 2022", "HOffice120", "Bin", "Hwp.exe");
            KnownHwpBuild verified = HwpBuildCatalog.Verified.Single(build => build.FileVersion == "12.0.0.4645");
            if (File.Exists(installed) && string.Equals(SaveHookLauncher.TryHashFile(installed), verified.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                HwpBuildInfo real = HwpBuildInspector.Inspect(installed);
                h.Check("inspect: installed Hangul 2022 matches the catalog MVID and token",
                    real.HasCompatibleTarget && real.Mvid == verified.Mvid && real.TargetToken == verified.TargetToken);
                h.Check("inspect: installed Hangul 2022 target body matches the IL fingerprint",
                    real.TargetSemanticsMatch && real.TargetCalls.Contains("IsGovernmentProduct") &&
                    real.TargetCalls.Contains("IsEducationProduct") && real.TargetCalls.Contains("GetUniqueHwpxPath"));
                LaunchPlan realPlan = SaveHookLauncher.CreatePlan(installed, Environment.ProcessPath!, SaveHookLauncher.ProfilerClsid,
                    ClrKind.NetFramework, SaveHookLauncher.DefaultExpectedSha256);
                h.Check("plan: verified build uses verified mode and catalog token",
                    realPlan.Hooked && realPlan.TargetMode == TargetMode.Verified &&
                    realPlan.ProfilerEnvironment[SaveHookLauncher.TargetModeVariable] == "verified" &&
                    realPlan.ProfilerEnvironment[SaveHookLauncher.TargetTokenVariable] == "0x06000244");
                LaunchPlan realPinMismatch = SaveHookLauncher.CreatePlan(installed, Environment.ProcessPath!, SaveHookLauncher.ProfilerClsid,
                    ClrKind.NetFramework, new string('0', 64), allowCompatible: true);
                h.Check("plan: installed build with a wrong explicit pin is refused even with --allow-compatible",
                    !realPinMismatch.Hooked && realPinMismatch.Reason == "expected-hash-mismatch");
            }
            else
            {
                h.Skip("inspect: Hangul 2022 12.0.0.4645 is not installed");
            }

            var compatible = new HwpBuildInfo(HwpBuildKind.Managed, "13.0.0.1", "한글 2024", true, Guid.NewGuid(), "v4.0.30319", 0x06000250, null)
            {
                TargetCalls = ["IsNullOrEmpty", "IsEducationProduct", "GetUniqueHwpxPath"],
            };
            h.Check("structure: compatible build needs opt-in",
                SaveHookLauncher.EvaluateStructure(compatible, "AA", allowCompatible: false) is
                    { Decision: HookDecision.RunWithoutHook, Reason: "compatible-needs-opt-in" });
            h.Check("structure: compatible build hooks after opt-in",
                SaveHookLauncher.EvaluateStructure(compatible, "AA", allowCompatible: true) is
                    { Decision: HookDecision.Hook, Reason: "compatible-signature" });
            h.Check("structure: native build is never hooked",
                SaveHookLauncher.EvaluateStructure(compatible with { Kind = HwpBuildKind.Native, TargetToken = null }, "AA", true) is
                    { Decision: HookDecision.RunWithoutHook, Reason: "native-build-unsupported" });
            h.Check("structure: managed build without the method is not hooked",
                SaveHookLauncher.EvaluateStructure(compatible with { TargetToken = null }, "AA", true) is
                    { Reason: "target-not-found" });
            h.Check("structure: build without the method or any forced-HWPX code opens normally without prompting",
                SaveHookLauncher.EvaluateStructure(compatible with { TargetToken = null, ForcedHwpxCode = false }, "AA", true) is
                    { Decision: HookDecision.RunWithoutHook, Reason: SaveHookLauncher.NoForcedHwpxReason } &&
                SaveHookLauncher.DescribePlan(new LaunchPlan("hwp", false, SaveHookLauncher.NoForcedHwpxReason, null,
                    SaveHookLauncher.ProfilerClsid, null, SaveHookLauncher.DefaultExpectedSha256,
                    new Dictionary<string, string>())).Contains("환경 설정"));
            h.Check("structure: missing method with forced-HWPX traces or unknown traces stays unsupported",
                SaveHookLauncher.EvaluateStructure(compatible with { TargetToken = null, ForcedHwpxCode = true }, "AA", true) is
                    { Reason: "target-not-found" } &&
                SaveHookLauncher.EvaluateStructure(compatible with { TargetToken = null, ForcedHwpxCode = null }, "AA", true) is
                    { Reason: "target-not-found" });

            // 대상 메서드가 없을 때 Hwp.exe와 같은 폴더의 에디션 모듈까지 보고 강제 변환 흔적을 판단한다.
            {
                string dir = h.NewTempDir();
                string hwp = Path.Combine(dir, "Hwp.exe");
                string module = Path.Combine(dir, HwpBuildInspector.EditionModuleName);
                byte[] clean = System.Text.Encoding.ASCII.GetBytes("MZ..HwpFrame..IsTrialProduct..");
                byte[] traced = System.Text.Encoding.ASCII.GetBytes("MZ..HwpFrame..GetUniqueHwpxPath..");
                bool? noModule = HwpBuildInspector.DetectForcedHwpxCode(clean, hwp);
                File.WriteAllBytes(module, System.Text.Encoding.ASCII.GetBytes("HncCertificationProxy IsTrialProduct"));
                bool? cleanModule = HwpBuildInspector.DetectForcedHwpxCode(clean, hwp);
                bool? tracedImage = HwpBuildInspector.DetectForcedHwpxCode(traced, hwp);
                File.WriteAllBytes(module, System.Text.Encoding.ASCII.GetBytes("HncCertificationProxy IsEducationProduct"));
                bool? tracedModule = HwpBuildInspector.DetectForcedHwpxCode(clean, hwp);
                h.Check("forced HWPX: missing edition module is unknown, clean is false, any trace is true",
                    noModule is null && cleanModule == false && tracedImage == true && tracedModule == true);
                h.Check("forced HWPX: marker at the very end and partial marker are handled",
                    HwpBuildInspector.ContainsAnyMarker(System.Text.Encoding.ASCII.GetBytes("xxIsGovernmentProduct")) &&
                    !HwpBuildInspector.ContainsAnyMarker(System.Text.Encoding.ASCII.GetBytes("xxIsGovernmentProduc")) &&
                    !HwpBuildInspector.ContainsAnyMarker([]));
                var withTarget = compatible with { TargetToken = 0x06000001 };
                h.Check("forced HWPX: only builds without the target method are checked",
                    HwpBuildInspector.WithForcedHwpxCheck(withTarget, clean, hwp).ForcedHwpxCode is null &&
                    HwpBuildInspector.WithForcedHwpxCheck(compatible with { TargetToken = null, IsX86 = false }, clean, hwp).ForcedHwpxCode is null &&
                    HwpBuildInspector.WithForcedHwpxCheck(compatible with { TargetToken = null }, clean, hwp).ForcedHwpxCode is not null);

                // 한글 2018 등은 HncOfficeModule100.dll처럼 버전 번호가 붙은 에디션 모듈을 쓴다.
                string versionedDir = h.NewTempDir();
                string versionedHwp = Path.Combine(versionedDir, "Hwp.exe");
                string versionedModule = Path.Combine(versionedDir, "HncOfficeModule100.dll");
                File.WriteAllBytes(versionedModule, System.Text.Encoding.ASCII.GetBytes("HncCertificationProxy IsTrialProduct"));
                bool? cleanVersioned = HwpBuildInspector.DetectForcedHwpxCode(clean, versionedHwp);
                File.WriteAllBytes(versionedModule, System.Text.Encoding.ASCII.GetBytes("HncCertificationProxy IsGovernmentProduct"));
                bool? tracedVersioned = HwpBuildInspector.DetectForcedHwpxCode(clean, versionedHwp);
                string lockedModule = Path.Combine(versionedDir, "HncOfficeModule090.dll");
                using (var locked = new FileStream(lockedModule, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    bool? markerBesideLocked = HwpBuildInspector.DetectForcedHwpxCode(clean, versionedHwp);
                    File.WriteAllBytes(versionedModule, System.Text.Encoding.ASCII.GetBytes("HncCertificationProxy IsTrialProduct"));
                    bool? cleanBesideLocked = HwpBuildInspector.DetectForcedHwpxCode(clean, versionedHwp);
                    h.Check("forced HWPX: unreadable module never hides markers in sibling modules and otherwise stays unknown",
                        markerBesideLocked == true && cleanBesideLocked is null);
                }
                h.Check("forced HWPX: versioned edition modules like HncOfficeModule100.dll are detected",
                    cleanVersioned == false && tracedVersioned == true);
            }

            // 실설치본: 한글 2024 초기 배포본(13.0.0.711)은 기관용 강제 변환 코드가 없다.
            string hwp2024 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "HNC", "Office 2024", "HOffice130", "Bin", "Hwp.exe");
            if (File.Exists(hwp2024) && HwpBuildInspector.TryGetFileVersion(hwp2024) == "13.0.0.711")
            {
                HwpBuildInfo build2024 = HwpBuildInspector.Inspect(hwp2024);
                h.Check("inspect: installed Hangul 2024 13.0.0.711 has no forced-HWPX code",
                    build2024 is { Kind: HwpBuildKind.Managed, IsX86: true, TargetToken: null, ForcedHwpxCode: false });
                LaunchPlan plan2024 = SaveHookLauncher.CreatePlan(hwp2024, Environment.ProcessPath!, SaveHookLauncher.ProfilerClsid,
                    ClrKind.NetFramework, SaveHookLauncher.DefaultExpectedSha256, allowCompatible: true);
                h.Check("plan: installed Hangul 2024 13.0.0.711 opens normally without a normal-mode prompt",
                    !plan2024.Hooked && plan2024.Reason == SaveHookLauncher.NoForcedHwpxReason &&
                    !TransparentRunner.ShouldAskNormalMode(true, plan2024));
            }
            else
            {
                h.Skip("inspect: Hangul 2024 13.0.0.711 is not installed");
            }

            // 실설치본: 한글 2024 13.0.0.4288(2026-11 업데이트)은 대상 메서드가 Hwp.HwpEditorFrame으로 옮겨졌다.
            KnownHwpBuild? catalog4288 = HwpBuildCatalog.Verified.FirstOrDefault(build => build.FileVersion == "13.0.0.4288");
            h.Check("catalog: Hangul 2024 13.0.0.4288 is verified with its HwpEditorFrame token",
                catalog4288 is { TargetToken: 0x0600008D } && catalog4288.Mvid == new Guid("e2943e61-628f-44f5-ba85-699e36a2a293"));
            if (File.Exists(hwp2024) && catalog4288 is not null &&
                string.Equals(SaveHookLauncher.TryHashFile(hwp2024), catalog4288.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                HwpBuildInfo real4288 = HwpBuildInspector.Inspect(hwp2024);
                h.Check("inspect: installed Hangul 2024 13.0.0.4288 finds the target on HwpEditorFrame",
                    real4288.TargetType == "Hwp.HwpEditorFrame" && real4288.HasCompatibleTarget &&
                    real4288.Mvid == catalog4288.Mvid && real4288.TargetToken == catalog4288.TargetToken);
                h.Check("inspect: installed Hangul 2024 13.0.0.4288 target body matches the IL fingerprint",
                    real4288.TargetSemanticsMatch && real4288.TargetCalls.Contains("GetUniqueHwpxPath"));
                LaunchPlan plan4288 = SaveHookLauncher.CreatePlan(hwp2024, Environment.ProcessPath!, SaveHookLauncher.ProfilerClsid,
                    ClrKind.NetFramework, SaveHookLauncher.DefaultExpectedSha256);
                h.Check("plan: installed Hangul 2024 13.0.0.4288 hooks in verified mode without opt-in",
                    plan4288.Hooked && plan4288.Reason == "build-hash-match" && plan4288.TargetMode == TargetMode.Verified &&
                    plan4288.TargetToken == real4288.TargetToken &&
                    plan4288.ProfilerEnvironment[SaveHookLauncher.TargetModeVariable] == "verified" &&
                    plan4288.ProfilerEnvironment[SaveHookLauncher.TargetTokenVariable] == $"0x{catalog4288.TargetToken:X8}");
            }
            else
            {
                h.Skip("inspect: Hangul 2024 13.0.0.4288 is not installed");
            }

            // 실설치본: 한글 2018(10.0.0.14945)은 검증 목록에 등록되어 실험 스위치 없이 verified 모드로 동작한다.
            const string hwp2018 = @"C:\Program Files (x86)\HNC\Office 2018\HOffice100\Bin\Hwp.exe";
            KnownHwpBuild? catalog2018 = HwpBuildCatalog.Verified.FirstOrDefault(build => build.FileVersion == "10.0.0.14945");
            h.Check("catalog: Hangul 2018 10.0.0.14945 is verified with its HwpFrame token",
                catalog2018 is { TargetToken: 0x060007BA } && catalog2018.Mvid == new Guid("6162895f-bfd6-49f9-8f29-9083891a305e"));
            if (File.Exists(hwp2018) && catalog2018 is not null &&
                string.Equals(SaveHookLauncher.TryHashFile(hwp2018), catalog2018.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                HwpBuildInfo real2018 = HwpBuildInspector.Inspect(hwp2018);
                h.Check("inspect: installed Hangul 2018 10.0.0.14945 finds the target on HwpFrame",
                    real2018.TargetType == "Hwp.HwpFrame" && real2018.HasCompatibleTarget &&
                    real2018.TargetToken == catalog2018.TargetToken &&
                    real2018.Mvid == catalog2018.Mvid &&
                    real2018.TargetCalls.Contains("IsGovernmentProduct") &&
                    real2018.TargetCalls.Contains("IsEducationProduct") &&
                    real2018.TargetCalls.Contains("GetUniqueHwpxPath"));
                LaunchPlan plan2018 = SaveHookLauncher.CreatePlan(hwp2018, Environment.ProcessPath!, SaveHookLauncher.ProfilerClsid,
                    ClrKind.NetFramework, SaveHookLauncher.DefaultExpectedSha256);
                h.Check("plan: installed Hangul 2018 10.0.0.14945 hooks in verified mode without opt-in",
                    plan2018.Hooked && plan2018.Reason == "build-hash-match" && plan2018.TargetMode == TargetMode.Verified &&
                    plan2018.ProfilerEnvironment[SaveHookLauncher.TargetTokenVariable] == "0x060007BA");
            }
            else
            {
                h.Skip("inspect: Hangul 2018 10.0.0.14945 is not installed");
            }

            h.Check("inspect: the 2022 type name is searched first and the 2024 type name is also searched",
                HwpBuildInspector.TargetTypeNames.SequenceEqual(["HwpFrame", "HwpEditorFrame"]));

            // 런처 카탈로그와 프로파일러 Target.h가 같은 빌드·타입을 가리켜야 한다(어긋나면 verified 실행이 조용히 미적용된다).
            string? targetHeader = null;
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && targetHeader is null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "private", "save-hook", "profiler", "Target.h");
                if (File.Exists(candidate)) targetHeader = candidate;
            }
            if (targetHeader is not null)
            {
                string header = File.ReadAllText(targetHeader).Replace(" ", "");
                bool everyBuildListed = HwpBuildCatalog.Verified.All(build =>
                {
                    string[] parts = build.Mvid.ToString("D").ToUpperInvariant().Split('-');
                    string mvid = $"{{{{0x{parts[0]},0x{parts[1]},0x{parts[2]},{{" +
                        string.Join(",", Enumerable.Range(0, 8).Select(i =>
                            "0x" + (parts[3] + parts[4]).Substring(i * 2, 2))) + $"}}}},0x{build.TargetToken:X8}}}";
                    return header.Contains(mvid, StringComparison.OrdinalIgnoreCase);
                });
                bool typesListed = HwpBuildInspector.TargetTypeNames.All(name => header.Contains($"L\"{HwpBuildInspector.TargetTypeNamespace}.{name}\""));
                h.Check("catalog: profiler Target.h lists every verified MVID/token and target type", everyBuildListed && typesListed);
            }
            else
            {
                h.Skip("catalog: profiler/Target.h not found next to the test output");
            }
            h.Check("structure: same signature without edition check and HWPX path is not hooked",
                SaveHookLauncher.EvaluateStructure(compatible with { TargetCalls = ["IsNullOrEmpty", "EndsWith"] }, "AA", true) is
                    { Decision: HookDecision.RunWithoutHook, Reason: "target-semantics-differ" });
            h.Check("structure: government edition check also satisfies the fingerprint",
                SaveHookLauncher.EvaluateStructure(compatible with { TargetCalls = ["IsGovernmentProduct", "GetUniqueHwpxPath"] }, "AA", true) is
                    { Reason: "compatible-signature" });
            // ISSUE-001: 호출은 같아도 순서가 뒤바뀌면(검증 전 경로 생성 등) 의미가 다를 수 있어 거부한다.
            h.Check("structure: edition check after the unique path is not hooked",
                SaveHookLauncher.EvaluateStructure(compatible with { TargetCalls = ["GetUniqueHwpxPath", "IsEducationProduct"] }, "AA", true) is
                    { Decision: HookDecision.RunWithoutHook, Reason: "target-semantics-differ" });
            h.Check("structure: unique path without any edition check is not hooked",
                SaveHookLauncher.EvaluateStructure(compatible with { TargetCalls = ["IsNullOrEmpty", "GetUniqueHwpxPath"] }, "AA", true) is
                    { Decision: HookDecision.RunWithoutHook, Reason: "target-semantics-differ" });
            h.Check("structure: ordered fingerprint still accepts the verified shape",
                HwpBuildInspector.MatchesSemantics(["IsNullOrEmpty", "IsEducationProduct", "GetUniqueHwpxPath"]) &&
                HwpBuildInspector.MatchesSemantics(["IsGovernmentProduct", "GetUniqueHwpxPath"]) &&
                !HwpBuildInspector.MatchesSemantics(["GetUniqueHwpxPath", "IsGovernmentProduct"]));
            h.Check("structure: AnyCPU build is not hooked by the x86 profiler",
                SaveHookLauncher.EvaluateStructure(compatible with { IsX86 = false }, "AA", true) is
                    { Decision: HookDecision.RunWithoutHook, Reason: "unsupported-architecture" });
            // 감사 갭: 대상 메서드가 있어도 64비트면 사유가 target-not-found가 아니라 아키텍처여야 한다.
            h.Check("structure: 64-bit build with the target method reports architecture, not a missing method",
                SaveHookLauncher.EvaluateStructure(
                    compatible with { IsX86 = false, TargetCalls = ["IsEducationProduct", "GetUniqueHwpxPath"] },
                    "AA", true) is { Decision: HookDecision.RunWithoutHook, Reason: "unsupported-architecture" } &&
                SaveHookLauncher.DescribePlan(new LaunchPlan("hwp", false, "unsupported-architecture", null,
                    SaveHookLauncher.ProfilerClsid, null, SaveHookLauncher.DefaultExpectedSha256,
                    new Dictionary<string, string>())).Contains("64비트"));

            const int pid = 77;
            string line = $"2026-11-27 10:00:00.000 [pid {pid}] ReJITState: token=0x06000250 state=";
            h.Check("ReJIT: custom target token is tracked",
                RejitLog.ReadStatus([line + "il-installed", line + "compiled"], pid, 0x06000250) == RejitStatus.Applied &&
                RejitLog.ReadStatus([line + "il-installed", line + "compiled"], pid) == RejitStatus.NotObserved);

            h.Check("ReJIT: reused PID does not inherit an older failed record",
                RejitLog.ReadStatusForStart([line + "failed"], pid, 0x06000250, new DateTime(2026, 11, 27, 10, 1, 0))
                    == RejitStatus.NotObserved);
            bool denied = false;
            try { SaveHookLauncher.ValidateTransparentState(true, RunningHangulState.Unknown, null); }
            catch (HangulAlreadyRunningException) { denied = true; }
            h.Check("transparent: unreadable state requires explicit approval", denied);
            SaveHookLauncher.ValidateTransparentState(true, RunningHangulState.Unknown, RunningHangulState.Unknown);
            h.Check("transparent: approval for unreadable state does not cover a newly failed instance",
                RejectsLaunch(() => SaveHookLauncher.ValidateTransparentState(true, RunningHangulState.SomeUnhooked, RunningHangulState.Unknown)));

            // ISSUE-001: 다른 런처가 막 띄운 한글은 프로파일러·ReJIT 기록 전이라 미적용처럼 보인다.
            bool startingSignalled = false;
            try { SaveHookLauncher.ValidateTransparentState(true, RunningHangulState.SomeUnhooked, null, hangulStarting: true); }
            catch (HangulStartingException) { startingSignalled = true; }
            catch (HangulAlreadyRunningException) { }
            h.Check("transparent: a just-started Hangul asks the caller to wait instead of refusing", startingSignalled);
            h.Check("transparent: an older unhooked Hangul is still refused",
                RejectsLaunch(() => SaveHookLauncher.ValidateTransparentState(true, RunningHangulState.SomeUnhooked, null, hangulStarting: false)));
            bool otherInstallationRefused = false;
            try { SaveHookLauncher.ValidateTransparentState(true, RunningHangulState.OtherInstallation, null, hangulStarting: true); }
            catch (HangulStartingException) { }
            catch (HangulAlreadyRunningException) { otherInstallationRefused = true; }
            h.Check("transparent: another installation is refused even while it starts", otherInstallationRefused);
            bool unhookedAllowed = true;
            try { SaveHookLauncher.ValidateTransparentState(false, RunningHangulState.OtherInstallation, null); }
            catch (HangulAlreadyRunningException) { unhookedAllowed = false; }
            h.Check("transparent: a normal-mode launch is not refused for another installation", unhookedAllowed);

            {
                var states = new Queue<RunningHangulState>([RunningHangulState.SomeUnhooked, RunningHangulState.Unknown, RunningHangulState.Pending]);
                int reads = 0;
                RunningHangulState settled = HangulProcesses.WaitForSettledState(() => { reads++; return states.Dequeue(); },
                    () => true, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(1));
                h.Check("settle: waits through the start-up window until the request is accepted",
                    settled == RunningHangulState.Pending && reads == 3);

                int oldReads = 0;
                RunningHangulState old = HangulProcesses.WaitForSettledState(() => { oldReads++; return RunningHangulState.SomeUnhooked; },
                    () => false, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(1));
                h.Check("settle: an instance outside the start-up window is reported at once",
                    old == RunningHangulState.SomeUnhooked && oldReads == 1);

                var watch = Stopwatch.StartNew();
                RunningHangulState stuck = HangulProcesses.WaitForSettledState(() => RunningHangulState.Unknown,
                    () => true, TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(10));
                h.Check("settle: the wait is bounded and returns the last observed state",
                    stuck == RunningHangulState.Unknown && watch.Elapsed < TimeSpan.FromSeconds(3));

                bool settleCanceled = false;
                using var settleCancel = new CancellationTokenSource();
                settleCancel.Cancel();
                try { HangulProcesses.WaitForSettledState(() => RunningHangulState.Unknown, () => true,
                    TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(1), settleCancel.Token); }
                catch (OperationCanceledException) { settleCanceled = true; }
                h.Check("settle: cancellation stops the wait", settleCanceled);
            }

            bool RejectsLaunch(Action launch)
            {
                try { launch(); return false; }
                catch (HangulAlreadyRunningException) { return true; }
            }
            string settings = h.NewTempDir();
            try
            {
                h.Check("settings: compatible mode defaults to off", !SaveHookSettings.ReadCompatibleEnabled(settings));
                SaveHookSettings.WriteCompatibleEnabled(true, settings);
                h.Check("settings: compatible mode persists", SaveHookSettings.ReadCompatibleEnabled(settings));
            }
            finally
            {
                try { Directory.Delete(settings, recursive: true); } catch { /* best effort */ }
            }
        }

                await Task.CompletedTask;
    }
}
