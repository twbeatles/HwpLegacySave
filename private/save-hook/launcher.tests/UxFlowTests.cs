using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;

namespace HwpSaveHook.Launcher.Tests;

/// <summary>
/// HWP 저장 고정 ON/OFF 흐름의 안내 문구 판정(docs/UX-REVIEW.md). 스위치 상태와 실제 효과가 어긋나 보이지 않게 한다.
/// </summary>
internal static class UxFlowTests
{
    private static LaunchPlan Plan(bool hooked, string reason) =>
        new("C:\\HNC\\Hwp.exe", hooked, reason, null, SaveHookLauncher.ProfilerClsid, null,
            SaveHookLauncher.DefaultExpectedSha256, new Dictionary<string, string>());

    public static async Task RunAsync(TestHarness h)
    {
        LaunchPlan hooked = Plan(true, "build-hash-match");
        LaunchPlan unsupported = Plan(false, "unsupported-architecture");
        LaunchPlan noForced = Plan(false, SaveHookLauncher.NoForcedHwpxReason);
        LaunchPlan optIn = Plan(false, "compatible-needs-opt-in");

        h.Check("ux: launch button reads '한글 열기' only when the fix applies",
            LauncherWindowController.GetLaunchButtonLabel(true, hooked) == "한글 열기" &&
            LauncherWindowController.GetLaunchButtonLabel(true, unsupported) == "고정 없이 열기" &&
            LauncherWindowController.GetLaunchButtonLabel(false, hooked) == "고정 없이 열기");

        h.Check("ux: mode description reflects the real effect, not just the switch",
            LauncherWindowController.DescribeSaveMode(true, hooked).StartsWith("켜짐") &&
            LauncherWindowController.DescribeSaveMode(true, hooked).Contains("HWP 형식 그대로") &&
            LauncherWindowController.DescribeSaveMode(true, unsupported).Contains("적용할 수 없습니다") &&
            LauncherWindowController.DescribeSaveMode(true, noForced).Contains("필요 없습니다") &&
            LauncherWindowController.DescribeSaveMode(true, optIn).Contains("고급 설정") &&
            LauncherWindowController.DescribeSaveMode(true, null).Contains("사용할 한글") &&
            LauncherWindowController.DescribeSaveMode(false, hooked).StartsWith("꺼짐"));

        h.Check("ux: toggling explains already-open Hangul windows are not affected",
            LauncherWindowController.FormatSaveModeToggled(true).Contains("이미 열려 있는 한글") &&
            LauncherWindowController.FormatSaveModeToggled(false).Contains("HWPX"));

        // 핵심 흐름(실행 → 스위치 켜기): 켠 직후 안내가 실제 효과와 다음 행동을 맞게 전한다.
        h.Check("ux: turning on with nothing open points to the launch button",
            LauncherWindowController.FormatSaveModeToggled(true, hooked, RunningHangulState.None).Contains("[한글 열기]") &&
            !LauncherWindowController.FormatSaveModeToggled(true, hooked, RunningHangulState.None).Contains("이미 열려"));
        h.Check("ux: turning on warns when an unfixed Hangul is already open",
            LauncherWindowController.FormatSaveModeToggled(true, hooked, RunningHangulState.SomeUnhooked).Contains("적용되지 않습니다") &&
            LauncherWindowController.FormatSaveModeToggled(true, hooked, RunningHangulState.Unknown).Contains("닫은 뒤"));
        h.Check("ux: turning on reassures when the open Hangul is already fixed",
            LauncherWindowController.FormatSaveModeToggled(true, hooked, RunningHangulState.AllHooked).Contains("이미 적용") &&
            LauncherWindowController.FormatSaveModeToggled(true, hooked, RunningHangulState.Pending).Contains("이미 적용"));
        h.Check("ux: turning on does not claim success for a Hangul it cannot fix",
            LauncherWindowController.FormatSaveModeToggled(true, unsupported, RunningHangulState.None).Contains("적용되지 않습니다") &&
            !LauncherWindowController.FormatSaveModeToggled(true, unsupported, RunningHangulState.None).Contains("[한글 열기]를 누르세요") &&
            LauncherWindowController.FormatSaveModeToggled(true, optIn, null).Contains("적용되지 않습니다") &&
            LauncherWindowController.FormatSaveModeToggled(true, noForced, RunningHangulState.None).Contains("필요") == false &&
            LauncherWindowController.FormatSaveModeToggled(true, noForced, RunningHangulState.None).Contains("고정 없이 엽니다"));
        h.Check("ux: turning off says an already-fixed open window stays fixed until closed",
            LauncherWindowController.FormatSaveModeToggled(false, hooked, RunningHangulState.AllHooked).Contains("닫을 때까지") &&
            !LauncherWindowController.FormatSaveModeToggled(false, hooked, RunningHangulState.None).Contains("닫을 때까지"));
        h.Check("ux: switch text turns to a warning only when ON but not effective",
            LauncherWindowController.SaveModeNeedsAttention(true, unsupported) &&
            LauncherWindowController.SaveModeNeedsAttention(true, optIn) &&
            !LauncherWindowController.SaveModeNeedsAttention(true, hooked) &&
            !LauncherWindowController.SaveModeNeedsAttention(true, noForced) &&
            !LauncherWindowController.SaveModeNeedsAttention(true, null) &&
            !LauncherWindowController.SaveModeNeedsAttention(false, unsupported));

        // 입력 오류: 경로를 고쳐 쓰기만 하면 [한글 열기]가 잠기므로 그 이유를 보여 주고, 잘못된 경로는 이전 한글로 돌아간다고 알린다.
        // 힌트는 [한글 열기]가 경로 불일치로 잠길 때마다(빈 칸 포함) 보여야 한다.
        h.Check("ux: an unconfirmed path edit is detected whenever it locks the launch button",
            LauncherWindowController.NeedsPathConfirmation(hooked, @"C:\HNC\Hwp.ex") &&
            !LauncherWindowController.NeedsPathConfirmation(hooked, @"c:\hnc\hwp.exe") &&
            LauncherWindowController.NeedsPathConfirmation(hooked, "  ") &&
            LauncherWindowController.NeedsPathConfirmation(hooked, null) &&
            !LauncherWindowController.NeedsPathConfirmation(null, "") &&
            Array.TrueForAll(new[] { @"C:\HNC\Hwp.ex", "  ", "", @"c:\hnc\hwp.exe" }, text =>
                LauncherWindowController.NeedsPathConfirmation(hooked, text) ==
                !LauncherWindowController.ShouldEnableLaunch(false, true, hooked, text)));
        h.Check("ux: a path with no Hwp.exe names the input and says what happens next",
            LauncherWindowController.FormatPathNotFound("\"D:\\Nope\" ", hooked).Contains("'D:\\Nope'") &&
            LauncherWindowController.FormatPathNotFound("D:\\Nope", hooked).Contains("이전에 쓰던 한글") &&
            LauncherWindowController.FormatPathNotFound("D:\\Nope", null).Contains("다시 지정"));

        // 상태 전달: 연동 스위치가 ON인데 기본 앱이 바뀌어 동작하지 않으면 그 사실을 먼저 알린다.
        h.Check("ux: double-click switch left ON but not working says so first",
            LauncherWindowController.DescribeAssociation(IntegrationStatus.OtherDefaultApp, true, true, "Viewer.exe")
                .StartsWith("켜 두었지만 지금은 동작하지 않습니다") &&
            LauncherWindowController.DescribeAssociation(IntegrationStatus.OtherDefaultApp, false, true, "Viewer.exe")
                .Contains("스위치를 켜세요") &&
            LauncherWindowController.AssociationNeedsAttention(IntegrationStatus.OtherDefaultApp) &&
            LauncherWindowController.AssociationNeedsAttention(IntegrationStatus.PointsElsewhere) &&
            !LauncherWindowController.AssociationNeedsAttention(IntegrationStatus.Enabled) &&
            !LauncherWindowController.AssociationNeedsAttention(IntegrationStatus.Disabled));

        h.Check("ux: unsupported build hint says to open without the fix instead of turning the switch off",
            LauncherWindowController.DescribeLaunchHint(true, unsupported)!.Contains("[고정 없이 열기]") &&
            LauncherWindowController.DescribeLaunchHint(true, hooked) is null &&
            LauncherWindowController.DescribeLaunchHint(true, noForced) is null &&
            LauncherWindowController.DescribeLaunchHint(false, unsupported) is null);

        foreach (string reason in new[] { "native-build-unsupported", "unsupported-architecture", "target-not-found",
                     "target-semantics-differ", "profiler-missing", "build-hash-mismatch" })
        {
            string text = SaveHookLauncher.DescribePlan(Plan(false, reason));
            h.Check($"ux: plan reason '{reason}' no longer tells users to switch OFF",
                !text.Contains("OFF") && !text.Contains("일반 실행") && text.Contains("HWP 저장 고정"));
        }

        h.Check("ux: double-click status follows the save switch",
            LauncherWindowController.DescribeAssociation(IntegrationStatus.Enabled, true, true, null).Contains("적용됩니다") &&
            LauncherWindowController.DescribeAssociation(IntegrationStatus.Enabled, true, false, null).Contains("꺼져 있어") &&
            LauncherWindowController.DescribeAssociation(IntegrationStatus.OtherDefaultApp, false, true, "Viewer.exe").Contains("Viewer.exe") &&
            LauncherWindowController.DescribeAssociation(IntegrationStatus.Disabled, false, true, null).StartsWith("꺼짐"));

        h.Check("ux: shortcut status names the icon without the .lnk extension",
            LauncherWindowController.DescribeShortcut(IntegrationStatus.Enabled, WindowsIntegration.DefaultShortcutName)
                is string named && named.Contains("'한글 (HWP 저장)'") && !named.Contains("2022") &&
            LauncherWindowController.DescribeShortcut(IntegrationStatus.Enabled, WindowsIntegration.DefaultShortcutName, legacyName: true)
                .Contains("[이름 바꾸기]") &&
            LauncherWindowController.DescribeShortcut(IntegrationStatus.PointsElsewhere, "x.lnk").Contains("[다시 만들기]"));

        h.Check("ux: one term ('HWP 저장 고정') across ReJIT and running-Hangul messages",
            Array.TrueForAll(new[]
            {
                LauncherWindowController.FormatRejitStatus(RejitStatus.RequestAccepted),
                LauncherWindowController.FormatRejitStatus(RejitStatus.Applied),
                LauncherWindowController.FormatRejitStatus(RejitStatus.Failed),
                LauncherWindowController.FormatRejitStatus(RejitStatus.NotObserved),
                LauncherWindowController.DescribeRunningHangul(RunningHangulState.AllHooked)!,
                LauncherWindowController.DescribeRunningHangul(RunningHangulState.SomeUnhooked)!,
                LauncherWindowController.DescribeRunningHangul(RunningHangulState.Pending)!,
                LauncherWindowController.DescribeRunningHangul(RunningHangulState.Unknown)!,
            }, text => text.Contains("HWP 저장 고정") && !text.Contains("저장 모드")));

        // E-2: 겹치지 않는 변환 기본 이름.
        h.Check("export name: no clash keeps the base name",
            LauncherWindowController.SuggestExportPath(@"C:\doc\보고서.hwpx", _ => false)
                .EndsWith(@"보고서 (HWP 변환).hwp", StringComparison.Ordinal));
        h.Check("export name: one clash adds no number, two clashes add a number",
            LauncherWindowController.SuggestExportPath(@"C:\doc\보고서.hwpx",
                path => path.EndsWith("보고서 (HWP 변환).hwp", StringComparison.Ordinal))
                .EndsWith("보고서 (HWP 변환 2).hwp", StringComparison.Ordinal));

        // N-2: 여러 파일은 서로 겹치지 않게 예약한다.
        {
            var plan = LauncherWindowController.SuggestBatchExportPaths(
                [@"C:\doc\a.hwpx", @"C:\doc\b.hwpx"], _ => false);
            h.Check("batch export: each source gets its own destination",
                plan.Count == 2 && plan[0].Destination.EndsWith("a (HWP 변환).hwp", StringComparison.Ordinal) &&
                plan[1].Destination.EndsWith("b (HWP 변환).hwp", StringComparison.Ordinal) &&
                !string.Equals(plan[0].Destination, plan[1].Destination, StringComparison.OrdinalIgnoreCase));
        }

        // E-1: 형제 HWPX 경고와 변환 연결.
        {
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\doc\X.hwp", @"C:\doc\X.hwpx" };
            var times = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
            {
                [@"C:\doc\X.hwp"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                [@"C:\doc\X.hwpx"] = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            };
            string? sibling = LauncherWindowController.FindNewerSiblingHwpx(@"C:\doc\X.hwp",
                files.Contains, path => times[path]);
            string hinted = LauncherWindowController.AppendVerifyHints("HWP 5 형식 구조를 확인했습니다.",
                SavedFileKind.HwpCandidate, @"C:\doc\X.hwp", files.Contains, path => times[path]);
            string hintedHwpx = LauncherWindowController.AppendVerifyHints("HWPX 후보 형식(ZIP)으로 저장됐습니다.",
                SavedFileKind.HwpxCandidate, @"C:\doc\X.hwpx", files.Contains, path => times[path]);
            h.Check("verify: a newer sibling HWPX warns and links to conversion",
                sibling is not null && hinted.Contains("X.hwpx") && hinted.Contains("[HWPX → HWP 변환") &&
                hintedHwpx.Contains("[HWPX → HWP 변환"));
            times[@"C:\doc\X.hwpx"] = new DateTime(2025, 12, 31, 0, 0, 0, DateTimeKind.Utc);
            string quiet = LauncherWindowController.AppendVerifyHints("HWP 5 형식 구조를 확인했습니다.",
                SavedFileKind.HwpCandidate, @"C:\doc\X.hwp", files.Contains, path => times[path]);
            h.Check("verify: an older sibling HWPX stays quiet",
                LauncherWindowController.FindNewerSiblingHwpx(@"C:\doc\X.hwp", files.Contains, path => times[path]) is null &&
                !quiet.Contains("X.hwpx") && !quiet.Contains("[HWPX → HWP 변환"));
        }

        // E-3: 임시 폴더 실행 판정.
        h.Check("temp location: a launcher under %TEMP% warns, elsewhere stays quiet",
            LauncherWindowController.IsTemporaryLaunchLocation(
                Path.Combine(Path.GetTempPath(), "HwpSaveHook", "HwpSaveHook.exe"), Path.GetTempPath()) &&
            !LauncherWindowController.IsTemporaryLaunchLocation(
                @"C:\Programs\HwpSaveHook\HwpSaveHook.exe", Path.GetTempPath()));

        // E-6: 시작 메뉴 상태 문구.
        h.Check("start menu: status names search and pinning when enabled",
            LauncherWindowController.DescribeStartMenuShortcut(IntegrationStatus.Enabled).Contains("Windows 검색") &&
            LauncherWindowController.DescribeStartMenuShortcut(IntegrationStatus.PointsElsewhere).Contains("[다시 만들기]"));

        // E-5: 확인 결정 재사용(취소는 공유하지 않음).
        {
            var stored = new LauncherWindowController.NormalModeDecision(new string('b', 64), "open-normal", DateTime.UtcNow);
            h.Check("normal decision: the same build reuses a recent answer, cancel never does",
                LauncherWindowController.ShouldReuseNormalModeDecision(stored, new string('b', 64), DateTime.UtcNow) &&
                !LauncherWindowController.ShouldReuseNormalModeDecision(
                    new LauncherWindowController.NormalModeDecision(new string('b', 64), "cancel", DateTime.UtcNow),
                    new string('b', 64), DateTime.UtcNow) &&
                !LauncherWindowController.ShouldReuseNormalModeDecision(stored, new string('c', 64), DateTime.UtcNow) &&
                !LauncherWindowController.ShouldReuseNormalModeDecision(stored, new string('b', 64),
                    DateTime.UtcNow.AddMinutes(5)));
            // ISSUE-005: 허용 외 문자열은 재사용하지 않는다.
            h.Check("normal decision: an unknown choice is never reused",
                !LauncherWindowController.ShouldReuseNormalModeDecision(
                    new LauncherWindowController.NormalModeDecision(new string('b', 64), "weird", DateTime.UtcNow),
                    new string('b', 64), DateTime.UtcNow) &&
                !LauncherWindowController.ShouldReuseNormalModeDecision(
                    new LauncherWindowController.NormalModeDecision(new string('b', 64), "", DateTime.UtcNow),
                    new string('b', 64), DateTime.UtcNow) &&
                LauncherWindowController.ShouldReuseNormalModeDecision(
                    new LauncherWindowController.NormalModeDecision(new string('b', 64), "try-build", DateTime.UtcNow),
                    new string('b', 64), DateTime.UtcNow));
        }

        // ISSUE-003: 목록 캐시·시도 시각이 유효하면 갱신을 건너뛴다.
        {
            DateTime now = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
            h.Check("refresh skip: a fresh cache or a fresh attempt skips the network",
                LauncherWindowController.ShouldSkipCatalogRefresh(now.AddMinutes(-1), null, now) &&
                LauncherWindowController.ShouldSkipCatalogRefresh(null, now.AddMinutes(-1), now) &&
                !LauncherWindowController.ShouldSkipCatalogRefresh(now.AddMinutes(-11), now.AddMinutes(-11), now) &&
                !LauncherWindowController.ShouldSkipCatalogRefresh(null, null, now));
        }

        // N-1: 제보용 보고에는 설치 경로가 들어가지 않는다.
        // ISSUE-006: 제품명은 내장 목록 → 로컬 분석 순으로, 온라인 목록 제품을 쓰지 않는다.
        {
            var build = new HwpBuildInfo(HwpBuildKind.Managed, "13.0.0.4288", "한글 2024 기관용", true,
                new Guid("e294e36a-628f-48ba-85ba-699e36a2a293"), "v4.0.30319", 0x0600008D, null)
            {
                TargetCalls = ["IsGovernmentProduct", "GetUniqueHwpxPath"],
            };
            h.Check("build report: product names prefer the known list, then local analysis",
                BuildReport.ResolveProductName(
                    new KnownHwpBuild(new string('d', 64), "목록 제품명", "1.0",
                        new Guid("e294e36a-628f-48ba-85ba-699e36a2a293"), 0x0600008D), build) == "목록 제품명" &&
                BuildReport.ResolveProductName(null, build) == "한글 2024 기관용" &&
                BuildReport.ResolveProductName(null, build with { ProductName = null }) == "한글");
            var entry = BuildReport.BuildCatalogEntry(new string('d', 64), build, "한글 2024 기관용");
            var fields = BuildReport.BuildFields(new string('d', 64), build, null, false, "compatible-needs-opt-in", "1.7.5");
            string text = BuildReport.FormatHumanReadable(fields, entry);
            h.Check("build report: no install path leaks into the shared text",
                !text.Contains("Hwp.exe") && !text.Contains("Users") &&
                text.Contains("targetToken: 0x0600008D") && text.Contains("catalogEntry.source: "));
            h.Check("build report: launcher version, architecture and extra-path verdict are shared",
                fields["launcherVersion"] == "1.7.5" && fields["architecture"] == "x86" &&
                fields["additionalConversionPath"] == "none" &&
                text.Contains("launcherVersion: 1.7.5") && text.Contains("additionalConversionPath: none"));
        }

        // 기능 공백 1·3 회귀: 시작 안내 병합, 백그라운드 업데이트 상태 덮어쓰기 방지, 자가 진단 취소 안내.
        {
            string combined = LauncherWindowController.ComposeStartupNotice("변환 감지됨", "업데이트 완료", "빌드 변경됨");
            h.Check("ux: startup notice preserves conversion alert, update outcome and build change together",
                combined.Contains("변환 감지됨") && combined.Contains("업데이트 완료") && combined.Contains("빌드 변경됨"));
            h.Check("ux: background update check does not overwrite status after another user action",
                LauncherWindowController.ShouldApplyBackgroundUpdateStatus(userInitiated: false, busy: false, keepStatus: false, startGeneration: 1, currentGeneration: 1) &&
                !LauncherWindowController.ShouldApplyBackgroundUpdateStatus(userInitiated: false, busy: false, keepStatus: false, startGeneration: 1, currentGeneration: 2) &&
                LauncherWindowController.ShouldApplyBackgroundUpdateStatus(userInitiated: true, busy: true, keepStatus: true, startGeneration: 1, currentGeneration: 2));
            h.Check("ux: self-test cancel message reminds the user to close the opened copy window",
                LauncherWindowController.SelfTestCanceledMessage.Contains("한글 창") &&
                LauncherWindowController.SelfTestCanceledMessage.Contains("닫아"));
        }

        // 상태 상자의 중요도(색·그림)는 판정값과 맞아야 한다.
        h.Check("ux status: a ready screen still warns when the fix does not apply",
            StatusKinds.ForScan(true, true, hooked, RunningHangulState.None) == StatusKind.Info &&
            StatusKinds.ForScan(true, true, unsupported, RunningHangulState.None) == StatusKind.Warning &&
            StatusKinds.ForScan(true, false, unsupported, RunningHangulState.None) == StatusKind.Info &&
            StatusKinds.ForScan(true, true, noForced, RunningHangulState.None) == StatusKind.Info &&
            StatusKinds.ForScan(true, true, hooked, RunningHangulState.SomeUnhooked) == StatusKind.Warning &&
            StatusKinds.ForScan(false, true, hooked, RunningHangulState.None) == StatusKind.Error &&
            StatusKinds.ForScan(true, true, null, RunningHangulState.None) == StatusKind.Warning);
        h.Check("ux status: turning the switch on is a success only when it takes effect",
            StatusKinds.ForModeToggled(true, hooked, RunningHangulState.None) == StatusKind.Success &&
            StatusKinds.ForModeToggled(true, unsupported, RunningHangulState.None) == StatusKind.Warning &&
            StatusKinds.ForModeToggled(true, hooked, RunningHangulState.SomeUnhooked) == StatusKind.Warning &&
            StatusKinds.ForModeToggled(true, noForced, RunningHangulState.None) == StatusKind.Info &&
            StatusKinds.ForModeToggled(false, hooked, RunningHangulState.None) == StatusKind.Info);
        h.Check("ux status: failed or bypassed saves are errors and outrank a neutral activity",
            StatusKinds.For(RejitStatus.ConversionObserved) == StatusKind.Error &&
            StatusKinds.For(RejitStatus.Failed) == StatusKind.Error &&
            StatusKinds.For(RejitStatus.Applied) == StatusKind.Success &&
            StatusKinds.Combine(StatusKind.Info, StatusKinds.For(RejitStatus.Failed)) == StatusKind.Error &&
            StatusKinds.Combine(StatusKind.Error, StatusKind.Success) == StatusKind.Error &&
            StatusKinds.Combine(StatusKind.Warning, null) == StatusKind.Warning &&
            StatusKinds.For(new SelfTestOutcome(SelfTestVerdict.ConversionObserved, "", null)) == StatusKind.Error &&
            StatusKinds.For(new SelfTestOutcome(SelfTestVerdict.NotSaved, "", null)) == StatusKind.Warning &&
            StatusKinds.For(new SelfTestOutcome(SelfTestVerdict.Passed, "", null)) == StatusKind.Success);
        h.Check("ux status: format check and batch export results",
            StatusKinds.For(SavedFileKind.HwpCandidate, hasNewerSiblingHwpx: false) == StatusKind.Success &&
            StatusKinds.For(SavedFileKind.HwpCandidate, hasNewerSiblingHwpx: true) == StatusKind.Warning &&
            StatusKinds.For(SavedFileKind.HwpxCandidate, false) == StatusKind.Warning &&
            StatusKinds.For(SavedFileKind.Unknown, false) == StatusKind.Warning &&
            StatusKinds.ForBatchExport(3, 0, 0) == StatusKind.Success &&
            StatusKinds.ForBatchExport(2, 1, 0) == StatusKind.Warning &&
            StatusKinds.ForBatchExport(0, 2, 0) == StatusKind.Error);
        h.Check("ux drop: only a single Hangul document is accepted",
            LauncherWindowController.SelectDroppedDocument(["C:\\a.HWP"]) == "C:\\a.HWP" &&
            LauncherWindowController.SelectDroppedDocument(["C:\\a.hwpx"]) is not null &&
            LauncherWindowController.SelectDroppedDocument(["C:\\a.hwp", "C:\\b.hwp"]) is null &&
            LauncherWindowController.SelectDroppedDocument(["C:\\Hwp.exe"]) is null &&
            LauncherWindowController.SelectDroppedDocument([]) is null);
        h.Check("ux installation names: an unreadable path still gets a usable name",
            HwpBuildInspector.DescribeInstallation("C:\\없는 폴더\\Hwp.exe") == "한글");
        using var cancel = new System.Threading.CancellationTokenSource();
        int calls = 0;
        var batch = await HwpxExport.RunBatchAsync([("a", "A"), ("b", "B"), ("c", "C")], (_, _, _) =>
        {
            calls++;
            cancel.Cancel();
            return Task.FromResult(new HwpxExportResult(null, "cleanup warning"));
        }, _ => { }, cancel.Token);
        h.Check("batch: cancellation between files preserves the committed result and warning",
            calls == 1 && batch.LastFile == "A" && batch.Message.Contains("성공 1건") &&
            batch.Message.Contains("건너뜀 2건") && batch.Message.Contains("cleanup warning"));
    }
}
