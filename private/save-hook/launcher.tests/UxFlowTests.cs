using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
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

    public static Task RunAsync(TestHarness h)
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
                .Contains("'한글 2022 (HWP 저장)'") &&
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
        return Task.CompletedTask;
    }
}
