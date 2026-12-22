using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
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
            // 종료 직후에는 백신 등이 핸들을 쥐고 있어 PID가 잠시 남고 다른 오류가 날 수 있다. 정리될 때까지 기다려 판정한다.
            HangulProcesses.ModuleLookupResult lookup;
            var reaped = System.Diagnostics.Stopwatch.StartNew();
            while ((lookup = HangulProcesses.LookupModule(exitedPid, HangulProcesses.ProfilerModuleName, out _))
                   != HangulProcesses.ModuleLookupResult.ProcessExited && reaped.ElapsedMilliseconds < 5000)
                System.Threading.Thread.Sleep(50);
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

        // --- 2026-12-13 감사 ISSUE-001: RevokeBuild 시 normal-mode-decision.txt 무효화 및 재승인 차단 ---
        {
            string dir = h.NewTempDir();
            try
            {
                string shaA = new('a', 64), shaB = new('b', 64);
                SaveHookSettings.ApproveBuild(shaA, dir);
                SaveHookSettings.WriteNormalModeDecision(shaA, "try-build", DateTime.UtcNow, dir);
                h.Check("revoke cache: revoking matching build clears cached normal-mode decision",
                    SaveHookSettings.RevokeBuild(shaA, dir) &&
                    SaveHookSettings.ReadNormalModeDecision(dir) is null &&
                    !SaveHookSettings.IsBuildApproved(shaA, dir));

                SaveHookSettings.ApproveBuild(shaA, dir);
                SaveHookSettings.WriteNormalModeDecision(shaB, "open-normal", DateTime.UtcNow, dir);
                SaveHookSettings.RevokeBuild(shaA, dir);
                h.Check("revoke cache: revoking one build keeps another build's cached decision",
                    SaveHookSettings.ReadNormalModeDecision(dir) is { BuildSha: var kept } && kept == shaB);

                // 취소 직후 60초 내 더블클릭: 캐시가 지워졌으므로 확인 창이 다시 뜨고, 취소하면 재승인되지 않는다.
                SaveHookSettings.ApproveBuild(shaA, dir);
                SaveHookSettings.WriteNormalModeDecision(shaA, "try-build", DateTime.UtcNow, dir);
                SaveHookSettings.RevokeBuild(shaA, dir);
                int prompts = 0, approvals = 0;
                var optInPlan = new LaunchPlan(@"C:\HNC\Hwp.exe", false, SaveHookLauncher.CompatibleNeedsOptInReason,
                    @"C:\App\profiler\HwpSaveHookProfiler.dll", SaveHookLauncher.ProfilerClsid, shaA,
                    SaveHookLauncher.DefaultExpectedSha256, new Dictionary<string, string>(StringComparer.Ordinal));
                var ops = new TransparentOperations(
                    ResolveLaunchAsync: _ => Task.FromResult(new TransparentLaunchResolution(optInPlan, true, false, [])),
                    ReadSettledStateAsync: (_, _) => Task.FromResult(RunningHangulState.None),
                    ReadFinalStateAsync: (_, _) => Task.FromResult(RunningHangulState.None),
                    WaitRejitAsync: (_, _, _, _) => Task.FromResult(RejitStatus.Applied),
                    RepairAssociation: () => { },
                    NewRejitLogPath: () => Path.Combine(dir, "hwp.log"),
                    DeleteRejitLog: _ => { },
                    WriteSelectedPath: _ => { },
                    WriteAutomaticPath: () => { },
                    ReadAutomaticPathEnabled: () => false,
                    TryWriteDetectedPath: _ => { },
                    WithChoiceLock: action => action(),
                    HasPathPreference: () => true,
                    Launch: (_, plan, _, _, _) => new TransparentLaunchResult(Process.GetCurrentProcess(), plan.Hooked))
                {
                    ReadNormalModeDecision = () => SaveHookSettings.ReadNormalModeDecision(dir) is var (s, c, d)
                        ? new LauncherWindowController.NormalModeDecision(s, c, d) : null,
                    WriteNormalModeDecision = (s, c, d) => SaveHookSettings.WriteNormalModeDecision(s, c, d, dir),
                    ApproveBuild = plan => { approvals++; SaveHookSettings.ApproveBuild(shaA, dir); return plan with { Hooked = true }; },
                };
                TransparentResult afterRevoke = await TransparentRunner.RunAsync([], dir,
                    new AuditCancelInteraction(() => prompts++), ops);
                h.Check("revoke cache: double-click right after revoke prompts again and never auto-reapproves",
                    afterRevoke.ExitCode == 0 && prompts == 1 && approvals == 0 && !SaveHookSettings.IsBuildApproved(shaA, dir));

                // CanTryThisBuild가 false인 빌드에서는 try-build 캐시가 있더라도 재사용하지 않는다.
                SaveHookSettings.WriteNormalModeDecision(shaA, "try-build", DateTime.UtcNow, dir);
                prompts = 0;
                var unsupportedPlan = optInPlan with { Reason = "target-not-found" };
                var opsUnsupported = ops with
                {
                    ResolveLaunchAsync = _ => Task.FromResult(new TransparentLaunchResolution(unsupportedPlan, true, false, [])),
                };
                TransparentResult nonTry = await TransparentRunner.RunAsync([], dir,
                    new AuditCancelInteraction(() => prompts++), opsUnsupported);
                h.Check("revoke cache: cached try-build is ignored when the build is no longer opt-in eligible",
                    nonTry.ExitCode == 0 && prompts == 1 && approvals == 0);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }
        }

        // --- 2026-12-13 감사 ISSUE-002: 64비트 프로파일러 모듈 일치 판정 ---
        {
            string dir = h.NewTempDir();
            try
            {
                string profDir = Path.Combine(dir, "profiler");
                string prof64Dir = Path.Combine(profDir, "x64");
                Directory.CreateDirectory(prof64Dir);
                string x86Dll = Path.Combine(profDir, "HwpSaveHookProfiler.dll");
                string x64Dll = Path.Combine(prof64Dir, "HwpSaveHookProfiler.dll");
                string foreignDll = Path.Combine(dir, "other.dll");
                File.WriteAllBytes(x86Dll, [0x4D, 0x5A, 0x01, 0x02]);
                File.WriteAllBytes(x64Dll, [0x4D, 0x5A, 0x03, 0x04, 0x05]);
                File.WriteAllBytes(foreignDll, [0x4D, 0x5A, 0xFF, 0xFE]);

                IReadOnlyList<string> expected = SaveHookLauncher.GetExpectedProfilerPaths(x86Dll);
                h.Check("profiler match: both x86 and x64 shipped profilers are accepted while foreign DLLs are rejected",
                    expected.Count == 2 &&
                    SaveHookLauncher.HasX64Profiler(x86Dll) &&
                    HangulProcesses.MatchesExpectedProfiler(x86Dll, expected) &&
                    HangulProcesses.MatchesExpectedProfiler(x64Dll, expected) &&
                    !HangulProcesses.MatchesExpectedProfiler(foreignDll, expected));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }
        }

        // --- 2026-12-13 감사 ISSUE-003: verified-builds.json 동시 읽기·쓰기(삭제 공유) ---
        {
            string dir = h.NewTempDir();
            try
            {
                using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
                var pubParams = key.ExportParameters(false);
                string pubKey = Convert.ToBase64String([.. pubParams.Q.X!, .. pubParams.Q.Y!]);
                var build = new KnownHwpBuild(new string('C', 64), "한글 테스트", "13.0.0.9999", Guid.NewGuid(), 0x06000100);
                var baseTime = new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);
                string initialJson = SignedBuildCatalog.Sign([build], key, baseTime, 180);
                SignedBuildCatalog.Store(initialJson, dir, baseTime.AddMinutes(1), pubKey);

                bool replacedWhileOpen;
                string cachePath = SignedBuildCatalog.GetCachePath(dir);
                using (var held = new StreamReader(SaveHookSettings.OpenSettingForRead(cachePath)))
                {
                    string newerJson = SignedBuildCatalog.Sign([build], key, baseTime.AddSeconds(1), 180);
                    try
                    {
                        replacedWhileOpen = SignedBuildCatalog.Store(newerJson, dir, baseTime.AddMinutes(1), pubKey);
                    }
                    catch (Exception) { replacedWhileOpen = false; }
                    _ = held.ReadToEnd();
                }
                h.Check("catalog atomic: Store replaces verified-builds.json while a reader holds it open",
                    replacedWhileOpen);

                var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
                int nextSecond = 2;
                var workers = new Task[6];
                for (int w = 0; w < workers.Length; w++)
                {
                    int workerId = w;
                    workers[w] = Task.Run(() =>
                    {
                        try
                        {
                            for (int i = 0; i < 30; i++)
                            {
                                if (workerId % 2 == 0)
                                {
                                    int seq = System.Threading.Interlocked.Increment(ref nextSecond);
                                    string nextJson = SignedBuildCatalog.Sign([build], key, baseTime.AddSeconds(seq), 180);
                                    SignedBuildCatalog.Store(nextJson, dir, baseTime.AddDays(1), pubKey);
                                }
                                else
                                {
                                    BuildCatalog? loaded = SignedBuildCatalog.LoadCached(dir, baseTime.AddDays(1), pubKey);
                                    if (loaded is null || loaded.Builds.Count != 1)
                                        errors.Enqueue("reader returned null or empty catalog during concurrent Store");
                                }
                            }
                        }
                        catch (Exception error)
                        {
                            errors.Enqueue($"{(workerId % 2 == 0 ? "writer" : "reader")}: {error.GetType().Name} {error.Message}");
                        }
                    });
                }
                await Task.WhenAll(workers);
                foreach (string error in errors) Console.WriteLine($"        {error}");
                h.Check("catalog atomic: concurrent LoadCached and Store succeed without null reads or sharing failures",
                    errors.IsEmpty);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }
        }

        // --- 2026-12-13 감사 ISSUE-004: 일괄 변환 CleanupWarning 보존 및 진행 순번 ---
        {
            string withWarning = LauncherWindowController.FormatBatchExportSummary(
                done: 1, failures: ["bad.hwpx: 손상"], skipped: 1, cleanupWarning: HwpxExport.CleanupNotice);
            string withoutWarning = LauncherWindowController.FormatBatchExportSummary(
                done: 2, failures: [], skipped: 0, cleanupWarning: null);
            h.Check("batch export: summary preserves CleanupWarning and formats progress by index",
                withWarning.Contains("성공 1건") && withWarning.Contains("실패 1건") && withWarning.Contains("건너뜀 1건") &&
                withWarning.Contains(HwpxExport.CleanupNotice) &&
                !withoutWarning.Contains(HwpxExport.CleanupNotice) &&
                LauncherWindowController.FormatBatchExportProgress(0, 3).Contains("(1/3)") &&
                LauncherWindowController.FormatBatchExportProgress(1, 3).Contains("(2/3)"));
        }

        // --- 2026-12-18 감사 ISSUE-001 & ISSUE-004: 자가 진단 ReadOnly 원본 및 .bak 파일 정리 ---
        {
            string dir = h.NewTempDir();
            try
            {
                string source = Path.Combine(dir, "readonly.hwp");
                CompoundFileFixture.Create(source, FileInspectionHeaders.Hwp5, FileInspectionHeaders.DocInfo);
                File.SetAttributes(source, FileAttributes.ReadOnly);
                string workRoot = Path.Combine(dir, "self-test");

                SelfTestSnapshot prepared = SaveSelfTest.Prepare(source, workRoot);
                bool copyWritable = (File.GetAttributes(prepared.CopyPath) & FileAttributes.ReadOnly) == 0;
                bool sourceStillReadOnly = (File.GetAttributes(source) & FileAttributes.ReadOnly) != 0;
                bool discarded = SaveSelfTest.Discard(prepared);
                h.Check("self-test: ReadOnly source prepares writable copy, preserves source attribute, and discards cleanly",
                    copyWritable && sourceStillReadOnly && discarded && !Directory.Exists(Path.GetDirectoryName(prepared.CopyPath)));

                // 15일 경과 ReadOnly 진단 사본도 Prune이 ReadOnly 해제 후 정상 삭제한다.
                SelfTestSnapshot aged = SaveSelfTest.Prepare(source, workRoot);
                string agedFolder = Path.GetDirectoryName(aged.CopyPath)!;
                DateTime now = DateTime.UtcNow;
                File.SetLastWriteTimeUtc(aged.CopyPath, now.AddDays(-15));
                File.SetAttributes(aged.CopyPath, FileAttributes.ReadOnly);
                Directory.SetLastWriteTimeUtc(agedFolder, now.AddDays(-15));
                int prunedReadOnly = SaveSelfTest.Prune(workRoot, SaveSelfTest.Retention, now);
                h.Check("self-test: Prune removes aged ReadOnly diagnostic copies",
                    prunedReadOnly == 1 && !Directory.Exists(agedFolder));

                // 한글 백업(.bak)·잠금 잔재(~$...)가 함께 있어도 Discard/Prune이 정상 정리하고, 무관 파일은 보존한다.
                SelfTestSnapshot withBak = SaveSelfTest.Prepare(source, workRoot);
                string bakFolder = Path.GetDirectoryName(withBak.CopyPath)!;
                File.WriteAllText(Path.Combine(bakFolder, "save-self-test.bak"), "backup");
                File.WriteAllText(Path.Combine(bakFolder, "~$save-self-test.hwp"), "lock");
                bool discardedBak = SaveSelfTest.Discard(withBak);
                h.Check("self-test: Discard cleans Hangul .bak and lock sidecars",
                    discardedBak && !Directory.Exists(bakFolder));

                SelfTestSnapshot withBakAged = SaveSelfTest.Prepare(source, workRoot);
                string bakAgedFolder = Path.GetDirectoryName(withBakAged.CopyPath)!;
                string bakFile = Path.Combine(bakAgedFolder, "save-self-test.bak");
                File.WriteAllText(bakFile, "backup");
                File.SetLastWriteTimeUtc(withBakAged.CopyPath, now.AddDays(-15));
                File.SetLastWriteTimeUtc(bakFile, now.AddDays(-15));
                Directory.SetLastWriteTimeUtc(bakAgedFolder, now.AddDays(-15));
                int prunedBak = SaveSelfTest.Prune(workRoot, SaveSelfTest.Retention, now);
                h.Check("self-test: Prune cleans aged folders containing save-self-test.bak",
                    prunedBak == 1 && !Directory.Exists(bakAgedFolder));

                SelfTestSnapshot withForeign = SaveSelfTest.Prepare(source, workRoot);
                string foreignFolder = Path.GetDirectoryName(withForeign.CopyPath)!;
                File.WriteAllText(Path.Combine(foreignFolder, "save-self-test.bak"), "backup");
                File.WriteAllText(Path.Combine(foreignFolder, "notes.txt"), "user note");
                h.Check("self-test: foreign user files still block Discard even when .bak is present",
                    !SaveSelfTest.Discard(withForeign) && File.Exists(Path.Combine(foreignFolder, "notes.txt")));
            }
            finally
            {
                try
                {
                    foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                        File.SetAttributes(file, FileAttributes.Normal);
                    Directory.Delete(dir, recursive: true);
                }
                catch { /* best effort */ }
            }
        }

        // --- 2026-12-18 감사 ISSUE-002: 시작 메뉴 표준 Programs 폴더 경로 및 레거시 정리 ---
        {
            string startMenuPath = WindowsIntegration.GetStartMenuShortcutPath();
            string programsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            h.Check("start menu: shortcut targets SpecialFolder.Programs instead of Start Menu root",
                string.Equals(Path.GetDirectoryName(startMenuPath), programsFolder, StringComparison.OrdinalIgnoreCase));

            string dir = h.NewTempDir();
            try
            {
                string launcherA = Path.Combine(dir, "A", "HwpSaveHook.exe");
                string launcherB = Path.Combine(dir, "B", "HwpSaveHook.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(launcherA)!);
                Directory.CreateDirectory(Path.GetDirectoryName(launcherB)!);
                File.WriteAllBytes(launcherA, [0]);
                File.WriteAllBytes(launcherB, [0]);

                string programsLink = Path.Combine(dir, "Programs", LauncherWindowController.StartMenuShortcutName);
                string legacyLink = Path.Combine(dir, "StartMenuRoot", LauncherWindowController.StartMenuShortcutName);

                // 레거시 루트에 있던 바로가기를 감지하고, 생성 시 새 Programs 위치로 옮기며 중복 제거한다.
                WindowsIntegration.CreateShortcut(legacyLink, launcherA);
                IntegrationStatus legacyStatus = WindowsIntegration.GetStartMenuShortcutStatusAt(programsLink, legacyLink, launcherA);
                WindowsIntegration.CreateStartMenuShortcutAt(programsLink, legacyLink, launcherA);
                bool migrated = File.Exists(programsLink) && !File.Exists(legacyLink) &&
                                WindowsIntegration.GetStartMenuShortcutStatusAt(programsLink, legacyLink, launcherA) == IntegrationStatus.Enabled;

                // 타 런처 소유의 레거시 바로가기는 보존하고, 자사 소유만 삭제한다.
                WindowsIntegration.CreateShortcut(legacyLink, launcherB);
                bool removedOwnedOnly = WindowsIntegration.RemoveOwnedShortcut(programsLink, legacyLink, launcherA) &&
                                        !File.Exists(programsLink) && File.Exists(legacyLink);
                bool removedLegacyB = WindowsIntegration.RemoveOwnedShortcut(programsLink, legacyLink, launcherB) &&
                                      !File.Exists(legacyLink);

                h.Check("start menu: detects legacy root shortcut, migrates on create, and removes only owned shortcuts",
                    legacyStatus == IntegrationStatus.Enabled && migrated && removedOwnedOnly && removedLegacyB);

                // 바탕화면 아이콘 이름 변경(한글 2022 → 버전 없는 이름).
                string desktopLink = Path.Combine(dir, "Desktop", WindowsIntegration.DefaultShortcutName);
                string oldDesktopLink = Path.Combine(dir, "Desktop", WindowsIntegration.LegacyDesktopShortcutName);
                WindowsIntegration.CreateShortcut(oldDesktopLink, launcherA);
                bool oldNameWorks = WindowsIntegration.GetDesktopShortcutStatusAt(desktopLink, oldDesktopLink, launcherA)
                    == (IntegrationStatus.Enabled, true);
                WindowsIntegration.CreateDesktopShortcutAt(desktopLink, oldDesktopLink, launcherA);
                bool renamed = File.Exists(desktopLink) && !File.Exists(oldDesktopLink) &&
                    WindowsIntegration.GetDesktopShortcutStatusAt(desktopLink, oldDesktopLink, launcherA) == (IntegrationStatus.Enabled, false);
                h.Check("desktop shortcut: an old-name icon still counts as enabled and is renamed on request", oldNameWorks && renamed);

                WindowsIntegration.CreateShortcut(oldDesktopLink, launcherB);
                WindowsIntegration.CreateDesktopShortcutAt(desktopLink, oldDesktopLink, launcherA);
                bool staleReplaced = !File.Exists(oldDesktopLink);
                string otherApp = Path.Combine(dir, "Other.exe");
                File.WriteAllBytes(otherApp, [0]);
                WindowsIntegration.CreateShortcut(oldDesktopLink, otherApp);
                WindowsIntegration.CreateDesktopShortcutAt(desktopLink, oldDesktopLink, launcherA);
                h.Check("desktop shortcut: replaces a moved launcher's old icon but keeps an unrelated file with that name",
                    staleReplaced && File.Exists(oldDesktopLink));
                h.Check("desktop shortcut: delete leaves the unrelated file in place",
                    WindowsIntegration.RemoveOwnedShortcut(desktopLink, oldDesktopLink, launcherA) &&
                    !File.Exists(desktopLink) && File.Exists(oldDesktopLink));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }
        }

        // --- 2026-12-18 감사 ISSUE-003: ChoosePreferred의 settingsDirectory 격리 ---
        {
            string dir = h.NewTempDir();
            try
            {
                string hwpA = Path.Combine(dir, "A", "Hwp.exe");
                string hwpB = Path.Combine(dir, "B", "Hwp.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(hwpA)!);
                Directory.CreateDirectory(Path.GetDirectoryName(hwpB)!);
                File.Copy(Environment.ProcessPath!, hwpA);
                File.Copy(Environment.ProcessPath!, hwpB);

                // 실제 Hwp.exe 대신 합성 호환 빌드 2개로 격리된 온라인 카탈로그 선택을 검증한다.
                string settingsWithB = Path.Combine(dir, "settings-with-b");
                string settingsEmpty = Path.Combine(dir, "settings-empty");
                Directory.CreateDirectory(settingsWithB);
                Directory.CreateDirectory(settingsEmpty);

                var (bytesA, infoA) = BuildSyntheticCompatible(dir, "SynthA");
                var (bytesB, infoB) = BuildSyntheticCompatible(dir, "SynthB");
                File.WriteAllBytes(hwpA, bytesA);
                File.WriteAllBytes(hwpB, bytesB);
                string shaB = SaveHookLauncher.ToHexHash(bytesB);
                var entryB = new KnownHwpBuild(shaB, "한글 합성B", "13.0.0.1", infoB.Mvid!.Value, infoB.TargetToken!.Value);

                // ChoosePreferred에 distributedBuilds 주입 또는 settingsDirectory 격리 시 B가 A보다 우선 선택된다.
                string? withCatalog = HwpInstallations.ChoosePreferred([hwpA, hwpB], default, settingsWithB,
                    profilerDllPath: null, distributedBuilds: [entryB]);
                string? withoutCatalog = HwpInstallations.ChoosePreferred([hwpA, hwpB], default, settingsEmpty,
                    profilerDllPath: null, distributedBuilds: []);
                // settingsEmpty에는 캐시가 없으므로 기본 %LOCALAPPDATA% 캐시 대신 빈 격리 폴더를 읽어야 한다.
                string? emptyDirResult = HwpInstallations.ChoosePreferred([hwpA, hwpB], default, settingsEmpty);
                h.Check("discovery isolation: ChoosePreferred honors isolated settingsDirectory and distributedBuilds",
                    string.Equals(withCatalog, hwpB, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(withoutCatalog, hwpA, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(emptyDirResult, hwpA, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }
        }

        // --- 2026-12-18 감사 ISSUE-005: 시계 역행 TTL 방어 및 다중 레코드 설정 동시 RMW 직렬화 ---
        {
            DateTime now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
            var futureDecision = new LauncherWindowController.NormalModeDecision(new string('f', 64), "open-normal", now.AddMinutes(5));
            h.Check("clock skew: future normal-mode decision and future catalog refresh timestamps are not treated as fresh",
                !LauncherWindowController.ShouldReuseNormalModeDecision(futureDecision, new string('f', 64), now) &&
                !LauncherWindowController.ShouldSkipCatalogRefresh(now.AddMinutes(5), null, now) &&
                !LauncherWindowController.ShouldSkipCatalogRefresh(null, now.AddMinutes(5), now));

            string dir = h.NewTempDir();
            try
            {
                string[] shas = new string[16];
                for (int i = 0; i < shas.Length; i++) shas[i] = i.ToString("X2") + new string('A', 62);
                var approveTasks = new Task[4];
                for (int w = 0; w < approveTasks.Length; w++)
                {
                    int worker = w;
                    approveTasks[w] = Task.Run(() =>
                    {
                        for (int i = worker; i < shas.Length; i += 4)
                            SaveHookSettings.ApproveBuild(shas[i], dir);
                    });
                }
                await Task.WhenAll(approveTasks);
                IReadOnlyList<string> approved = SaveHookSettings.ReadApprovedBuilds(dir);
                bool allApprovedSaved = shas.All(sha => approved.Contains(sha, StringComparer.OrdinalIgnoreCase));

                string[] paths = new string[8];
                for (int i = 0; i < paths.Length; i++) paths[i] = $@"C:\HNC\Office{i}\Hwp.exe";
                var observeTasks = new Task[4];
                for (int w = 0; w < observeTasks.Length; w++)
                {
                    int worker = w;
                    observeTasks[w] = Task.Run(() =>
                    {
                        for (int i = worker; i < paths.Length; i += 4)
                            SaveHookSettings.ObserveBuild(paths[i], shas[i], $"Build {i}", dir);
                    });
                }
                await Task.WhenAll(observeTasks);
                string seenText = File.ReadAllText(SaveHookSettings.GetSeenBuildsFilePath(dir));
                bool allSeenSaved = paths.All(path => seenText.Contains(path, StringComparison.OrdinalIgnoreCase));

                h.Check("settings RMW: concurrent ApproveBuild and ObserveBuild preserve all entries without lost updates",
                    allApprovedSaved && allSeenSaved);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }
        }

        // --- 2026-12-18 감사 ISSUE-006 & 기능 공백 1: 콘솔 격리 설정 및 Unreadable BuildReport 오류 필드 ---
        {
            var dummyPlan = new LaunchPlan(
                @"C:\HNC\Hwp.exe", false, "forced-no-hook", null, SaveHookLauncher.ProfilerClsid,
                null, SaveHookLauncher.DefaultExpectedSha256, new Dictionary<string, string>(StringComparer.Ordinal));
            ProcessStartInfo isolated = SaveHookLauncher.CreateStartInfo(dummyPlan, false, null, null, isolateConsole: true);
            ProcessStartInfo normal = SaveHookLauncher.CreateStartInfo(dummyPlan, false, null, null, isolateConsole: false);
            h.Check("self-test isolation: CreateStartInfo redirects stdout/stderr only when isolateConsole is requested",
                isolated.RedirectStandardOutput && isolated.RedirectStandardError &&
                !normal.RedirectStandardOutput && !normal.RedirectStandardError);

            var unreadable = new HwpBuildInfo(HwpBuildKind.Unreadable, null, null, false, null, null, null, "file-not-found");
            var unreadableFields = BuildReport.BuildFields(null, unreadable, null, false, "build-hash-mismatch", "1.7.6");
            var okBuild = new HwpBuildInfo(HwpBuildKind.Managed, "13.0.0.4288", "한글 2024", true, Guid.NewGuid(), "v4.0.30319", 0x0600008D, null);
            var okFields = BuildReport.BuildFields(new string('A', 64), okBuild, null, false, "build-hash-match", "1.7.6");
            h.Check("build report: includes error field only when inspection failed",
                unreadableFields.TryGetValue("error", out string? err) && err == "file-not-found" &&
                !okFields.ContainsKey("error"));
        }
    }

    private static (byte[] Bytes, HwpBuildInfo Info) BuildSyntheticCompatible(string dir, string marker)
    {
        var assembly = new System.Reflection.Emit.PersistedAssemblyBuilder(
            new System.Reflection.AssemblyName("Hwp" + marker), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("Hwp.exe");
        var edition = module.DefineType("Hwp.Edition",
            System.Reflection.TypeAttributes.Public | System.Reflection.TypeAttributes.Abstract | System.Reflection.TypeAttributes.Sealed);
        var isEd = edition.DefineMethod("IsEducationProduct",
            System.Reflection.MethodAttributes.Public | System.Reflection.MethodAttributes.Static, typeof(bool), Type.EmptyTypes);
        var il = isEd.GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldc_I4_1);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        var unique = edition.DefineMethod("GetUniqueHwpxPath",
            System.Reflection.MethodAttributes.Public | System.Reflection.MethodAttributes.Static, typeof(string), [typeof(string)]);
        il = unique.GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);

        var frame = module.DefineType("Hwp.HwpFrame", System.Reflection.TypeAttributes.Public);
        var convert = frame.DefineMethod("ConvertToHwpxPath", System.Reflection.MethodAttributes.Public, typeof(bool),
            [typeof(string).MakeByRefType(), typeof(string).MakeByRefType()]);
        var body = convert.GetILGenerator();
        body.Emit(System.Reflection.Emit.OpCodes.Call, isEd);
        body.Emit(System.Reflection.Emit.OpCodes.Pop);
        body.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
        body.Emit(System.Reflection.Emit.OpCodes.Ldind_Ref);
        body.Emit(System.Reflection.Emit.OpCodes.Call, unique);
        body.Emit(System.Reflection.Emit.OpCodes.Pop);
        body.Emit(System.Reflection.Emit.OpCodes.Ldc_I4_0);
        body.Emit(System.Reflection.Emit.OpCodes.Ret);
        frame.CreateType();
        edition.CreateType();

        var metadata = assembly.GenerateMetadata(out var ilStream, out var fieldData);
        var header = new System.Reflection.PortableExecutable.PEHeaderBuilder(
            machine: System.Reflection.PortableExecutable.Machine.I386,
            imageCharacteristics: System.Reflection.PortableExecutable.Characteristics.ExecutableImage |
                                  System.Reflection.PortableExecutable.Characteristics.Bit32Machine);
        var pe = new System.Reflection.PortableExecutable.ManagedPEBuilder(
            header, new System.Reflection.Metadata.Ecma335.MetadataRootBuilder(metadata), ilStream, mappedFieldData: fieldData,
            flags: System.Reflection.PortableExecutable.CorFlags.ILOnly | System.Reflection.PortableExecutable.CorFlags.Requires32Bit);
        var blob = new System.Reflection.Metadata.BlobBuilder();
        pe.Serialize(blob);
        byte[] bytes = blob.ToArray();
        return (bytes, HwpBuildInspector.InspectImage(bytes));
    }

    private sealed class AuditCancelInteraction(Action onNormalMode) : ITransparentInteraction
    {
        public (bool Confirmed, string? SelectedPath) ChooseInstallation(IReadOnlyList<string> choices) => (false, null);
        public NormalModeChoice ConfirmNormalMode(string detail, bool canTryThisBuild) { onNormalMode(); return NormalModeChoice.Cancel; }
        public bool ConfirmUnverifiedRunning(string reason) => false;
    }
}
