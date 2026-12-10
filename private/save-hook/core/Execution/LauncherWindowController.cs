using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Launcher.Execution;

internal enum LaunchPrecheckOutcome
{
    Proceed,
    PathChanged,
    ModeChanged,
    NeedsReview,
}

internal sealed record LaunchPrecheckResult(
    LaunchPrecheckOutcome Outcome,
    LaunchPlan? Plan,
    string? ChangedPath);

internal enum UpdatePreflightOutcome
{
    Ready,
    InvalidExecutableName,
    ReadOnlyDirectory,
    OtherLauncherRunning,
}

internal sealed record UpdatePreflightResult(
    UpdatePreflightOutcome Outcome,
    string? Message,
    bool OpenReleasesPage);

/// <summary>
/// MainWindow의 실행 사전 검사·업데이트 사전 검증·상태 문구 판정을 WPF에서 분리한 순수 컨트롤러.
/// GUI(.NET Framework 4.8)와 테스트(.NET 10)가 같은 판정 로직을 공유한다.
/// </summary>
internal static class LauncherWindowController
{
    public static bool ShouldEnableLaunch(bool busy, bool modeAvailable, LaunchPlan? plan, string currentPathText) =>
        !busy && modeAvailable && plan is not null &&
        string.Equals(currentPathText, plan.HwpPath, StringComparison.OrdinalIgnoreCase);

    public static string GetLaunchButtonLabel(bool useHook, LaunchPlan? plan) =>
        !useHook || plan?.Hooked == false ? "고정 없이 열기" : "한글 열기";

    /// <summary>
    /// 'HWP 저장 고정' 스위치 아래에 보이는 실제 효과. 스위치 상태만이 아니라 선택한 한글에 적용되는지까지 알린다.
    /// </summary>
    public static string DescribeSaveMode(bool useHook, LaunchPlan? plan)
    {
        if (!useHook)
            return "꺼짐 · 한글을 기본 동작대로 엽니다. 기관용 한글에서는 .hwp 문서가 HWPX로 저장될 수 있습니다.";
        if (plan is null)
            return "켜짐 · 사용할 한글을 찾으면 [한글 열기], 바탕화면 아이콘, 문서 더블클릭에 적용됩니다.";
        if (plan.Hooked)
            return "켜짐 · [한글 열기], 바탕화면 아이콘, 문서 더블클릭으로 연 한글은 .hwp 문서를 HWP 형식 그대로 저장합니다.";
        return plan.Reason switch
        {
            SaveHookLauncher.NoForcedHwpxReason =>
                "켜짐 · 선택한 한글은 HWPX로 강제 저장하지 않아 고정이 필요 없습니다.",
            "compatible-needs-opt-in" =>
                "켜짐 · 선택한 한글은 검증 목록에 없어 아직 적용되지 않습니다. [이 빌드에 실험 적용]을 누르거나 [고급 설정]에서 실험 옵션을 켜면 적용할 수 있습니다.",
            _ => "켜짐 · 하지만 선택한 한글에는 적용할 수 없습니다. 아래 '사용할 한글'에서 사유를 확인하세요.",
        };
    }

    /// <summary>스위치를 바꾼 직후 안내. 이미 열린 한글 창에는 적용되지 않는다는 점을 함께 알린다.</summary>
    public static string FormatSaveModeToggled(bool enabled) => enabled
        ? "HWP 저장 고정을 켰습니다. 이제 여는 한글부터 적용됩니다. 이미 열려 있는 한글 창은 저장하고 닫은 뒤 다시 열어 주세요."
        : "HWP 저장 고정을 껐습니다. 이제 여는 한글은 기본 동작대로 저장합니다(기관용 한글에서는 HWPX로 바뀔 수 있습니다).";

    /// <summary>
    /// 경로 카드에 덧붙이는 행동 안내. 적용할 수 없는 한글이어도 스위치를 끌 필요 없이 바로 열 수 있음을 알린다.
    /// </summary>
    public static string? DescribeLaunchHint(bool useHook, LaunchPlan? plan) =>
        useHook && plan is { Hooked: false } && plan.Reason is not (SaveHookLauncher.NoForcedHwpxReason or "forced-no-hook")
            ? "[고정 없이 열기]로 바로 열 수 있습니다. 스위치를 끌 필요는 없습니다."
            : null;

    /// <summary>바탕화면 바로가기 상태 문구.</summary>
    public static string DescribeShortcut(IntegrationStatus state, string shortcutName) => state switch
    {
        IntegrationStatus.Enabled =>
            $"바탕화면에 '{Path.GetFileNameWithoutExtension(shortcutName)}' 아이콘이 있습니다. 누르면 런처 창 없이 한글이 열립니다.",
        IntegrationStatus.PointsElsewhere =>
            "바탕화면 아이콘이 다른 위치의 런처를 가리킵니다. [다시 만들기]로 고쳐 주세요.",
        _ => "런처 창 없이 한글을 바로 여는 바탕화면 아이콘을 만듭니다.",
    };

    /// <summary>
    /// 문서 더블클릭 연동 상태 문구. 연동이 켜져 있어도 저장 고정이 꺼져 있으면 고정 없이 열린다는 점을 알린다.
    /// </summary>
    public static string DescribeAssociation(IntegrationStatus state, bool optedIn, bool useHook, string? defaultApp) => state switch
    {
        IntegrationStatus.Enabled => useHook
            ? "켜짐 · 탐색기에서 한글 문서(.hwp·.hwpx 등)를 더블클릭해도 HWP 저장 고정이 적용됩니다."
            : "켜짐 · 문서는 이 런처를 거쳐 열리지만 'HWP 저장 고정'이 꺼져 있어 기본 동작대로 열립니다.",
        IntegrationStatus.PointsElsewhere =>
            "다른 위치의 런처와 연결되어 있습니다. 스위치를 켜면 지금 이 런처로 바꿉니다.",
        IntegrationStatus.OtherDefaultApp =>
            $"지금 .hwp 기본 앱이 한글이 아닌 '{defaultApp ?? "다른 앱"}'입니다. " +
            "Windows 설정 > 앱 > 기본 앱에서 .hwp를 한글로 지정해야 더블클릭에 적용됩니다." +
            (optedIn ? "" : " 지정한 뒤 스위치를 켜세요."),
        _ => "꺼짐 · 켜면 탐색기에서 한글 문서를 더블클릭할 때도 HWP 저장 고정이 적용됩니다.",
    };

    /// <summary>실행 중인 한글의 HWP 저장 고정 적용 여부 안내. 실행 중인 한글이 없으면 null.</summary>
    public static string? DescribeRunningHangul(RunningHangulState state) => state switch
    {
        RunningHangulState.AllHooked =>
            "HWP 저장 고정이 적용된 한글이 이미 열려 있습니다. 그 창에서 문서를 열고 저장하면 됩니다.",
        RunningHangulState.SomeUnhooked =>
            "HWP 저장 고정 없이 열린 한글이 있습니다(시작 메뉴·작업 표시줄 등으로 연 경우). " +
            "그 창에서 저장하면 HWPX로 바뀔 수 있으니 문서를 저장하고 한글을 모두 닫은 뒤 [한글 열기]로 다시 여세요.",
        RunningHangulState.Pending =>
            "열려 있는 한글에 HWP 저장 고정을 준비했습니다. 처음 저장할 때 적용됩니다.",
        RunningHangulState.Unknown =>
            "열려 있는 한글에 HWP 저장 고정이 적용됐는지 확인할 수 없습니다. 문서를 저장하고 한글을 닫은 뒤 [한글 열기]로 다시 여세요.",
        _ => null,
    };

    /// <summary>
    /// HangulAlreadyRunningException 발생 시 실제 한글 상태를 우선 안내하고, 실행 중인 한글이 없으면
    /// 뮤텍스 경합 사유(내보내기·업데이트 진행 중 등) 원본 메시지를 보존한다.
    /// </summary>
    public static string FormatBusyLaunchMessage(RunningHangulState state, string? fallbackErrorMessage) =>
        DescribeRunningHangul(state)
        ?? (string.IsNullOrWhiteSpace(fallbackErrorMessage)
            ? "실행 중인 한글을 종료한 뒤 다시 시도하세요."
            : fallbackErrorMessage!);

    public static string FormatUpdateOutcome(UpdateResult result) =>
        result.Status == "applied"
            ? $"{result.Version} 버전으로 업데이트했습니다."
            : $"업데이트를 완료하지 못했습니다. {result.Message}";

    public static string FormatRejitStatus(RejitStatus status) => status switch
    {
        RejitStatus.RequestAccepted => "HWP 저장 고정을 준비했습니다. 처음 저장할 때 적용됩니다.",
        RejitStatus.Applied => "열린 한글에 HWP 저장 고정이 적용됐습니다.",
        RejitStatus.Failed => "HWP 저장 고정을 적용하지 못했습니다. [실행 로그 열기]와 [저장 파일 형식 확인]으로 확인해 주세요.",
        RejitStatus.ProcessExited => "한글이 HWP 저장 고정 적용을 확인하기 전에 종료됐습니다.",
        RejitStatus.ConversionObserved => ConversionObservedMessage,
        _ => "HWP 저장 고정 적용을 아직 확인하지 못했습니다. 저장한 뒤 [저장 파일 형식 확인]으로 형식을 확인해 주세요.",
    };

    /// <summary>후킹한 한글에서 HWPX 전환이 실제로 일어났을 때의 안내. GUI·더블클릭·CLI가 같은 문구를 쓴다.</summary>
    public const string ConversionObservedMessage =
        "HWP 저장 고정을 적용했는데도 한글이 문서를 HWPX로 바꿔 저장했습니다. 한컴 업데이트로 저장 방식이 바뀐 것으로 보입니다. " +
        "같은 폴더에 생긴 .hwpx 파일을 확인하고, 이 한글 빌드에는 [HWPX → HWP 변환…]을 쓰세요. " +
        "실험 적용을 켰다면 끄고, 이 빌드를 지원하는 런처 업데이트를 기다려 주세요.";

    /// <summary>
    /// 첫 관찰 결과 뒤에도 계속 지켜볼지. 적용 확인(Applied) 뒤에도 한글이 끝날 때까지 HWPX 전환 감지를 지켜본다.
    /// </summary>
    public static bool ShouldContinueObserving(RejitStatus status) =>
        status is RejitStatus.RequestAccepted or RejitStatus.NotObserved or RejitStatus.Applied;

    /// <summary>지난 실행에서 기록된 HWPX 전환 감지를 런처를 열 때 알리는 문구. 없으면 null.</summary>
    public static string? DescribeConversionAlerts(IReadOnlyList<ConversionAlert> alerts) => alerts.Count == 0
        ? null
        : $"지난 {alerts[0].WrittenAt:M월 d일 HH:mm}에 HWP 저장 고정을 적용한 한글이 문서를 HWPX로 바꿔 저장한 것이 감지됐습니다" +
          (alerts.Count > 1 ? $"(최근 {alerts.Count}건)" : "") + ". " +
          "한컴 업데이트로 저장 방식이 바뀌었을 수 있습니다. 해당 문서 폴더의 .hwpx 파일을 확인하고 [저장 자가 진단…]으로 다시 확인해 주세요.";

    /// <summary>
    /// 활동 상태 문구를 줄 단위로 잇는다. 빈 항목은 건너뛴다. 시작할 때 빌드 변경 안내가
    /// 뒤이은 상태 문구(실행 중 한글·업데이트 결과·변환 경고)에 덮여 사라지지 않게 함께 보여 준다.
    /// </summary>
    public static string JoinStatus(params string?[] parts) =>
        string.Join("\n", parts.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>한컴 업데이트로 한글 빌드가 바뀌었을 때의 안내.</summary>
    public static string DescribeBuildChange(string previous, LaunchPlan plan) =>
        $"한글이 업데이트됐습니다({previous} → {plan.BuildLabel ?? "새 빌드"}). " +
        (plan.Hooked
            ? "새 빌드에도 HWP 저장 고정을 적용할 수 있습니다. 처음 한 번은 [저장 자가 진단…]으로 결과를 확인해 보세요."
            : plan.Reason == SaveHookLauncher.NoForcedHwpxReason
                ? "새 빌드는 HWPX로 강제 저장하지 않아 고정이 필요 없습니다."
                : "새 빌드에는 아직 HWP 저장 고정을 적용할 수 없습니다. 아래 '사용할 한글'의 안내를 확인하세요.");

    /// <summary>
    /// GUI [한글 열기] 직전에 저장된 설정과 바이너리 상태가 화면 표시 시점과 달라지지 않았는지 판정한다.
    /// </summary>
    public static LaunchPrecheckResult EvaluateLaunchPrecheck(
        LaunchPlan displayedPlan,
        bool expectedMode,
        bool expectedCompatible,
        bool wasManual,
        bool savedMode,
        bool savedCompatible,
        string? savedPath,
        Func<string, string, bool> sameFile,
        Func<string?> resolvePath,
        Func<string, bool, LaunchPlan> createPlan)
    {
        if ((savedPath is null && wasManual) ||
            (savedPath is not null && !sameFile(savedPath, displayedPlan.HwpPath)))
        {
            return new LaunchPrecheckResult(LaunchPrecheckOutcome.PathChanged, null, savedPath);
        }

        if (savedMode != expectedMode || savedCompatible != expectedCompatible)
        {
            return new LaunchPrecheckResult(LaunchPrecheckOutcome.ModeChanged, null, null);
        }

        string? path = resolvePath();
        if (path is null) throw new InvalidOperationException("선택한 한글 실행 파일을 찾을 수 없습니다.");

        var (currentPlan, modeChanged) = SaveHookLauncher.RecheckLaunchPlan(
            displayedPlan, savedMode, forceNormal => createPlan(path, forceNormal));
        return new LaunchPrecheckResult(
            modeChanged ? LaunchPrecheckOutcome.NeedsReview : LaunchPrecheckOutcome.Proceed,
            currentPlan,
            null);
    }

    /// <summary>업데이트 다운로드 전에 실행 파일명, 설치 폴더 쓰기 권한, 동시 실행 런처 존재를 검사한다.</summary>
    public static UpdatePreflightResult ValidateUpdatePreflight(
        string launcherExecutable,
        Func<string, bool> canWrite,
        Func<string, int> countOtherLaunchers)
    {
        if (!UpdateInstaller.IsExpectedLauncherExecutable(launcherExecutable))
        {
            return new UpdatePreflightResult(
                UpdatePreflightOutcome.InvalidExecutableName,
                $"실행 파일 이름이 {UpdateInstaller.RequiredFiles[0]}여야 자동 업데이트할 수 있습니다. 릴리스 페이지에서 새 ZIP을 받아 교체하세요.",
                OpenReleasesPage: true);
        }

        string installDir = Path.GetDirectoryName(launcherExecutable)!;
        if (!canWrite(installDir))
        {
            return new UpdatePreflightResult(
                UpdatePreflightOutcome.ReadOnlyDirectory,
                "설치 폴더에 쓸 수 없어 자동 업데이트를 할 수 없습니다. 릴리스 페이지에서 새 ZIP을 받아 직접 교체하세요.",
                OpenReleasesPage: true);
        }

        if (countOtherLaunchers(launcherExecutable) > 0)
        {
            return new UpdatePreflightResult(
                UpdatePreflightOutcome.OtherLauncherRunning,
                "같은 위치에서 실행 중인 다른 런처 창(또는 문서 열기 확인 창)이 있습니다. 모두 닫은 뒤 다시 설치하세요.",
                OpenReleasesPage: false);
        }

        return new UpdatePreflightResult(UpdatePreflightOutcome.Ready, null, OpenReleasesPage: false);
    }
}
