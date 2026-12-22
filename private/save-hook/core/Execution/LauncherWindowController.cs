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
            return "꺼짐 · 한글 기본 동작대로 엽니다. 기관용 한글은 .hwp 문서를 HWPX로 바꿔 저장할 수 있습니다.";
        if (plan is null)
            return "켜짐 · 사용할 한글을 찾으면 적용됩니다.";
        if (plan.Hooked)
            return "켜짐 · 이 런처·바탕화면 아이콘·문서 더블클릭으로 연 한글은 .hwp 문서를 HWP 형식 그대로 저장합니다.";
        return plan.Reason switch
        {
            SaveHookLauncher.NoForcedHwpxReason =>
                "켜짐 · 이 한글은 원래 HWPX로 바꾸지 않아 고정이 필요 없습니다.",
            "compatible-needs-opt-in" =>
                "켜짐 · 이 한글은 검증 목록에 없어 아직 적용되지 않습니다. 아래 [이 빌드에 실험 적용]이나 [고급 설정]에서 켤 수 있습니다.",
            _ => "켜짐 · 하지만 이 한글에는 적용할 수 없습니다. 아래 '사용할 한글'에서 이유를 확인하세요.",
        };
    }

    /// <summary>
    /// 스위치는 켜져 있는데 선택한 한글에 실제로 적용되지 않는 상태. 화면에서 경고색으로 보여 스위치만 보고 안심하지 않게 한다.
    /// 강제 전환이 없어 고정이 필요 없는 한글은 경고가 아니다.
    /// </summary>
    public static bool SaveModeNeedsAttention(bool useHook, LaunchPlan? plan) =>
        useHook && plan is { Hooked: false } && plan.Reason is not (SaveHookLauncher.NoForcedHwpxReason or "forced-no-hook");

    /// <summary>
    /// 스위치를 바꾼 직후 안내. <paramref name="plan"/>과 <paramref name="running"/>을 주면(GUI) 선택한 한글에 실제로 적용되는지,
    /// 지금 열려 있는 한글이 어떻게 되는지, 다음에 무엇을 누르면 되는지까지 알린다. 주지 않으면(CLI) 일반 안내를 돌려준다.
    /// </summary>
    public static string FormatSaveModeToggled(bool enabled, LaunchPlan? plan = null, RunningHangulState? running = null)
    {
        if (!enabled)
        {
            const string off = "HWP 저장 고정을 껐습니다. 이제 여는 한글은 기본 동작대로 저장합니다(기관용 한글은 HWPX로 바뀔 수 있습니다).";
            return running is RunningHangulState.AllHooked or RunningHangulState.Pending
                ? off + " 이미 열려 있는 한글 창은 닫을 때까지 고정이 유지됩니다."
                : off;
        }

        if (plan is { Hooked: false })
        {
            return plan.Reason == SaveHookLauncher.NoForcedHwpxReason
                ? "HWP 저장 고정을 켰습니다. 이 한글은 원래 HWPX로 바꾸지 않아 고정 없이 엽니다."
                : "HWP 저장 고정을 켰지만 이 한글에는 적용되지 않습니다. 위 안내를 확인하세요.";
        }

        return running switch
        {
            null => "HWP 저장 고정을 켰습니다. 이제 여는 한글부터 적용됩니다. 이미 열려 있는 한글 창은 저장하고 닫은 뒤 다시 열어 주세요.",
            RunningHangulState.None => "HWP 저장 고정을 켰습니다. [한글 열기]를 누르세요.",
            RunningHangulState.AllHooked or RunningHangulState.Pending =>
                "HWP 저장 고정을 켰습니다. 지금 열려 있는 한글에도 이미 적용돼 있습니다.",
            _ => "HWP 저장 고정을 켰습니다. 하지만 지금 열려 있는 한글에는 적용되지 않습니다. 문서를 저장하고 한글을 닫은 뒤 [한글 열기]로 다시 여세요.",
        };
    }

    /// <summary>
    /// 경로 칸에 입력한 값이 아직 반영(Enter·[사용])되지 않았는지. 이때 [한글 열기]가 잠기므로 이유를 함께 보여 준다
    /// (<see cref="ShouldEnableLaunch"/>와 같은 비교라 칸을 비운 경우도 포함한다). 쓰는 한글이 없으면 잠글 이유가 따로 있으므로 false.
    /// </summary>
    public static bool NeedsPathConfirmation(LaunchPlan? plan, string? currentPathText) =>
        plan is not null && !string.Equals(currentPathText ?? "", plan.HwpPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>경로 입력이 실행 가능한 Hwp.exe로 이어지지 않았을 때. 이전 한글을 계속 쓰는지까지 알린다.</summary>
    public static string FormatPathNotFound(string input, LaunchPlan? previous) =>
        $"'{input.Trim().Trim('"')}'에서 한글 실행 파일(Hwp.exe)을 찾지 못했습니다." +
        (previous is null ? " 설치 폴더나 Hwp.exe를 다시 지정하세요." : " 이전에 쓰던 한글을 그대로 사용합니다.");

    /// <summary>
    /// 경로 카드에 덧붙이는 행동 안내. 적용할 수 없는 한글이어도 스위치를 끌 필요 없이 바로 열 수 있음을 알린다.
    /// </summary>
    public static string? DescribeLaunchHint(bool useHook, LaunchPlan? plan) =>
        useHook && plan is { Hooked: false } && plan.Reason is not (SaveHookLauncher.NoForcedHwpxReason or "forced-no-hook")
            ? "[고정 없이 열기]로 바로 열 수 있습니다. 스위치를 끌 필요는 없습니다."
            : null;

    /// <summary>바탕화면 바로가기 상태 문구.</summary>
    public static string DescribeShortcut(IntegrationStatus state, string shortcutName, bool legacyName = false) => state switch
    {
        IntegrationStatus.Enabled when legacyName =>
            $"예전 이름 '{Path.GetFileNameWithoutExtension(WindowsIntegration.LegacyDesktopShortcutName)}' 아이콘을 쓰고 있습니다. " +
            $"[이름 바꾸기]를 누르면 '{Path.GetFileNameWithoutExtension(shortcutName)}'으로 바뀝니다.",
        IntegrationStatus.Enabled =>
            $"바탕화면에 '{Path.GetFileNameWithoutExtension(shortcutName)}' 아이콘이 있습니다. 누르면 런처 창 없이 한글이 열립니다.",
        IntegrationStatus.PointsElsewhere =>
            "바탕화면 아이콘이 다른 위치의 런처를 가리킵니다. [다시 만들기]로 고쳐 주세요.",
        _ => "누르면 런처 창 없이 바로 한글이 열리는 아이콘을 만듭니다.",
    };

    /// <summary>더블클릭 연동이 켜져 있지만 지금은 동작하지 않거나, 다른 런처를 가리키는 상태. 화면에서 경고색으로 보인다.</summary>
    public static bool AssociationNeedsAttention(IntegrationStatus state) =>
        state is IntegrationStatus.OtherDefaultApp or IntegrationStatus.PointsElsewhere;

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
        // 연동을 켜 둔 사용자는 스위치가 ON으로 보이므로, 지금은 동작하지 않는다는 사실을 먼저 알린다.
        IntegrationStatus.OtherDefaultApp => optedIn
            ? $"켜 두었지만 지금은 동작하지 않습니다. .hwp 기본 앱이 '{defaultApp ?? "다른 앱"}'(으)로 바뀌었습니다. " +
              "Windows 설정 > 앱 > 기본 앱에서 .hwp를 한글로 바꾸세요."
            : $"지금 .hwp 기본 앱이 한글이 아닌 '{defaultApp ?? "다른 앱"}'입니다. " +
              "Windows 설정 > 앱 > 기본 앱에서 .hwp를 한글로 바꾼 뒤 스위치를 켜세요.",
        _ => "꺼짐 · 켜면 탐색기에서 한글 문서를 더블클릭해 열 때도 HWP 저장 고정이 적용됩니다.",
    };

    /// <summary>실행 중인 한글의 HWP 저장 고정 적용 여부 안내. 실행 중인 한글이 없으면 null.</summary>
    public static string? DescribeRunningHangul(RunningHangulState state) => state switch
    {
        RunningHangulState.AllHooked =>
            "HWP 저장 고정이 적용된 한글이 이미 열려 있습니다. 그 창에서 문서를 열고 저장하면 됩니다.",
        RunningHangulState.SomeUnhooked =>
            "HWP 저장 고정 없이 열린 한글이 있습니다(시작 메뉴·작업 표시줄로 연 창). " +
            "그 창에서 저장하면 HWPX로 바뀔 수 있으니, 저장하고 한글을 모두 닫은 뒤 [한글 열기]로 다시 여세요.",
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

    /// <summary>E-2: 변환 출력 기본 이름. 같은 이름의 .hwp가 있으면 " (HWP 변환)", 겹치면 번호를 붙인다.</summary>
    public static string SuggestExportPath(string sourceHwpxPath, Func<string, bool> exists)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(sourceHwpxPath)) ?? "";
        string baseName = Path.GetFileNameWithoutExtension(sourceHwpxPath);
        string candidate = Path.Combine(directory, baseName + " (HWP 변환).hwp");
        if (!exists(candidate)) return candidate;
        for (int index = 2; ; index++)
        {
            candidate = Path.Combine(directory, $"{baseName} (HWP 변환 {index}).hwp");
            if (!exists(candidate)) return candidate;
        }
    }

    /// <summary>N-2: 여러 원본에 E-2 규칙을 순서대로 적용한다. 이미 예약된 이름과는 겹치지 않는다.</summary>
    public static IReadOnlyList<(string Source, string Destination)> SuggestBatchExportPaths(
        IEnumerable<string> sources, Func<string, bool> exists)
    {
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string Source, string Destination)>();
        foreach (string source in sources)
        {
            string candidate = SuggestExportPath(source, path => exists(path) || reserved.Contains(path));
            reserved.Add(candidate);
            result.Add((source, candidate));
        }
        return result;
    }

    /// <summary>N-2: 일괄 HWPX→HWP 변환 요약 문구. 오토메이션 종료 경고(cleanupWarning)가 있으면 누락하지 않고 덧붙인다.</summary>
    public static string FormatBatchExportSummary(int done, IReadOnlyList<string> failures, int skipped,
        string? cleanupWarning = null)
    {
        string summary = $"성공 {done}건" +
            (failures.Count > 0 ? $", 실패 {failures.Count}건\n{string.Join("\n", failures)}" : "") +
            (skipped > 0 ? $", 건너뜀 {skipped}건" : "");
        return string.IsNullOrWhiteSpace(cleanupWarning) ? summary : summary + "\n" + cleanupWarning;
    }

    /// <summary>N-2: 일괄 변환의 현재 진행 문구. 앞선 파일이 실패해도 현재 처리 중인 순번(1부터 시작)을 정확히 표시한다.</summary>
    public static string FormatBatchExportProgress(int currentIndex, int totalCount) =>
        $"HWP 파일로 변환하는 중입니다 ({currentIndex + 1}/{totalCount}). 한글에서 파일 접근을 물으면 허용하세요.";

    /// <summary>창에 끌어다 놓은 파일 중 형식을 확인할 문서. 한글 문서 하나일 때만 받는다.</summary>
    public static string? SelectDroppedDocument(IReadOnlyList<string> files) =>
        files.Count == 1 && Path.GetExtension(files[0]).ToLowerInvariant() is ".hwp" or ".hwpx" ? files[0] : null;

    /// <summary>E-1: .hwp와 같은 폴더·같은 이름이며 더 최근에 수정된 .hwpx 형제 파일.</summary>
    public static string? FindNewerSiblingHwpx(string hwpPath, Func<string, bool> exists,
        Func<string, DateTime> getLastWriteTimeUtc)
    {
        if (!string.Equals(Path.GetExtension(hwpPath), ".hwp", StringComparison.OrdinalIgnoreCase)) return null;
        string? directory = Path.GetDirectoryName(Path.GetFullPath(hwpPath));
        if (directory is null) return null;
        string sibling = Path.Combine(directory, Path.GetFileNameWithoutExtension(hwpPath) + ".hwpx");
        if (!exists(sibling)) return null;
        try
        {
            if (getLastWriteTimeUtc(sibling) > getLastWriteTimeUtc(Path.GetFullPath(hwpPath))) return sibling;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return null;
    }

    /// <summary>E-1: 형제 HWPX 경고 문구. 판정 결과(Kind)는 바꾸지 않는다.</summary>
    public static string FormatSiblingHwpxWarning(string siblingHwpxPath) =>
        $"같은 폴더에 더 최근에 저장된 '{Path.GetFileName(siblingHwpxPath)}'이 있습니다. " +
        "이 문서를 고정 없이 연 한글에서 편집·저장했다면 내용이 그 HWPX에 있을 수 있습니다. " +
        "필요하면 [HWPX → HWP 변환…]으로 HWP를 되찾으세요.";

    /// <summary>E-1: HWPX 후보일 때 변환 연결 문구.</summary>
    public const string HwpxConvertHint =
        "이 HWPX를 HWP로 되돌리려면 [HWPX → HWP 변환…]을 쓰세요. 출력은 같은 폴더에 겹치지 않는 이름으로 제안됩니다.";

    /// <summary>
    /// E-1: 형식 확인 문구에 형제 HWPX 경고와 변환 연결을 덧붙인다.
    /// 판정 결과(Kind)와 CLI 종료 코드는 바꾸지 않는다.
    /// </summary>
    public static string AppendVerifyHints(string baseNote, Inspection.SavedFileKind kind, string path,
        Func<string, bool> exists, Func<string, DateTime> getLastWriteTimeUtc)
    {
        string note = baseNote;
        string? sibling = kind == Inspection.SavedFileKind.HwpCandidate
            ? FindNewerSiblingHwpx(path, exists, getLastWriteTimeUtc)
            : null;
        if (sibling is not null) note = JoinStatus(note, FormatSiblingHwpxWarning(sibling));
        if (sibling is not null || kind == Inspection.SavedFileKind.HwpxCandidate)
            note = JoinStatus(note, HwpxConvertHint);
        return note;
    }

    /// <summary>E-3: 임시 폴더(ZIP 미리보기 등)에서 실행 중인지. 차단은 아니고 확인용이다.</summary>
    public static bool IsTemporaryLaunchLocation(string launcherExecutablePath, string tempPath)
    {
        try
        {
            string exe = Path.GetFullPath(launcherExecutablePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string temp = Path.GetFullPath(tempPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return exe.StartsWith(temp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>E-3: 임시 폴더 실행 경고 문구.</summary>
    public const string TemporaryLaunchWarning =
        "지금 런처가 임시 폴더에서 실행 중입니다. 이 상태로 바탕화면 아이콘이나 문서 더블클릭 연동을 만들면 " +
        "임시 폴더가 정리된 뒤 끊어집니다. 압축을 푼 고정 폴더(예: %LOCALAPPDATA%\\Programs\\HwpSaveHook)에서 실행한 뒤 다시 시도하세요.";

    /// <summary>E-6: 시작 메뉴 바로가기 이름(버전 중립).</summary>
    public const string StartMenuShortcutName = "한글 (HWP 저장).lnk";

    /// <summary>E-6: 시작 메뉴 바로가기 상태 문구.</summary>
    public static string DescribeStartMenuShortcut(IntegrationStatus state) => state switch
    {
        IntegrationStatus.Enabled =>
            "시작 메뉴에 '한글 (HWP 저장)'이 있습니다. Windows 검색에서 찾아 열 수 있고, 우클릭으로 작업 표시줄에 고정할 수 있습니다.",
        IntegrationStatus.PointsElsewhere =>
            "시작 메뉴 항목이 다른 위치의 런처를 가리킵니다. [다시 만들기]로 고쳐 주세요.",
        _ => "시작 메뉴에 '한글 (HWP 저장)'을 만듭니다. Windows 검색이나 작업 표시줄에서 고정이 적용된 한글을 바로 열 수 있습니다.",
    };

    /// <summary>E-4: 목록 캐시와 마지막 시도 시각이 아직 유효하면 온라인 갱신을 건너뛴다.</summary>
    public static bool ShouldSkipCatalogRefresh(DateTime? cacheWrittenUtc, DateTime? lastAttemptUtc,
        DateTime nowUtc, TimeSpan? window = null)
    {
        TimeSpan span = window ?? TimeSpan.FromMinutes(10);
        return IsWithinWindow(cacheWrittenUtc, nowUtc, span) || IsWithinWindow(lastAttemptUtc, nowUtc, span);
    }

    private static bool IsWithinWindow(DateTime? recordedUtc, DateTime nowUtc, TimeSpan window)
    {
        if (recordedUtc is not DateTime at) return false;
        TimeSpan elapsed = nowUtc - at;
        return elapsed >= TimeSpan.Zero && elapsed < window;
    }

    /// <summary>E-5: 일반 모드 확인 결정을 짧게 재사용하기 위한 기록.</summary>
    public sealed record NormalModeDecision(string BuildSha, string Choice, DateTime DecidedUtc);

    /// <summary>E-5: 같은 빌드의 최근 결정을 재사용하면 true. 취소 결정은 공유하지 않는다.</summary>
    public static bool ShouldReuseNormalModeDecision(NormalModeDecision? stored, string? currentSha,
        DateTime nowUtc, TimeSpan? lifetime = null)
    {
        if (stored is null || currentSha is null) return false;
        if (!string.Equals(stored.BuildSha, currentSha, StringComparison.OrdinalIgnoreCase)) return false;
        // 손상·조작된 파일의 임의 문자열이 유효한 답변으로 재사용되지 않게 허용값만 받는다.
        if (!string.Equals(stored.Choice, "open-normal", StringComparison.Ordinal) &&
            !string.Equals(stored.Choice, "try-build", StringComparison.Ordinal)) return false;
        TimeSpan elapsed = nowUtc - stored.DecidedUtc;
        return elapsed >= TimeSpan.Zero && elapsed < (lifetime ?? TimeSpan.FromSeconds(60));
    }

    /// <summary>자가 진단 중 사용자가 취소했을 때 열린 임시 사본 창 닫기를 안내하는 문구.</summary>
    public const string SelfTestCanceledMessage =
        "자가 진단을 취소했습니다. 이미 열린 한글 창(임시 진단 복사본)이 있으면 닫아 주세요.";

    /// <summary>시작 시 변환 감지·업데이트 결과·빌드 변경 안내를 누락 없이 합친다.</summary>
    public static string ComposeStartupNotice(string? conversionAlert, string? updateNotice, string? buildNotice) =>
        JoinStatus(conversionAlert, JoinStatus(updateNotice, buildNotice));

    /// <summary>
    /// 비동기 자동 업데이트 확인 결과가 상태 문구(ActivityStatus)를 갱신해도 되는지 판정한다.
    /// 시작 이후 다른 사용자 작업이 실행됐으면 버튼 텍스트만 바꾸고 상태 문구는 덮어쓰지 않는다.
    /// </summary>
    public static bool ShouldApplyBackgroundUpdateStatus(bool userInitiated, bool busy, bool keepStatus,
        int startGeneration, int currentGeneration) =>
        userInitiated || (!busy && !keepStatus && startGeneration == currentGeneration);
}
