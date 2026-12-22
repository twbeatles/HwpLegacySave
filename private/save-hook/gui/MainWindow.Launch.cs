using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HwpSaveHook.Launcher;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;
using Microsoft.Win32;

namespace HwpSaveHook.Gui;

/// <summary>MainWindow 분할: 한글 시작·모드·ReJIT 관찰.</summary>
public partial class MainWindow
{
        private async void Launch_Click(object sender, RoutedEventArgs e)
        {
            await Start();
        }

        private sealed record ModeSnapshot(bool ModeAvailable, bool UseHook, string? ModeError, bool AllowCompatible, string Fingerprint);

        private static ModeSnapshot ReadModeSnapshot()
        {
            bool modeAvailable;
            bool useHook = false;
            string? modeError = null;
            try
            {
                useHook = SaveHookSettings.ReadHookEnabled();
                modeAvailable = true;
            }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                modeAvailable = false;
                modeError = error.Message;
            }
            bool allowCompatible = SaveHookSettings.ReadCompatibleEnabled();
            string fingerprint = ReadExternalPlanFingerprint();
            return new ModeSnapshot(modeAvailable, useHook, modeError, allowCompatible, fingerprint);
        }

        private bool ApplyModeSnapshot(ModeSnapshot snapshot)
        {
            bool previousCompatible = _allowCompatible;
            string previousFingerprint = _planInputFingerprint;
            _isUpdatingUi = true;
            try
            {
                if (snapshot.ModeAvailable)
                {
                    _useHook = snapshot.UseHook;
                    _modeAvailable = true;
                    ModeSwitch.IsChecked = _useHook;
                }
                else
                {
                    _modeAvailable = false;
                    ModeSettingStatus.Text = snapshot.ModeError ?? "";
                }
                _allowCompatible = snapshot.AllowCompatible;
                CompatSwitch.IsChecked = _allowCompatible;
                _planInputFingerprint = snapshot.Fingerprint;
            }
            finally
            {
                _isUpdatingUi = false;
            }
            if (_plan is not null) RefreshBuildStatus();
            UpdateButtons();
            return _allowCompatible != previousCompatible ||
                   !string.Equals(_planInputFingerprint, previousFingerprint, StringComparison.Ordinal);
        }

        private bool RefreshMode() => ApplyModeSnapshot(ReadModeSnapshot());

        private async Task<bool> RefreshModeAsync()
        {
            ModeSnapshot snapshot = await Task.Run(ReadModeSnapshot);
            if (_shutdown.IsCancellationRequested || _busy) return false;
            return ApplyModeSnapshot(snapshot);
        }

        private static string ReadExternalPlanFingerprint()
        {
            string approved = string.Join(",", SaveHookSettings.ReadApprovedBuilds());
            BuildCatalog? catalog = SignedBuildCatalog.LoadCached();
            string catalogIssued = catalog?.IssuedAt.ToString("o") ?? "";
            return approved + "|" + catalogIssued;
        }

        private async Task<bool> RefreshPlanAsync(string hwpPath)
        {
            bool refreshed = false;
            await RunOperation(async () =>
            {
                LaunchPlan updated = await HwpInstallations.InspectWithTimeoutAsync(_ => CreatePlan(hwpPath));
                ShowPlan(updated, _isManualPath);
                refreshed = true;
            });
            return refreshed;
        }

        private async void ModeChanged(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi) return;
            bool selected = ModeSwitch.IsChecked == true;
            if (_modeAvailable && selected == _useHook) return;

            try
            {
                SaveHookSettings.WriteHookEnabled(selected);
                _useHook = selected;
                _modeAvailable = true;
                // 먼저 일반 안내를 보이고, 열려 있는 한글 상태를 확인하면 다음 행동까지 담은 안내로 바꾼다.
                SetStatus(LauncherWindowController.FormatSaveModeToggled(selected, _plan), StatusKinds.ForModeToggled(selected, _plan, running: null));
                if (_plan is not null) RefreshBuildStatus();
                // 더블클릭 연동 문구는 저장 고정 상태를 반영한다.
                RefreshIntegrationStatus();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                _isUpdatingUi = true;
                try { ModeSwitch.IsChecked = _useHook; }
                finally { _isUpdatingUi = false; }
                SetStatus($"HWP 저장 고정 설정을 저장하지 못했습니다. {error.Message}", StatusKind.Error);
                UpdateButtons();
                return;
            }
            UpdateButtons();

            string toggledText = ActivityStatus.Text;
            RunningHangulState running;
            try { running = await Task.Run(HangulProcesses.GetState); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
            {
                return; // 열린 한글 확인은 안내용이다. 실패하면 일반 안내를 그대로 둔다.
            }
            // 그 사이 스위치를 다시 바꿨거나 다른 작업이 문구를 바꿨으면 덮지 않는다.
            if (_useHook != selected || _busy || ActivityStatus.Text != toggledText) return;
            SetStatus(LauncherWindowController.FormatSaveModeToggled(selected, _plan, running), StatusKinds.ForModeToggled(selected, _plan, running));
        }

        private async void CompatChanged(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi) return;
            bool selected = CompatSwitch.IsChecked == true;
            if (selected == _allowCompatible) return;

            try
            {
                SaveHookSettings.WriteCompatibleEnabled(selected);
                _allowCompatible = selected;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                _isUpdatingUi = true;
                try { CompatSwitch.IsChecked = _allowCompatible; }
                finally { _isUpdatingUi = false; }
                SetStatus($"설정을 저장하지 못했습니다. {error.Message}", StatusKind.Error);
                return;
            }

            if (_plan is LaunchPlan current && !await RefreshPlanAsync(current.HwpPath)) return;

            SetStatus(selected
                ? "검증 목록에 없는 한글에도 HWP 저장 고정을 시도합니다. 저장한 뒤 [저장 파일 형식 확인]으로 결과를 꼭 확인하세요."
                : "검증된 한글에서만 HWP 저장 고정을 적용합니다.");
        }

        private async Task Start()
        {
            if (_plan is not LaunchPlan selected) return;
            await RunOperation(async () =>
            {
                SetStatus("한글을 시작하는 중입니다.");
                // 창을 열어 둔 사이 다른 런처에서 경로나 모드를 바꿨을 수 있다.
                bool expectedMode = _useHook;
                bool expectedCompatible = _allowCompatible;
                bool wasManual = _isManualPath;
                LaunchPrecheckResult precheck = await HwpInstallations.InspectWithTimeoutAsync(token =>
                    LauncherWindowController.EvaluateLaunchPrecheck(
                        displayedPlan: selected,
                        expectedMode: expectedMode,
                        expectedCompatible: expectedCompatible,
                        wasManual: wasManual,
                        savedMode: SaveHookSettings.ReadHookEnabled(),
                        savedCompatible: SaveHookSettings.ReadCompatibleEnabled(),
                        savedPath: SaveHookSettings.ReadSelectedPathRaw(),
                        sameFile: FileIdentity.SameFile,
                        resolvePath: () => HwpInstallations.FindPreferred(selected.HwpPath, token),
                        createPlan: CreatePlan));
                if (precheck.Outcome == LaunchPrecheckOutcome.PathChanged)
                {
                    ShowPlan(null, manual: false);
                    HwpPath.Text = precheck.ChangedPath ?? "";
                    throw new InvalidOperationException("다른 창에서 사용할 한글 경로가 바뀌었습니다. [새로 고침]을 누른 뒤 다시 시도하세요.");
                }
                if (precheck.Outcome == LaunchPrecheckOutcome.ModeChanged)
                {
                    bool compatibleChanged = RefreshMode();
                    if (compatibleChanged)
                    {
                        LaunchPlan refreshed = await HwpInstallations.InspectWithTimeoutAsync(_ => CreatePlan(selected.HwpPath));
                        ShowPlan(refreshed, _isManualPath);
                    }
                    throw new InvalidOperationException("다른 창에서 HWP 저장 고정 설정이 바뀌었습니다. 스위치 상태를 확인한 뒤 다시 누르세요.");
                }
                LaunchPlan plan = precheck.Plan!;
                if (precheck.Outcome == LaunchPrecheckOutcome.NeedsReview)
                {
                    ShowPlan(plan, wasManual);
                    SetStatus("선택한 한글의 상태가 바뀌어 HWP 저장 고정 적용 여부가 달라졌습니다. 위 안내를 확인한 뒤 다시 누르세요.", StatusKind.Warning);
                    return;
                }

                _logPath = null;
                LogButton.Visibility = Visibility.Collapsed;
                string? log = plan.Hooked ? RejitLog.NewPath() : null;
                Process process = await Task.Run(() => UpdateTransaction.UseRuntimeFiles(AppDomain.CurrentDomain.BaseDirectory,
                    () => SaveHookLauncher.Launch(plan, profilerLog: log)));
                _observation?.Cancel();
                _observation = null;
                ClearProfilingStatus();
                if (log is null)
                {
                    using (process)
                    {
                        bool exited = await Task.Run(() => process.WaitForExit(300));
                        SetStatus(exited
                            ? "시작한 한글이 바로 종료됐습니다. 이미 열린 한글 창이 있으면 그 창을 확인하세요."
                            : "한글을 열었습니다(HWP 저장 고정 없이).", exited ? StatusKind.Warning : StatusKind.Info);
                    }
                    return;
                }

                SetStatus("한글이 시작됐습니다.");
                SetProfilingStatus("HWP 저장 고정 적용을 확인하는 중입니다.");
                var observation = new CancellationTokenSource();
                _observation = observation;
                bool continueObserving = false;
                try
                {
                    RejitStatus status = await RejitLog.WaitAsync(process, log, waitForCompilation: false,
                        timeout: TimeSpan.FromSeconds(6), cancellationToken: observation.Token, targetToken: plan.TargetToken);
                    ShowRejitStatus(status, log);
                    continueObserving = LauncherWindowController.ShouldContinueObserving(status);
                    if (continueObserving) _ = ObserveCompilation(process, log, observation, plan.TargetToken);
                }
                catch (OperationCanceledException) when (observation.IsCancellationRequested) { }
                finally
                {
                    if (!continueObserving) EndObservation(process, observation);
                }
            });
        }

        // 빌드별 승인과 서명된 온라인 검증 목록(캐시)까지 반영한 계획. 더블클릭(TransparentRunner)과 같은 판정이다.
        private LaunchPlan CreatePlan(string path, bool forceNormal = false) =>
            SaveHookLauncher.CreateUserPlan(path, forceRunWithoutHook: forceNormal, allowCompatible: _allowCompatible);

        private async Task ObserveCompilation(Process process, string log, CancellationTokenSource observation, int targetToken)
        {
            try
            {
                RejitStatus status = await RejitLog.WaitAsync(process, log, waitForCompilation: true, timeout: null,
                    cancellationToken: observation.Token, targetToken: targetToken);
                if (_observation == observation && !observation.IsCancellationRequested) ShowRejitStatus(status, log);
                // 적용된 뒤에도 한글이 끝날 때까지 HWPX 전환(한컴 업데이트로 생긴 다른 저장 경로)을 지켜본다.
                if (status == RejitStatus.Applied &&
                    await RejitLog.WaitForConversionAsync(process, log, targetToken, observation.Token) &&
                    _observation == observation && !observation.IsCancellationRequested)
                {
                    // 같은 문구를 두 줄로 반복하지 않게 상태 안내에만 보인다. [실행 로그 열기]는 남긴다.
                    ShowRejitStatus(RejitStatus.ConversionObserved, log);
                    ClearProfilingStatus();
                    SetStatus(LauncherWindowController.ConversionObservedMessage, StatusKind.Error);
                }
            }
            catch (OperationCanceledException) when (observation.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
            {
                if (_observation == observation) SetProfilingStatus($"HWP 저장 고정 상태를 확인하지 못했습니다. {error.Message}", StatusKind.Warning);
            }
            finally { EndObservation(process, observation); }
        }

        private void EndObservation(Process process, CancellationTokenSource observation)
        {
            if (_observation == observation) _observation = null;
            observation.Dispose();
            process.Dispose();
        }

        private void ShowRejitStatus(RejitStatus status, string log)
        {
            _logPath = File.Exists(log) ? log : null;
            LogButton.Visibility = _logPath is null ? Visibility.Collapsed : Visibility.Visible;
            SetProfilingStatus(LauncherWindowController.FormatRejitStatus(status), StatusKinds.For(status));
        }
}
