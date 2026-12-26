using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HwpSaveHook.Launcher;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Launcher.Tests;

/// <summary>투명 실행 코어 판정과 오케스트레이션 (TransparentRunner에서 분리된 로직).</summary>
internal static class TransparentRunnerTests
{
    private static LaunchPlan UnhookedPlan() => new(
        @"C:\Hnc\Hwp.exe", false, "forced-no-hook", null, SaveHookLauncher.ProfilerClsid,
        null, SaveHookLauncher.DefaultExpectedSha256,
        new Dictionary<string, string>(StringComparer.Ordinal));

    private static LaunchPlan HookedPlan() => new(
        @"C:\Hnc\Hwp.exe", true, "build-hash-match", @"C:\profiler\HwpSaveHookProfiler.dll",
        SaveHookLauncher.ProfilerClsid, new string('a', 64), SaveHookLauncher.DefaultExpectedSha256,
        new Dictionary<string, string>(StringComparer.Ordinal));

    private sealed class StubInteraction : ITransparentInteraction
    {
        public Func<IReadOnlyList<string>, (bool, string?)> Choose = _ => (false, null);
        public Func<string, bool, NormalModeChoice> NormalMode = (_, _) => NormalModeChoice.Cancel;
        public Func<string, bool> Unverified = _ => false;

        public (bool Confirmed, string? SelectedPath) ChooseInstallation(IReadOnlyList<string> choices) =>
            Choose(choices);

        public NormalModeChoice ConfirmNormalMode(string detail, bool canTryThisBuild) => NormalMode(detail, canTryThisBuild);

        public bool ConfirmUnverifiedRunning(string reason) => Unverified(reason);
    }

    private static TransparentOperations Ops(
        Func<CancellationToken, Task<TransparentLaunchResolution>>? resolve = null,
        Func<LaunchPlan, CancellationToken, Task<RunningHangulState>>? settled = null,
        Action? launched = null,
        Func<Func<bool>, bool>? choiceLock = null,
        Func<bool>? hasPreference = null,
        Action<string>? writeSelected = null) =>
        new(
            ResolveLaunchAsync: resolve ?? (_ => Task.FromResult(new TransparentLaunchResolution(null, false, false, []))),
            ReadSettledStateAsync: settled ?? ((_, _) => Task.FromResult(RunningHangulState.None)),
            ReadFinalStateAsync: (_, _) => Task.FromResult(RunningHangulState.None),
            WaitRejitAsync: (_, _, _, _) => Task.FromResult(RejitStatus.NotObserved),
            RepairAssociation: () => { },
            NewRejitLogPath: () => Path.Combine(Path.GetTempPath(), "hwp-test.log"),
            DeleteRejitLog: _ => { },
            WriteSelectedPath: writeSelected ?? (_ => { }),
            WriteAutomaticPath: () => { },
            ReadAutomaticPathEnabled: () => false,
            TryWriteDetectedPath: _ => { },
            WithChoiceLock: choiceLock ?? (action => action()),
            HasPathPreference: hasPreference ?? (() => false),
            Launch: (_, plan, _, _, _) =>
            {
                launched?.Invoke();
                return new TransparentLaunchResult(Process.GetCurrentProcess(), plan.Hooked);
            });

    public static async Task RunAsync(TestHarness h)
    {
        h.Check("transparent decision: unhooked plan with hook enabled asks normal mode",
            TransparentRunner.ShouldAskNormalMode(true, UnhookedPlan()));
        h.Check("transparent decision: hooked plan never asks normal mode",
            !TransparentRunner.ShouldAskNormalMode(true, HookedPlan()));
        h.Check("transparent decision: hook disabled never asks normal mode",
            !TransparentRunner.ShouldAskNormalMode(false, UnhookedPlan()));

        h.Check("transparent decision: a build without forced-HWPX code never asks normal mode",
            !TransparentRunner.ShouldAskNormalMode(true, UnhookedPlan() with { Reason = SaveHookLauncher.NoForcedHwpxReason }));

        h.Check("transparent decision: running unhooked instance asks for confirmation",
            TransparentRunner.ShouldAskUnverified(HookedPlan(), RunningHangulState.SomeUnhooked, null));
        h.Check("transparent decision: an approved state is not asked again",
            !TransparentRunner.ShouldAskUnverified(HookedPlan(), RunningHangulState.SomeUnhooked, RunningHangulState.SomeUnhooked));
        h.Check("transparent decision: unhooked plan never asks unverified confirmation",
            !TransparentRunner.ShouldAskUnverified(UnhookedPlan(), RunningHangulState.SomeUnhooked, null));
        h.Check("transparent decision: quiet state needs no confirmation",
            !TransparentRunner.ShouldAskUnverified(HookedPlan(), RunningHangulState.None, null));
        h.Check("transparent decision: unverified reason names the failure",
            TransparentRunner.UnverifiedReason(RunningHangulState.SomeUnhooked).Contains("적용하지 못했습니다") &&
            TransparentRunner.UnverifiedReason(RunningHangulState.Unknown).Contains("확인할 수 없습니다"));

        h.Check("transparent decision: an exited child forwarded to a hooked window succeeds",
            TransparentRunner.IsForwarded(RejitStatus.ProcessExited, RunningHangulState.AllHooked, null));
        h.Check("transparent decision: an exited child forwarded to a pending window succeeds",
            TransparentRunner.IsForwarded(RejitStatus.ProcessExited, RunningHangulState.Pending, null));
        h.Check("transparent decision: an exited child matches an approved unverified state",
            TransparentRunner.IsForwarded(RejitStatus.ProcessExited, RunningHangulState.SomeUnhooked, RunningHangulState.SomeUnhooked));
        h.Check("transparent decision: an exited child without a receiving window is reported",
            !TransparentRunner.IsForwarded(RejitStatus.ProcessExited, RunningHangulState.None, null));
        h.Check("transparent decision: a live observation is never treated as forwarded",
            !TransparentRunner.IsForwarded(RejitStatus.Applied, RunningHangulState.AllHooked, null));

        h.Check("transparent decision: starting retries twice",
            TransparentRunner.ShouldRetryOnStarting(0) && TransparentRunner.ShouldRetryOnStarting(1) &&
            !TransparentRunner.ShouldRetryOnStarting(2));

        var stub = new StubInteraction();
        TransparentResult cancelled = await TransparentRunner.RunAsync([], Path.GetTempPath(), stub,
            Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(
                null, false, false, [@"C:\a\Hwp.exe", @"C:\b\Hwp.exe"]))));
        h.Check("transparent run: cancelling the installation choice exits quietly",
            cancelled.ExitCode == 0 && cancelled.NoticeMessage is null);

        TransparentResult missing = await TransparentRunner.RunAsync([], Path.GetTempPath(), stub, Ops());
        h.Check("transparent run: a missing installation reports exit 3",
            missing.ExitCode == 3 && missing.NoticeMessage is not null && missing.NoticeMessage.Contains("Hwp.exe"));

        TransparentResult timeout = await TransparentRunner.RunAsync([], Path.GetTempPath(), stub,
            Ops(resolve: _ => throw new TimeoutException("slow")));
        h.Check("transparent run: a slow installation check reports exit 4", timeout.ExitCode == 4);

        TransparentResult other = await TransparentRunner.RunAsync([], Path.GetTempPath(), stub,
            Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(
                    HookedPlan(), true, false, [])),
                settled: (_, _) => Task.FromResult(RunningHangulState.OtherInstallation)));
        h.Check("transparent run: another installation reports a blocked launch",
            other.ExitCode == 5 && other.NoticeMessage is not null && other.NoticeMessage.Contains("다른 한글"));

        // 감사 ISSUE-001: 후킹하지 않는 실행(OFF)은 다른 설치본이 떠 있어도 문서를 연다.
        int offLaunches = 0;
        TransparentResult offOther = await TransparentRunner.RunAsync([], Path.GetTempPath(), stub,
            Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(UnhookedPlan(), false, false, [])),
                settled: (_, _) => Task.FromResult(RunningHangulState.OtherInstallation),
                launched: () => offLaunches++));
        h.Check("transparent run: hook OFF opens the document even with another installation running",
            offOther.ExitCode == 0 && offOther.NoticeMessage is null && offLaunches == 1);

        int normalLaunches = 0;
        TransparentResult normalOther = await TransparentRunner.RunAsync([], Path.GetTempPath(),
            new StubInteraction { NormalMode = (_, _) => NormalModeChoice.OpenNormal },
            Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(UnhookedPlan(), true, false, [])),
                settled: (_, _) => Task.FromResult(RunningHangulState.OtherInstallation),
                launched: () => normalLaunches++));
        h.Check("transparent run: an accepted normal-mode fallback also opens beside another installation",
            normalOther.ExitCode == 0 && normalOther.NoticeMessage is null && normalLaunches == 1);

        int hookedLaunches = 0;
        TransparentResult hookedOther = await TransparentRunner.RunAsync([], Path.GetTempPath(), stub,
            Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(HookedPlan(), true, false, [])),
                settled: (_, _) => Task.FromResult(RunningHangulState.OtherInstallation),
                launched: () => hookedLaunches++));
        h.Check("transparent run: a hooked plan still refuses another installation without launching",
            hookedOther.ExitCode == 5 && hookedOther.NoticeMessage is not null && hookedLaunches == 0);

        // 감사 갭: 동시에 연 문서마다 설치 선택 창이 뜨지 않게 한다.
        {
            int chooses = 0, resolves = 0, lockUses = 0, writes = 0;
            var chooser = new StubInteraction { Choose = _ => { chooses++; return (true, @"C:\a\Hwp.exe"); } };
            TransparentOperations ChoiceOps(Func<bool> hasPreference) => Ops(
                resolve: _ => Task.FromResult(resolves++ == 0
                    ? new TransparentLaunchResolution(null, false, false, [@"C:\a\Hwp.exe", @"C:\b\Hwp.exe"])
                    : new TransparentLaunchResolution(null, false, false, [])),
                choiceLock: action => { lockUses++; return action(); },
                hasPreference: hasPreference,
                writeSelected: _ => writes++);

            await TransparentRunner.RunAsync([], Path.GetTempPath(), chooser, ChoiceOps(() => false));
            h.Check("transparent run: the installation choice is asked under the choice lock",
                lockUses == 1 && chooses == 1 && writes == 1 && resolves == 2);

            chooses = 0; resolves = 0; lockUses = 0; writes = 0;
            await TransparentRunner.RunAsync([], Path.GetTempPath(), chooser, ChoiceOps(() => true));
            h.Check("transparent run: a choice saved by another launcher skips the dialog",
                lockUses == 1 && chooses == 0 && writes == 0 && resolves == 2);
        }

        {
            string name = @"Local\HwpSaveHook.Test.Choice." + Guid.NewGuid().ToString("N");
            using var held = new Barrier(2);
            using var release = new ManualResetEventSlim();
            var holder = new Thread(() => TransparentOperations.RunWithChoiceLock(() =>
            {
                held.SignalAndWait();
                release.Wait(TimeSpan.FromSeconds(10));
                return true;
            }, name));
            holder.Start();
            held.SignalAndWait();
            var waited = Stopwatch.StartNew();
            bool ran = TransparentOperations.RunWithChoiceLock(() => true, name, TimeSpan.FromMilliseconds(300));
            release.Set();
            holder.Join();
            h.Check("choice lock: a busy lock waits, then proceeds after its timeout",
                ran && waited.ElapsedMilliseconds >= 250);
            bool sequential = TransparentOperations.RunWithChoiceLock(() => true, name, TimeSpan.FromSeconds(1)) &&
                              TransparentOperations.RunWithChoiceLock(() => true, name, TimeSpan.FromSeconds(1));
            h.Check("choice lock: it is released after each use", sequential);
        }

        var refuseNormal = new StubInteraction { NormalMode = (_, _) => NormalModeChoice.Cancel };
        TransparentResult declined = await TransparentRunner.RunAsync([], Path.GetTempPath(), refuseNormal,
            Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(
                    UnhookedPlan(), true, false, []))));
        h.Check("transparent run: declining normal mode exits quietly without launching",
            declined.ExitCode == 0 && declined.NoticeMessage is null);

        // E-4: 온라인 목록 갱신으로 후킹 가능해지면 확인 창 없이 연다.
        {
            string sha = new string('e', 64);
            var unknown = UnhookedPlan() with
            {
                Reason = "target-not-found", ActualSha256 = sha, DistributedBuild = null,
            };
            int prompts = 0, launched = 0;
            TransparentResult refreshed = await TransparentRunner.RunAsync([], Path.GetTempPath(),
                new StubInteraction { NormalMode = (_, _) => { prompts++; return NormalModeChoice.OpenNormal; } },
                Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(unknown, true, false, [])),
                    launched: () => launched++) with
                {
                    TryRefreshCatalog = _ => true,
                    ReplanAfterRefresh = _ => HookedPlan(),
                    WaitRejitAsync = (_, _, _, _) => Task.FromResult(RejitStatus.Applied),
                });
            h.Check("transparent run: a refresh that enables the hook skips the dialog",
                refreshed.ExitCode == 0 && prompts == 0 && launched == 1);
        }

        // E-4: 갱신 실패는 기존 확인 창으로 간다.
        {
            string sha = new string('f', 64);
            var unknown = UnhookedPlan() with
            {
                Reason = "target-not-found", ActualSha256 = sha, DistributedBuild = null,
            };
            int prompts = 0;
            TransparentResult fallback = await TransparentRunner.RunAsync([], Path.GetTempPath(),
                new StubInteraction { NormalMode = (_, _) => { prompts++; return NormalModeChoice.Cancel; } },
                Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(unknown, true, false, []))) with
                {
                    TryRefreshCatalog = _ => false,
                });
            h.Check("transparent run: a failed refresh still asks once",
                fallback.ExitCode == 0 && prompts == 1);
        }

        // ISSUE-001 회귀: 동시 다중 --open 시 온라인 목록 갱신을 직렬화하고 캐시 재계획으로 형제 프로세스 오탐 경고를 막는다.
        {
            string sha = new string('c', 64);
            var unknown = UnhookedPlan() with
            {
                Reason = "target-not-found", ActualSha256 = sha, DistributedBuild = null,
            };
            string refreshMutex = @"Local\HwpSaveHook.Test.CatalogRefresh." + Guid.NewGuid().ToString("N");
            int prompts = 0, refreshCalls = 0, launched = 0;
            bool cachePopulated = false;
            using var contenders = new CountdownEvent(3);
            var tasks = Enumerable.Range(0, 3).Select(_ => TransparentRunner.RunAsync([], Path.GetTempPath(),
                new StubInteraction { NormalMode = (_, _) => { Interlocked.Increment(ref prompts); return NormalModeChoice.OpenNormal; } },
                Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(unknown, true, false, [])),
                    launched: () => Interlocked.Increment(ref launched)) with
                {
                    WithCatalogRefreshLock = action =>
                    {
                        contenders.Signal();
                        return TransparentOperations.RunWithChoiceLockResult(action, refreshMutex, TimeSpan.FromSeconds(10));
                    },
                    TryRefreshCatalog = _ =>
                    {
                        Interlocked.Increment(ref refreshCalls);
                        if (!contenders.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException();
                        Volatile.Write(ref cachePopulated, true);
                        return true;
                    },
                    ReplanAfterRefresh = plan => Volatile.Read(ref cachePopulated) ? HookedPlan() : plan,
                    WaitRejitAsync = (_, _, _, _) => Task.FromResult(RejitStatus.Applied),
                })).ToArray();
            TransparentResult[] results = await Task.WhenAll(tasks);
            h.Check("transparent run: concurrent --open serializes catalog refresh and skips normal-mode dialog for all siblings",
                results.All(r => r.ExitCode == 0) && prompts == 0 && refreshCalls == 1 && launched == 3);
        }

        // ISSUE-001 보조 회귀: Store() == false(동일 issued_at)를 반환받더라도 캐시가 갱신됐으면 재계획해 후킹 실행한다.
        {
            string sha = new string('a', 64);
            var unknown = UnhookedPlan() with
            {
                Reason = "target-not-found", ActualSha256 = sha, DistributedBuild = null,
            };
            int prompts = 0, launched = 0, replanCalls = 0;
            TransparentResult sibling = await TransparentRunner.RunAsync([], Path.GetTempPath(),
                new StubInteraction { NormalMode = (_, _) => { prompts++; return NormalModeChoice.OpenNormal; } },
                Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(unknown, true, false, [])),
                    launched: () => launched++) with
                {
                    TryRefreshCatalog = _ => false,
                    ReplanAfterRefresh = plan => ++replanCalls >= 2 ? HookedPlan() : plan,
                    WaitRejitAsync = (_, _, _, _) => Task.FromResult(RejitStatus.Applied),
                });
            h.Check("transparent run: replans even when TryRefreshCatalog returns false due to sibling cache write",
                sibling.ExitCode == 0 && prompts == 0 && launched == 1);
        }

        // E-5: 최근 결정이 있으면 확인 창을 다시 띄우지 않고, 답을 기록한다.
        {
            string sha = new string('b', 64);
            var unknown = UnhookedPlan() with
            {
                Reason = "target-not-found", ActualSha256 = sha, DistributedBuild = null,
            };
            int prompts = 0, launched = 0;
            var writes = new List<(string Sha, string Choice)>();
            TransparentResult reused = await TransparentRunner.RunAsync([], Path.GetTempPath(),
                new StubInteraction { NormalMode = (_, _) => { prompts++; return NormalModeChoice.OpenNormal; } },
                Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(unknown, true, false, [])),
                    launched: () => launched++) with
                {
                    ReadNormalModeDecision = () =>
                        new LauncherWindowController.NormalModeDecision(sha, "open-normal", DateTime.UtcNow),
                    WriteNormalModeDecision = (s, c, _) => writes.Add((s, c)),
                });
            h.Check("transparent run: a recent normal-mode decision skips the dialog",
                reused.ExitCode == 0 && prompts == 0 && launched == 1 && writes.Count == 0);

            int prompts2 = 0;
            var writes2 = new List<(string Sha, string Choice)>();
            TransparentResult answered = await TransparentRunner.RunAsync([], Path.GetTempPath(),
                new StubInteraction { NormalMode = (_, _) => { prompts2++; return NormalModeChoice.OpenNormal; } },
                Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(unknown, true, false, []))) with
                {
                    WriteNormalModeDecision = (s, c, _) => writes2.Add((s, c)),
                });
            h.Check("transparent run: a fresh normal-mode answer is recorded for the next launcher",
                answered.ExitCode == 0 && prompts2 == 1 && writes2.Count == 1 &&
                writes2[0].Sha == sha && writes2[0].Choice == "open-normal");
        }

        foreach (var (exit, state, expected) in new[]
        {
            (7, RunningHangulState.None, 5), (0, RunningHangulState.None, 5),
            (0, RunningHangulState.SomeUnhooked, 0), (0, RunningHangulState.Unknown, 5)
        })
        {
            var normal = Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(UnhookedPlan(), false, false, []))) with
            {
                Launch = (_, _, _, _, _) =>
                {
                    var child = h.StartSelf("--self-exit", exit.ToString());
                    if (!child.WaitForExit(10000)) throw new TimeoutException();
                    return new TransparentLaunchResult(child, false);
                },
                ReadFinalStateAsync = (_, _) => Task.FromResult(state),
            };
            var result = await TransparentRunner.RunAsync([], Path.GetTempPath(), new StubInteraction(), normal);
            h.Check($"transparent: normal exit {exit}, receiver {state}",
                result.ExitCode == expected && (result.NoticeMessage is null) == (expected == 0));
        }

        var stale = UnhookedPlan() with { ActualSha256 = new string('F', 64), Reason = SaveHookLauncher.CompatibleNeedsOptInReason };
        int askedAgain = 0;
        var staleOps = Ops(resolve: _ => Task.FromResult(new TransparentLaunchResolution(stale, true, false, []))) with
        {
            ReadNormalModeDecision = () => new LauncherWindowController.NormalModeDecision(stale.ActualSha256!, "try-build", DateTime.UtcNow),
            ApproveBuild = _ => throw new InvalidOperationException("cache cannot grant approval"),
        };
        var canceled = await TransparentRunner.RunAsync([], Path.GetTempPath(),
            new StubInteraction { NormalMode = (_, _) => { askedAgain++; return NormalModeChoice.Cancel; } }, staleOps);
        h.Check("transparent: stale try-build without current approval must prompt", askedAgain == 1 && canceled.ExitCode == 0);
    }
}
