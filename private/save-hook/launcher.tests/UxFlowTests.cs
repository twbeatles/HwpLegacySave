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
