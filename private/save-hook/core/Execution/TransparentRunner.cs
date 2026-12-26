using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Launcher.Execution;

/// <summary>
/// 투명 실행(--open)의 사용자 응답. GUI는 WPF 대화상자로 구현하고 테스트는 가짜로 주입한다.
/// </summary>
public interface ITransparentInteraction
{
    /// <summary>
    /// 여러 한글 설치가 발견됐을 때 선택을 요청한다. null이면 자동 선택 모드로 전환한다.
    /// 취소되면 (Confirmed: false)를 돌려준다.
    /// </summary>
    (bool Confirmed, string? SelectedPath) ChooseInstallation(IReadOnlyList<string> choices);

    /// <summary>
    /// HWP 저장 모드를 적용할 수 없어 일반 모드로 열지 묻는다.
    /// canTryThisBuild가 true면 '이 빌드에 실험 적용' 선택지도 보여 준다.
    /// </summary>
    NormalModeChoice ConfirmNormalMode(string detail, bool canTryThisBuild);

    /// <summary>이미 실행 중인 한글에 저장 모드 적용이 불확실해도 문서를 열지 묻는다. true면 진행.</summary>
    bool ConfirmUnverifiedRunning(string reason);
}

/// <summary>일반 모드 확인 대화상자의 응답.</summary>
public enum NormalModeChoice
{
    /// <summary>열지 않는다.</summary>
    Cancel,

    /// <summary>HWP 저장 고정 없이 연다.</summary>
    OpenNormal,

    /// <summary>이 빌드(SHA-256)에만 실험 적용을 승인하고 HWP 저장 고정으로 연다.</summary>
    TryThisBuild,
}

/// <summary>투명 실행의 최종 결과. GUI는 Notice가 있으면 MessageBox로 보여준다.</summary>
public sealed record TransparentResult(int ExitCode, string? NoticeTitle, string? NoticeMessage);

/// <summary>
/// App.xaml.cs의 RunTransparentAsync 전체를 코어로 옮긴 오케스트레이터.
/// GUI에는 ITransparentInteraction 구현과 결과 표시만 남긴다.
/// 판정(대기·재시도·전달 확인)은 모두 여기서 수행해 단위 테스트가 가능하다.
/// </summary>
public static class TransparentRunner
{
    internal static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan RejitTimeout = TimeSpan.FromSeconds(12);
    internal const int MaxStartingRetries = 2;

    private const string Title = "한글 HWP 저장 런처";

    public static Task<TransparentResult> RunAsync(string[] forwardedArgs, string baseDirectory,
        ITransparentInteraction interaction, CancellationToken cancellationToken = default) =>
        RunAsync(forwardedArgs, baseDirectory, interaction, operations: null, cancellationToken);

    internal static async Task<TransparentResult> RunAsync(string[] forwardedArgs, string baseDirectory,
        ITransparentInteraction interaction, TransparentOperations? operations, CancellationToken cancellationToken = default)
    {
        TransparentOperations ops = operations ?? TransparentOperations.Default;
        try
        {
            await Task.Run(ops.RepairAssociation, cancellationToken).ConfigureAwait(false);

            LaunchPlan? plan;
            bool useHook;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var launch = await ops.ResolveLaunchAsync(cancellationToken).ConfigureAwait(false);

                if (launch.Choices.Count > 0)
                {
                    // 여러 문서를 한꺼번에 열면 런처마다 선택 창을 띄운다. 선택은 한 번에 하나만 받고,
                    // 기다리는 동안 다른 런처가 경로를 저장했으면 창 없이 그 선택으로 다시 확인한다.
                    bool proceed = await Task.Run(() => ops.WithChoiceLock(() =>
                    {
                        if (ops.HasPathPreference()) return true;
                        (bool confirmed, string? selected) = interaction.ChooseInstallation(launch.Choices);
                        if (!confirmed) return false;
                        if (selected is string chosen) ops.WriteSelectedPath(chosen);
                        else ops.WriteAutomaticPath();
                        return true;
                    }), cancellationToken).ConfigureAwait(false);
                    if (!proceed) return Ok();
                    continue;
                }

                plan = launch.Plan;
                useHook = launch.UseHook;
                if (launch.Discovered && ops.ReadAutomaticPathEnabled())
                    await Task.Run(() => ops.TryWriteDetectedPath(plan?.HwpPath), cancellationToken).ConfigureAwait(false);
                break;
            }

            if (plan is null)
            {
                return new TransparentResult(3, Title,
                    "한글 실행 파일(Hwp.exe)을 찾을 수 없습니다.\n한글 HWP 저장 런처(HwpSaveHook.exe)를 먼저 실행해 한글 경로를 지정해 주세요.");
            }

            // 한컴 업데이트로 빌드가 바뀌었는지 기록한다. 바뀌었으면 일반 모드 확인 창에서 함께 알린다.
            // 확인 창이 뜨지 않는 실행(그대로 후킹·OFF 등)은 안내를 남겨 두어, 다음에 런처 창을 열 때 알린다.
            string? previousBuild = await Task.Run(() => ops.ObserveBuild(plan), cancellationToken).ConfigureAwait(false);

            // E-4: 미지원 빌드를 만나면 온라인 검증 목록을 그 자리에서 한 번 확인한다.
            // 다중 문서 동시 실행 시 첫 프로세스의 갱신이 끝날 때까지 잠금으로 직렬화하고,
            // 잠금을 얻은 뒤 먼저 로컬 캐시를 재확인해 이미 갱신됐으면 네트워크 없이 즉시 후킹 계획으로 전환한다.
            if (ShouldAskNormalMode(useHook, plan) && plan.ActualSha256 is string unknownSha &&
                HwpBuildCatalog.Find(unknownSha) is null && plan.DistributedBuild is null)
            {
                LaunchPlan beforeRefresh = plan;
                plan = await Task.Run(() => ops.WithCatalogRefreshLock(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    LaunchPlan cachedPlan = ops.ReplanAfterRefresh(beforeRefresh);
                    if (!ShouldAskNormalMode(useHook, cachedPlan)) return cachedPlan;
                    ops.TryRefreshCatalog(cancellationToken);
                    return ops.ReplanAfterRefresh(beforeRefresh);
                }), cancellationToken).ConfigureAwait(false);
            }

            if (ShouldAskNormalMode(useHook, plan))
            {
                // 예: 한컴 자동 업데이트로 Hwp.exe 빌드가 바뀐 경우. 조용히 일반 모드로 열면 HWPX로 저장된다.
                string detail = SaveHookLauncher.DescribePlan(plan);
                if (previousBuild is not null) detail = LauncherWindowController.DescribeBuildChange(previousBuild, plan) + "\n\n" + detail;
                // E-5: 설치본 선택과 같은 잠금으로 확인 창을 한 번만 띄운다. 최근 결정이 있으면 재사용한다.
                LaunchPlan? approvedPlan = null;
                NormalModeChoice choice = await Task.Run(() => ops.WithNormalModeLock(() =>
                {
                    LauncherWindowController.NormalModeDecision? stored = null;
                    try { stored = ops.ReadNormalModeDecision(); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
                    if (stored is not null && plan.ActualSha256 is string sha &&
                        LauncherWindowController.ShouldReuseNormalModeDecision(stored, sha, DateTime.UtcNow) &&
                        (stored.Choice != "try-build" || CanTryThisBuild(plan)))
                    {
                        if (stored.Choice == "open-normal") return NormalModeChoice.OpenNormal;
                        // 캐시는 승인 권한이 없다. 다른 창에서 승인한 현재 계획만 재사용한다.
                        LaunchPlan current = ops.ReplanAfterRefresh(plan);
                        if (current.Hooked && string.Equals(current.ActualSha256, sha, StringComparison.OrdinalIgnoreCase))
                        {
                            approvedPlan = current;
                            return NormalModeChoice.TryThisBuild;
                        }
                    }
                    NormalModeChoice answer = interaction.ConfirmNormalMode(detail, CanTryThisBuild(plan));
                    if (answer == NormalModeChoice.TryThisBuild)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        approvedPlan = ops.ApproveBuild(plan);
                        if (!approvedPlan.Hooked) return answer;
                    }
                    if (answer != NormalModeChoice.Cancel && plan.ActualSha256 is string decidedSha)
                    {
                        try
                        {
                            ops.WriteNormalModeDecision(decidedSha,
                                answer == NormalModeChoice.TryThisBuild ? "try-build" : "open-normal", DateTime.UtcNow);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
                    }
                    return answer;
                }), cancellationToken).ConfigureAwait(false);
                if (previousBuild is not null)
                {
                    LaunchPlan shownPlan = plan;
                    await Task.Run(() => ops.AcknowledgeBuildChange(shownPlan), cancellationToken).ConfigureAwait(false);
                }
                if (choice == NormalModeChoice.Cancel) return Ok();
                if (choice == NormalModeChoice.TryThisBuild)
                {
                    plan = approvedPlan ?? plan;
                    if (!plan.Hooked)
                    {
                        return new TransparentResult(1, Title,
                            "이 빌드에 실험 적용을 승인했지만 HWP 저장 고정을 적용할 수 없습니다.\n" + SaveHookLauncher.DescribePlan(plan));
                    }
                }
            }

            // 여러 문서를 함께 열면 다른 런처가 방금 띄운 한글이 아직 프로파일러·ReJIT 기록 전이라 미적용처럼 보인다.
            // 상태 확인은 잠금 밖에서 그 시작 과정이 끝나기를 기다리고, 잠금 안의 재검증이 시작 중을 알리면 다시 확인한다.
            RunningHangulState? approvedUnverifiedState = null;
            string? log = plan.Hooked ? ops.NewRejitLogPath() : null;
            TransparentLaunchResult result;
            for (int attempt = 0; ; attempt++)
            {
                RunningHangulState running = await ops.ReadSettledStateAsync(plan, cancellationToken).ConfigureAwait(false);
                // 후킹하지 않는 실행(OFF·미지원 빌드)은 다른 설치본이 떠 있어도 문서를 연다.
                if (plan.Hooked && running == RunningHangulState.OtherInstallation)
                {
                    return new TransparentResult(5, Title,
                        "선택한 경로와 다른 한글이 실행 중입니다.\n열린 문서를 저장하고 한글을 모두 닫은 뒤 다시 여세요.");
                }

                if (ShouldAskUnverified(plan, running, approvedUnverifiedState))
                {
                    bool proceed = interaction.ConfirmUnverifiedRunning(UnverifiedReason(running));
                    if (!proceed) return Ok();
                    approvedUnverifiedState = running;
                }

                RunningHangulState? approved = approvedUnverifiedState;
                LaunchPlan launchPlan = plan;
                try
                {
                    result = await Task.Run(() => ops.Launch(baseDirectory, launchPlan, forwardedArgs, log, approved),
                        cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (HangulStartingException) when (ShouldRetryOnStarting(attempt))
                {
                    // 잠금을 놓은 상태에서 다음 반복이 시작 과정이 끝나기를 기다린다.
                }
            }

            using (result.Process)
            {
                if (log is null)
                {
                    if (await Task.Run(() => result.Process.WaitForExit(300), cancellationToken).ConfigureAwait(false))
                    {
                        int code = result.Process.ExitCode;
                        RunningHangulState final = await ops.ReadFinalStateAsync(plan, cancellationToken).ConfigureAwait(false);
                        if (code != 0 || final is RunningHangulState.None or RunningHangulState.Unknown)
                            return new TransparentResult(5, Title,
                                $"한글이 바로 종료되어 문서가 열렸는지 확인하지 못했습니다(종료 코드 {code}). 열린 한글 창을 확인하세요.");
                    }
                }
                else
                {
                    RejitStatus status = await ops.WaitRejitAsync(result.Process, log, plan.TargetToken, cancellationToken).ConfigureAwait(false);
                    if (status == RejitStatus.ConversionObserved)
                    {
                        return new TransparentResult(5, Title, LauncherWindowController.ConversionObservedMessage);
                    }
                    if (status is RejitStatus.NotObserved or RejitStatus.ProcessExited or RejitStatus.Failed)
                    {
                        // 문서를 넘겨받은 기존 창이 아직 시작 중일 수 있다.
                        RunningHangulState final = await ops.ReadFinalStateAsync(plan, cancellationToken).ConfigureAwait(false);
                        if (!IsForwarded(status, final, approvedUnverifiedState))
                        {
                            return new TransparentResult(5, Title,
                                "열린 한글에 HWP 저장 고정이 적용됐는지 확인하지 못했습니다. 저장한 뒤 런처의 [저장 파일 형식 확인]으로 형식을 확인해 주세요.");
                        }
                        ops.DeleteRejitLog(log);
                    }
                }
            }

            return Ok();
        }
        catch (HangulAlreadyRunningException error)
        {
            return new TransparentResult(5, Title, error.Message);
        }
        catch (TimeoutException)
        {
            return new TransparentResult(4, Title,
                "한글 설치 경로 확인 시간이 초과되었습니다.\n한글 HWP 저장 런처를 실행해 Hwp.exe 경로를 직접 지정해 주세요.");
        }
        catch (Exception error)
        {
            return new TransparentResult(1, Title, $"한글을 실행하지 못했습니다.\n{error.Message}");
        }
    }

    /// <summary>HWP 저장 모드를 적용할 수 없어 일반 모드 확인이 필요하면 true.</summary>
    /// <remarks>강제 변환 코드가 없는 빌드는 일반 실행해도 HWPX로 바뀌지 않으므로 묻지 않는다.</remarks>
    public static bool ShouldAskNormalMode(bool useHook, LaunchPlan plan) =>
        useHook && !plan.Hooked && plan.Reason != SaveHookLauncher.NoForcedHwpxReason;

    /// <summary>
    /// 일반 모드 확인 창에 '이 빌드에 실험 적용'을 보여 줄지. 구조 판정은 통과했지만 실험 적용 동의만 없는 빌드다.
    /// </summary>
    public static bool CanTryThisBuild(LaunchPlan plan) =>
        !plan.Hooked && plan.Reason == SaveHookLauncher.CompatibleNeedsOptInReason &&
        SaveHookSettings.IsSha256Hex(plan.ActualSha256);

    /// <summary>이미 실행 중인 한글의 상태가 불확실해 확인이 필요하면 true.</summary>
    public static bool ShouldAskUnverified(LaunchPlan plan, RunningHangulState running,
        RunningHangulState? approvedUnverifiedState) =>
        plan.Hooked && running is RunningHangulState.SomeUnhooked or RunningHangulState.Unknown &&
        running != approvedUnverifiedState;

    /// <summary>확인 대화상자에 쓰는 사유 문장.</summary>
    public static string UnverifiedReason(RunningHangulState running) => running == RunningHangulState.SomeUnhooked
        ? "이미 실행 중인 한글 창은 HWP 저장 고정 없이 열려 있어 적용하지 못했습니다."
        : "이미 실행 중인 한글 창에 HWP 저장 고정이 적용됐는지 확인할 수 없습니다.";

    /// <summary>종료된 실행이 기존 창으로 문서를 넘긴 경우(true)이면 경고 없이 성공한다.</summary>
    public static bool IsForwarded(RejitStatus status, RunningHangulState final,
        RunningHangulState? approvedUnverifiedState) =>
        status == RejitStatus.ProcessExited &&
        (final is RunningHangulState.AllHooked or RunningHangulState.Pending || final == approvedUnverifiedState);

    /// <summary>시작 중인 한글 때문에 LaunchTransparent가 HangulStartingException을 던지면 재시도한다.</summary>
    public static bool ShouldRetryOnStarting(int attempt) => attempt < MaxStartingRetries;

    internal static bool ShouldRetryOnStarting(Exception error, int attempt) =>
        error is HangulStartingException && ShouldRetryOnStarting(attempt);

    private static TransparentResult Ok() => new(0, null, null);

    internal static void RepairAssociation()
    {
        try
        {
            WindowsIntegration.RepairFileAssociation(WindowsIntegration.GetCurrentLauncherExecutablePath());
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                      or System.Security.SecurityException or InvalidOperationException or ArgumentException)
        {
            // 연결 복구는 부가 기능이다. 실패해도 문서는 연다.
        }
    }
}

/// <summary>투명 실행이 코어 서비스에 접근하는 접점. 기본값은 운영 구현, 테스트는 가짜를 주입한다.</summary>
internal sealed record TransparentOperations(
    Func<CancellationToken, Task<TransparentLaunchResolution>> ResolveLaunchAsync,
    Func<LaunchPlan, CancellationToken, Task<RunningHangulState>> ReadSettledStateAsync,
    Func<LaunchPlan, CancellationToken, Task<RunningHangulState>> ReadFinalStateAsync,
    Func<Process, string, int, CancellationToken, Task<RejitStatus>> WaitRejitAsync,
    Action RepairAssociation,
    Func<string> NewRejitLogPath,
    Action<string?> DeleteRejitLog,
    Action<string> WriteSelectedPath,
    Action WriteAutomaticPath,
    Func<bool> ReadAutomaticPathEnabled,
    Action<string?> TryWriteDetectedPath,
    Func<Func<bool>, bool> WithChoiceLock,
    Func<bool> HasPathPreference,
    Func<string, LaunchPlan, string[], string?, RunningHangulState?, TransparentLaunchResult> Launch)
{
    /// <summary>빌드 변경을 기록하고, 바뀌었으면 이전 빌드 이름을 돌려준다. 기본은 기록하지 않는다(테스트).</summary>
    public Func<LaunchPlan, string?> ObserveBuild { get; init; } = _ => null;

    /// <summary>빌드 변경 안내를 사용자에게 보였다고 기록한다. 기본은 아무것도 하지 않는다(테스트).</summary>
    public Action<LaunchPlan> AcknowledgeBuildChange { get; init; } = _ => { };

    /// <summary>이 빌드를 승인하고 같은 경로의 실행 계획을 다시 만든다. 기본은 계획을 그대로 돌려준다(테스트).</summary>
    public Func<LaunchPlan, LaunchPlan> ApproveBuild { get; init; } = plan => plan;

    /// <summary>E-5: 일반 모드 확인 결정을 읽는다. 기본은 없음(테스트).</summary>
    public Func<LauncherWindowController.NormalModeDecision?> ReadNormalModeDecision { get; init; } = () => null;

    /// <summary>E-5: 일반 모드 확인 결정을 쓴다. cancel은 호출자가 기록하지 않는다. 기본은 아무것도 하지 않는다(테스트).</summary>
    public Action<string, string, DateTime> WriteNormalModeDecision { get; init; } = (_, _, _) => { };

    /// <summary>E-5: 일반 모드 확인 창을 한 번만 띄우는 잠금. 설치 선택과 같은 뮤텍스를 쓴다.</summary>
    public Func<Func<NormalModeChoice>, NormalModeChoice> WithNormalModeLock { get; init; } = action => action();

    /// <summary>E-4: 동시 --open 프로세스의 온라인 검증 목록 갱신을 직렬화하는 잠금.</summary>
    public Func<Func<LaunchPlan>, LaunchPlan> WithCatalogRefreshLock { get; init; } = action => action();

    /// <summary>E-4: 서명된 온라인 검증 목록을 짧은 제한 시간으로 갱신한다. 바뀌면 true. 기본은 false(테스트).</summary>
    public Func<CancellationToken, bool> TryRefreshCatalog { get; init; } = _ => false;

    /// <summary>E-4: 같은 설치 경로의 실행 계획을 다시 만든다. 기본은 계획을 그대로 돌려준다(테스트).</summary>
    public Func<LaunchPlan, LaunchPlan> ReplanAfterRefresh { get; init; } = plan => plan;

    private const string ChoiceMutexName = @"Local\HwpSaveHook.InstallChoice";
    private const string CatalogRefreshMutexName = @"Local\HwpSaveHook.CatalogRefresh";

    /// <summary>
    /// 설치 선택 창을 한 번에 하나만 띄운다. 같은 스레드에서 잡고 놓는다(뮤텍스는 스레드 소유).
    /// 사용자가 창을 오래 열어 두면 기다리던 런처는 시한 뒤 잠금 없이 진행한다(최악이어도 선택 창이 하나 더 뜰 뿐이다).
    /// </summary>
    internal static bool RunWithChoiceLock(Func<bool> action, string mutexName = ChoiceMutexName, TimeSpan? timeout = null)
    {
        using var mutex = new Mutex(false, mutexName);
        bool owns;
        try { owns = mutex.WaitOne(timeout ?? TimeSpan.FromMinutes(5)); }
        catch (AbandonedMutexException) { owns = true; }
        try { return action(); }
        finally { if (owns) mutex.ReleaseMutex(); }
    }

    internal static T RunWithChoiceLockResult<T>(Func<T> action, string mutexName = ChoiceMutexName, TimeSpan? timeout = null)
    {
        using var mutex = new Mutex(false, mutexName);
        bool owns;
        try { owns = mutex.WaitOne(timeout ?? TimeSpan.FromMinutes(5)); }
        catch (AbandonedMutexException) { owns = true; }
        try { return action(); }
        finally { if (owns) mutex.ReleaseMutex(); }
    }

    /// <summary>직접 지정한 경로나 [자동 선택] 선호가 저장돼 있으면 true. 읽지 못하면 다시 확인하도록 true.</summary>
    internal static bool ReadPathPreference()
    {
        try
        {
            var (selected, automatic) = SaveHookSettings.ReadPathPreference();
            return selected is not null || automatic;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return true; }
    }

    internal static TransparentOperations Default { get; } = new(
        ResolveLaunchAsync: outer => HwpInstallations.InspectWithTimeoutAsync(inspect =>
        {
            LaunchPathResolution path = HwpInstallations.ResolveLaunchPath(inspect);
            inspect.ThrowIfCancellationRequested();
            if (path.Path is null) return new TransparentLaunchResolution(null, false, path.Discovered, path.Choices);
            bool enabled = SaveHookSettings.ReadHookEnabled();
            LaunchPlan resolved = SaveHookLauncher.CreateUserPlan(path.Path,
                forceRunWithoutHook: !enabled, allowCompatible: SaveHookSettings.ReadCompatibleEnabled());
            return new TransparentLaunchResolution(resolved, enabled, path.Discovered, path.Choices);
        }, TransparentRunner.ResolveTimeout, outer),
        ReadSettledStateAsync: (plan, token) => Task.Run(() => plan.Hooked
            ? HangulProcesses.WaitForSettledStateForPath(plan.HwpPath, plan.TargetToken, token)
            : HangulProcesses.GetStateForPath(plan.HwpPath), token),
        ReadFinalStateAsync: (plan, token) => Task.Run(() => plan.Hooked
            ? HangulProcesses.WaitForSettledStateForPath(plan.HwpPath, plan.TargetToken, token)
            : HangulProcesses.GetStateForPath(plan.HwpPath), token),
        WaitRejitAsync: (process, log, targetToken, token) => RejitLog.WaitAsync(process, log,
            waitForCompilation: false, TransparentRunner.RejitTimeout, token, targetToken: targetToken),
        RepairAssociation: TransparentRunner.RepairAssociation,
        NewRejitLogPath: RejitLog.NewPath,
        DeleteRejitLog: RejitLog.TryDelete,
        WriteSelectedPath: path => SaveHookSettings.WriteSelectedPath(path),
        WriteAutomaticPath: () => SaveHookSettings.WriteAutomaticPath(),
        ReadAutomaticPathEnabled: () => SaveHookSettings.ReadAutomaticPathEnabled(),
        TryWriteDetectedPath: path => SaveHookSettings.TryWriteDetectedPath(path),
        WithChoiceLock: action => RunWithChoiceLock(action),
        HasPathPreference: ReadPathPreference,
        Launch: (baseDirectory, plan, arguments, log, approved) => UpdateTransaction.UseRuntimeFiles(baseDirectory,
            () => SaveHookLauncher.LaunchTransparent(plan, arguments, log, approved)))
    {
        ObserveBuild = ObserveBuildDefault,
        AcknowledgeBuildChange = plan =>
        {
            if (plan.ActualSha256 is string sha) SaveHookSettings.AcknowledgeBuildChange(plan.HwpPath, sha);
        },
        ApproveBuild = ApproveBuildDefault,
        ReadNormalModeDecision = ReadNormalModeDecisionDefault,
        WriteNormalModeDecision = (sha, choice, decided) =>
        {
            try { SaveHookSettings.WriteNormalModeDecision(sha, choice, decided); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        },
        TryRefreshCatalog = TryRefreshCatalogDefault,
        ReplanAfterRefresh = ReplanAfterRefreshDefault,
        WithCatalogRefreshLock = action => RunWithChoiceLockResult(action, CatalogRefreshMutexName, TimeSpan.FromSeconds(10)),
        WithNormalModeLock = action => RunWithChoiceLockResult(action),
    };

    internal static LauncherWindowController.NormalModeDecision? ReadNormalModeDecisionDefault()
    {
        try
        {
            var stored = SaveHookSettings.ReadNormalModeDecision();
            return stored is var (sha, choice, decided)
                ? new LauncherWindowController.NormalModeDecision(sha, choice, decided)
                : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    internal static bool TryRefreshCatalogDefault(CancellationToken outer)
    {
        // E-4: 갱신은 판정이 막힌 순간에만 한 번. 목록 캐시와 마지막 시도(성공·실패 공통)가
        // N분 안에 있으면 네트워크 없이 건너뛴다. 오프라인에서 매 실행마다 기다리지 않게 한다.
        DateTime now = DateTime.UtcNow;
        try
        {
            string cache = HwpSaveHook.Launcher.Update.SignedBuildCatalog.GetCachePath();
            DateTime? cacheWritten = File.Exists(cache) ? File.GetLastWriteTimeUtc(cache) : null;
            DateTime? attempt;
            try { attempt = SaveHookSettings.ReadCatalogRefreshAttempt(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { attempt = null; }
            if (LauncherWindowController.ShouldSkipCatalogRefresh(cacheWritten, attempt, now)) return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        // 동시 실행된 다른 런처도 같은 창 안에서 다시 시도하지 않게 먼저 기록한다.
        try { SaveHookSettings.WriteCatalogRefreshAttempt(now); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(outer);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try { return HwpSaveHook.Launcher.Update.SignedBuildCatalog.Refresh(cancellationToken: timeout.Token); }
        catch (Exception error) when (error is IOException or InvalidDataException or FormatException
                                      or System.Security.Cryptography.CryptographicException or InvalidOperationException
                                      or UnauthorizedAccessException or OperationCanceledException)
        {
            // ManifestExpiredException은 FormatException 파생이므로 포함된다.
            return false;
        }
    }

    internal static LaunchPlan ReplanAfterRefreshDefault(LaunchPlan plan) =>
        SaveHookLauncher.CreateUserPlan(plan.HwpPath, forceRunWithoutHook: false,
            allowCompatible: SaveHookSettings.ReadCompatibleEnabled());

    internal static string? ObserveBuildDefault(LaunchPlan plan)
    {
        if (plan.ActualSha256 is not string sha) return null;
        try { return SaveHookSettings.ObserveBuild(plan.HwpPath, sha, plan.BuildLabel); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null; // 기록은 안내용이다. 실패해도 문서는 연다.
        }
    }

    internal static LaunchPlan ApproveBuildDefault(LaunchPlan plan)
    {
        if (plan.ActualSha256 is not string sha) return plan;
        SaveHookSettings.ApproveBuild(sha);
        return SaveHookLauncher.CreateUserPlan(plan.HwpPath, forceRunWithoutHook: false,
            allowCompatible: SaveHookSettings.ReadCompatibleEnabled());
    }
}

/// <summary>설치 경로 확인 결과. Choices가 비어 있지 않으면 사용자가 직접 고른다.</summary>
internal sealed record TransparentLaunchResolution(
    LaunchPlan? Plan, bool UseHook, bool Discovered, IReadOnlyList<string> Choices);
