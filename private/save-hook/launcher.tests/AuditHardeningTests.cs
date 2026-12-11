using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Launcher.Tests;

/// <summary>감사 후속 보강(ISSUE-001~007, HTTPS 매 홉 검증, HWPX 잠금 안내, GUI 컨트롤러) 회귀·동시성 테스트.</summary>
internal static class AuditHardeningTests
{
    public static async Task RunAsync(TestHarness h)
    {
        // --- ISSUE-001: 비표준 파일 연결 명령 파싱 및 Path.GetFileName 안전성 ---
        {
            string cmdWrapper = "cmd /c \"C:\\Program Files\\SomeApp\\viewer.exe\" \"%1\"";
            string? parsed = WindowsIntegration.CommandExecutable(cmdWrapper);
            h.Check("assoc parse: unquoted command with quoted .exe arg stops before quote",
                string.Equals(parsed, "cmd", StringComparison.OrdinalIgnoreCase));
            h.Check("assoc parse: unquoted Hangul path with spaces still extracts Hwp.exe",
                string.Equals(
                    WindowsIntegration.CommandExecutable(@"C:\Program Files (x86)\HNC\Office 2022\HOffice120\Bin\Hwp.exe ""%1"""),
                    @"C:\Program Files (x86)\HNC\Office 2022\HOffice120\Bin\Hwp.exe",
                    StringComparison.OrdinalIgnoreCase));

            bool noThrow = true;
            foreach (string malformed in new[] { cmdWrapper, "foo|bar.exe \"%1\"", "app<1>.exe --open \"%1\"", "\"unterminated" })
            {
                try
                {
                    if (WindowsIntegration.IsHangulCommand(malformed) ||
                        WindowsIntegration.IsWrapperCommand(malformed) ||
                        WindowsIntegration.ClassifyWrapperCommand(malformed, @"C:\Tools\HwpSaveHook.exe") != IntegrationStatus.Disabled)
                    {
                        noThrow = false;
                    }
                }
                catch (Exception)
                {
                    noThrow = false;
                }
            }
            h.Check("assoc parse: malformed shell commands return false/Disabled without throwing", noThrow);
        }

        // --- ISSUE-002: 종료된 프로세스 모듈 조회 분리 ---
        {
            int exitedPid;
            using (Process child = h.StartSelf("--self-sleep"))
            {
                exitedPid = child.Id;
                if (!child.HasExited) child.Kill();
                child.WaitForExit(5000);
            }
            HangulProcesses.ModuleLookupResult lookup = HangulProcesses.LookupModule(exitedPid, HangulProcesses.ProfilerModuleName, out _);
            h.Check("process lookup: an exited PID reports ProcessExited instead of Unavailable",
                lookup == HangulProcesses.ModuleLookupResult.ProcessExited);
        }

        // --- ISSUE-003: 업데이트 실행 파일명 대소문자 무시 및 이름 변경 사전 차단 ---
        {
            h.Check("update filename: lowercase hwpsavehook.exe is accepted",
                UpdateInstaller.IsExpectedLauncherExecutable(@"C:\Tools\hwpsavehook.exe") &&
                UpdateInstaller.IsExpectedLauncherExecutable(@"C:\Tools\HWPSAVEHOOK.EXE"));
            h.Check("update filename: renamed copy is rejected",
                !UpdateInstaller.IsExpectedLauncherExecutable(@"C:\Tools\HwpSaveHook (1).exe"));

            UpdatePreflightResult renamed = LauncherWindowController.ValidateUpdatePreflight(
                @"C:\Tools\HwpSaveHook (1).exe", _ => true, _ => 0);
            h.Check("update preflight: renamed executable stops before download and opens releases",
                renamed.Outcome == UpdatePreflightOutcome.InvalidExecutableName && renamed.OpenReleasesPage);

            UpdatePreflightResult readOnly = LauncherWindowController.ValidateUpdatePreflight(
                @"C:\Program Files\HwpSaveHook\HwpSaveHook.exe", _ => false, _ => 0);
            h.Check("update preflight: read-only directory reports ReadOnlyDirectory",
                readOnly.Outcome == UpdatePreflightOutcome.ReadOnlyDirectory && readOnly.OpenReleasesPage);

            UpdatePreflightResult otherRunning = LauncherWindowController.ValidateUpdatePreflight(
                @"C:\Tools\HwpSaveHook\HwpSaveHook.exe", _ => true, _ => 1);
            h.Check("update preflight: other running launcher blocks update without opening releases",
                otherRunning.Outcome == UpdatePreflightOutcome.OtherLauncherRunning && !otherRunning.OpenReleasesPage);

            UpdatePreflightResult ready = LauncherWindowController.ValidateUpdatePreflight(
                @"C:\Tools\HwpSaveHook\hwpsavehook.exe", _ => true, _ => 0);
            h.Check("update preflight: valid writable install with lowercase filename is Ready",
                ready.Outcome == UpdatePreflightOutcome.Ready);
        }

        // --- ISSUE-004: 프로파일러 검증 실패 상태 즉시 판정 및 관찰 종료 ---
        {
            string[] lines =
            [
                "2026-12-06 01:00:00.100 [pid 4242] ModuleLoadFinished: Hwp.exe MVID or target token is not in the verified list.",
                "2026-12-06 01:00:00.101 [pid 4242] ReJITState: token=0x06000244 state=failed"
            ];
            RejitStatus status = RejitLog.ReadStatus(lines, 4242, 0x06000244);
            h.Check("profiler failure: verify-failure ReJITState resolves immediately to Failed and stops observing",
                status == RejitStatus.Failed && !LauncherWindowController.ShouldContinueObserving(status));
        }

        // --- ISSUE-005: WaitForParent 종료 경합 처리 ---
        {
            int pid;
            long startTicks;
            using (Process child = h.StartSelf("--self-sleep"))
            {
                pid = child.Id;
                startTicks = child.StartTime.ToUniversalTime().Ticks;
                if (!child.HasExited) child.Kill();
                child.WaitForExit(5000);
            }
            bool returnedCleanly = true;
            try { UpdateInstaller.WaitForParent(pid, startTicks, TimeSpan.FromSeconds(2)); }
            catch (Exception) { returnedCleanly = false; }
            h.Check("update wait: WaitForParent returns cleanly for an already-exited parent", returnedCleanly);
        }

        // --- ISSUE-006: ReplaceFileW 일시 오류 분류 및 설정 동시 읽기/쓰기 ---
        {
            bool detectsReplaceErrors = true;
            foreach (int code in new[] { 2, 32, 80, 183, 1175, 1176, 1177 })
            {
                var error = new IOException("transient", unchecked((int)(0x80070000 | (uint)code)));
                if (!SaveHookSettings.IsTransientReplaceError(error)) detectsReplaceErrors = false;
            }
            h.Check("settings atomic: ReplaceFileW transient Win32 codes (1175-1177) are retried", detectsReplaceErrors);

            // 간헐 실패의 원인(읽는 쪽이 삭제 공유를 열지 않아 교체가 막힘)을 결정적으로 고정한다.
            string heldDir = h.NewTempDir();
            try
            {
                SaveHookSettings.WriteHookEnabled(true, heldDir);
                string modeFile = SaveHookSettings.GetModeFilePath(heldDir);
                bool replacedWhileReading, oldContentKept;
                using (var reader = new StreamReader(SaveHookSettings.OpenSettingForRead(modeFile)))
                {
                    try
                    {
                        SaveHookSettings.WriteHookEnabled(false, heldDir);
                        replacedWhileReading = true;
                    }
                    catch (Exception) { replacedWhileReading = false; }
                    oldContentKept = reader.ReadToEnd().Trim() == "on";
                }
                h.Check("settings atomic: a writer replaces the file while a reader still has it open",
                    replacedWhileReading && oldContentKept && !SaveHookSettings.ReadHookEnabled(heldDir));
            }
            finally
            {
                try { Directory.Delete(heldDir, recursive: true); } catch { /* best effort */ }
            }

            string dir = h.NewTempDir();
            try
            {
                // 실패하면 무엇이 실패했는지 남긴다(예외를 삼키면 간헐 실패의 원인을 알 수 없었다).
                var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
                var workers = new Task[6];
                for (int w = 0; w < workers.Length; w++)
                {
                    int workerId = w;
                    workers[w] = Task.Run(() =>
                    {
                        try
                        {
                            for (int i = 0; i < 40; i++)
                            {
                                if (workerId % 2 == 0) SaveHookSettings.WriteHookEnabled((i & 1) == 0, dir);
                                else _ = SaveHookSettings.ReadHookEnabled(dir);
                            }
                        }
                        catch (Exception error)
                        {
                            Exception root = error.InnerException ?? error;
                            errors.Enqueue($"{(workerId % 2 == 0 ? "writer" : "reader")}: {root.GetType().Name} 0x{root.HResult:X8} {root.Message}");
                        }
                    });
                }
                await Task.WhenAll(workers);
                foreach (string error in errors) Console.WriteLine($"        {error}");
                h.Check("settings atomic: concurrent readers and writers succeed without sharing/access failures", errors.IsEmpty);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }
        }

        // --- ISSUE-007 & GUI 컨트롤러: 뮤텍스 경합 메시지 보존 및 사전 검사 ---
        {
            const string mutexBusy = "한글 시작, HWP 내보내기 또는 업데이트가 진행 중입니다. 작업이 끝난 뒤 다시 시도하세요.";
            h.Check("gui controller: busy mutex message is preserved when no Hangul process exists",
                LauncherWindowController.FormatBusyLaunchMessage(RunningHangulState.None, mutexBusy) == mutexBusy);
            h.Check("gui controller: running unhooked Hangul message takes precedence over mutex fallback",
                LauncherWindowController.FormatBusyLaunchMessage(RunningHangulState.SomeUnhooked, mutexBusy).Contains("HWP 저장 고정 없이"));

            LaunchPlan hookedPlan = new(
                @"C:\HNC\Hwp.exe", true, "build-hash-match", @"C:\App\profiler\HwpSaveHookProfiler.dll",
                SaveHookLauncher.ProfilerClsid, new string('a', 64), SaveHookLauncher.DefaultExpectedSha256,
                new Dictionary<string, string>(StringComparer.Ordinal));
            LaunchPlan normalPlan = hookedPlan with { Hooked = false, Reason = "forced-no-hook" };

            LaunchPrecheckResult pathChanged = LauncherWindowController.EvaluateLaunchPrecheck(
                hookedPlan, true, false, wasManual: true, savedMode: true, savedCompatible: false,
                savedPath: null, sameFile: (_, _) => false, resolvePath: () => hookedPlan.HwpPath,
                createPlan: (_, _) => hookedPlan);
            h.Check("gui controller: clearing manual path triggers PathChanged",
                pathChanged.Outcome == LaunchPrecheckOutcome.PathChanged);

            LaunchPrecheckResult modeChanged = LauncherWindowController.EvaluateLaunchPrecheck(
                hookedPlan, true, false, wasManual: false, savedMode: false, savedCompatible: false,
                savedPath: null, sameFile: (_, _) => true, resolvePath: () => hookedPlan.HwpPath,
                createPlan: (_, _) => normalPlan);
            h.Check("gui controller: externally toggled mode triggers ModeChanged",
                modeChanged.Outcome == LaunchPrecheckOutcome.ModeChanged);

            LaunchPrecheckResult needsReview = LauncherWindowController.EvaluateLaunchPrecheck(
                hookedPlan, true, false, wasManual: false, savedMode: true, savedCompatible: false,
                savedPath: null, sameFile: (_, _) => true, resolvePath: () => hookedPlan.HwpPath,
                createPlan: (_, _) => normalPlan with { Reason = "target-not-found" });
            h.Check("gui controller: degraded hook capability triggers NeedsReview",
                needsReview.Outcome == LaunchPrecheckOutcome.NeedsReview);

            LaunchPrecheckResult proceed = LauncherWindowController.EvaluateLaunchPrecheck(
                hookedPlan, true, false, wasManual: false, savedMode: true, savedCompatible: false,
                savedPath: null, sameFile: (_, _) => true, resolvePath: () => hookedPlan.HwpPath,
                createPlan: (_, _) => hookedPlan);
            h.Check("gui controller: unchanged verified plan proceeds",
                proceed.Outcome == LaunchPrecheckOutcome.Proceed && proceed.Plan == hookedPlan);

            h.Check("gui controller: launch button enablement checks path match and mode availability",
                LauncherWindowController.ShouldEnableLaunch(false, true, hookedPlan, @"c:\hnc\hwp.exe") &&
                !LauncherWindowController.ShouldEnableLaunch(false, false, hookedPlan, @"c:\hnc\hwp.exe") &&
                !LauncherWindowController.ShouldEnableLaunch(false, true, hookedPlan, @"c:\other\hwp.exe"));
        }

        // --- HTTPS 매 홉 리다이렉트 검증 ---
        {
            Uri start = new("https://github.com/twbeatles/HwpLegacySave/releases/latest");
            Uri relative = UpdateInstaller.ResolveHttpsRedirect(start, "/twbeatles/HwpLegacySave/releases/download/v1.5.1/pkg.zip");
            h.Check("update redirect: relative Location resolves to HTTPS on same host",
                relative.Scheme == Uri.UriSchemeHttps && relative.Host == "github.com");

            bool blockedHttp = false;
            try { _ = UpdateInstaller.ResolveHttpsRedirect(start, "http://cdn.example.com/pkg.zip"); }
            catch (InvalidOperationException) { blockedHttp = true; }
            h.Check("update redirect: HTTP downgrade hop is rejected immediately", blockedHttp);

            bool rejectedEmpty = false;
            try { _ = UpdateInstaller.ResolveHttpsRedirect(start, ""); }
            catch (IOException) { rejectedEmpty = true; }
            h.Check("update redirect: missing Location header is rejected", rejectedEmpty);
        }

        // --- 열려 있는 HWPX(ZIP) 공유 위반 안내 ---
        {
            string dir = h.NewTempDir();
            try
            {
                string hwpx = Path.Combine(dir, "locked.hwpx");
                using (ZipArchive zip = ZipFile.Open(hwpx, ZipArchiveMode.Create))
                {
                    using (var writer = new StreamWriter(zip.CreateEntry("mimetype").Open()))
                        writer.Write("application/hwp+zip");
                    using (var writer = new StreamWriter(zip.CreateEntry("Contents/header.xml").Open()))
                        writer.Write("<hh:head/>");
                    using (var writer = new StreamWriter(zip.CreateEntry("Contents/section0.xml").Open()))
                        writer.Write("<hs:sec/>");
                }
                // FileShare.Read만 허용하지 않는 쓰기 잠금으로 한글에서 연 상태(공유 위반)를 모사한다.
                using var writerLock = new FileStream(hwpx, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                // Inspect() 첫 8바이트는 FileShare.ReadWrite로 성공하고, InspectZip의 ZipFile.OpenRead(FileShare.Read)가 공유 위반을 낸다.
                SavedFileCheck check = SavedFileInspector.Inspect(hwpx);
                h.Check("file inspect: locked HWPX reports open-document guidance instead of raw IO error",
                    check.Kind == SavedFileKind.Unknown && check.Note.Contains("문서가 열려 있습니다"));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }
        }

        // .hwp 기본 앱이 비한글일 때 부분 래핑(.hwpx 등)을 거부하는지 확인한다.
        h.Check("assoc policy: rejects enabling when .hwp is mapped to a non-Hangul app",
            WindowsIntegration.ShouldRejectAssociationForNonHangulDefault(hasExistingMapping: true, resolvedProgIdIsHangul: false) &&
            !WindowsIntegration.ShouldRejectAssociationForNonHangulDefault(hasExistingMapping: true, resolvedProgIdIsHangul: true) &&
            !WindowsIntegration.ShouldRejectAssociationForNonHangulDefault(hasExistingMapping: false, resolvedProgIdIsHangul: false));
    }
}
