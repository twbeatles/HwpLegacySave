using System;
using System.IO;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Inspection;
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
        !useHook || plan?.Hooked == false ? "일반 모드로 열기" : "한글 열기";

    /// <summary>실행 중인 한글의 HWP 저장 모드 적용 여부 안내. 실행 중인 한글이 없으면 null.</summary>
    public static string? DescribeRunningHangul(RunningHangulState state) => state switch
    {
        RunningHangulState.AllHooked =>
            "HWP 저장 모드로 실행 중인 한글이 있습니다. 그 창에서 문서를 열고 저장하면 됩니다.",
        RunningHangulState.SomeUnhooked =>
            "HWP 저장 모드 없이 실행된 한글이 있습니다(시작 메뉴·작업 표시줄 등으로 연 경우). " +
            "그 창에서 저장하면 HWPX로 바뀔 수 있으니 문서를 저장하고 한글을 모두 닫은 뒤 이 창에서 다시 여세요.",
        RunningHangulState.Pending =>
            "실행 중인 한글에서 HWP 저장 모드를 요청했습니다. 첫 저장 후 적용 여부를 확인할 수 있습니다.",
        RunningHangulState.Unknown =>
            "실행 중인 한글의 HWP 저장 모드를 확인할 수 없습니다. 문서를 저장하고 종료한 뒤 이 창에서 열어 주세요.",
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
        RejitStatus.RequestAccepted => "HWP 저장 요청이 접수됐습니다. 첫 저장에서 적용 결과를 확인합니다.",
        RejitStatus.Applied => "이 한글 프로세스에 HWP 저장 모드가 적용됐습니다.",
        RejitStatus.Failed => "HWP 저장 모드 적용에 실패했습니다. 실행 로그와 실제 저장 형식을 확인하세요.",
        RejitStatus.ProcessExited => "시작한 한글이 HWP 저장 모드 적용 확인 전에 종료됐습니다.",
        _ => "HWP 저장 모드가 아직 확인되지 않았습니다. 한글의 저장 형식을 확인해 주세요.",
    };

    public static bool ShouldContinueObserving(RejitStatus status) =>
        status is RejitStatus.RequestAccepted or RejitStatus.NotObserved;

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
