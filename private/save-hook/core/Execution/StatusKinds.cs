using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Launcher.Execution;

/// <summary>상태 상자의 중요도. 값이 클수록 먼저 알려야 한다.</summary>
internal enum StatusKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// 판정 결과를 상태 상자의 중요도로 옮긴다. 문구를 뒤져 추측하지 않고 판정값으로만 정해,
/// 실패가 성공처럼(또는 그 반대로) 보이지 않게 한다.
/// </summary>
internal static class StatusKinds
{
    public static StatusKind For(RunningHangulState state) => state switch
    {
        RunningHangulState.AllHooked => StatusKind.Success,
        RunningHangulState.SomeUnhooked or RunningHangulState.Unknown or RunningHangulState.OtherInstallation => StatusKind.Warning,
        _ => StatusKind.Info,
    };

    public static StatusKind For(RejitStatus status) => status switch
    {
        RejitStatus.Applied => StatusKind.Success,
        RejitStatus.Failed or RejitStatus.ConversionObserved => StatusKind.Error,
        RejitStatus.ProcessExited or RejitStatus.NotObserved => StatusKind.Warning,
        _ => StatusKind.Info,
    };

    /// <summary>HWPX도 정상 형식이지만 이 런처의 목적(HWP 유지)에서는 확인이 필요하다.</summary>
    public static StatusKind For(SavedFileKind kind, bool hasNewerSiblingHwpx) => kind == SavedFileKind.HwpCandidate && !hasNewerSiblingHwpx
        ? StatusKind.Success
        : StatusKind.Warning;

    public static StatusKind For(SelfTestOutcome outcome) =>
        outcome.Passed ? StatusKind.Success
        : outcome.Verdict is SelfTestVerdict.ConvertedToHwpx or SelfTestVerdict.ConversionObserved ? StatusKind.Error
        : StatusKind.Warning;

    public static StatusKind For(UpdateResult result) =>
        result.Status == "applied" ? StatusKind.Success : StatusKind.Warning;

    public static StatusKind ForBatchExport(int done, int failed, int skipped) =>
        failed == 0 && skipped == 0 ? StatusKind.Success : done == 0 && failed > 0 ? StatusKind.Error : StatusKind.Warning;

    /// <summary>스위치를 바꾼 직후. 켰는데 적용되지 않거나, 고정 없이 열린 한글이 남아 있으면 경고다.</summary>
    public static StatusKind ForModeToggled(bool enabled, LaunchPlan? plan, RunningHangulState? running)
    {
        if (!enabled) return StatusKind.Info;
        if (LauncherWindowController.SaveModeNeedsAttention(true, plan)) return StatusKind.Warning;
        if (plan is { Hooked: false }) return StatusKind.Info;
        return running is RunningHangulState.SomeUnhooked or RunningHangulState.Unknown or RunningHangulState.OtherInstallation
            ? StatusKind.Warning
            : StatusKind.Success;
    }

    /// <summary>
    /// 탐색을 마친 뒤. "준비됐습니다"라도 스위치가 켜져 있는데 이 한글에 적용되지 않으면 경고로 보인다.
    /// </summary>
    public static StatusKind ForScan(bool modeAvailable, bool useHook, LaunchPlan? plan, RunningHangulState running)
    {
        if (plan is null) return StatusKind.Warning;
        if (!modeAvailable) return StatusKind.Error;
        return Combine(For(running), LauncherWindowController.SaveModeNeedsAttention(useHook, plan) ? StatusKind.Warning : null);
    }

    /// <summary>한 상자에 작업 안내와 저장 고정 관찰 결과가 함께 있을 때 더 중요한 쪽을 따른다.</summary>
    public static StatusKind Combine(StatusKind activity, StatusKind? profiling) =>
        profiling is StatusKind other && other > activity ? other : activity;
}
