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

/// <summary>MainWindow 분할: 셸(필드·생성·공통 표시·수명주기·작업 실행 기반).</summary>
public partial class MainWindow
{
        private LaunchPlan? _plan;
        private bool _isManualPath;
        private string? _logPath;
        private bool _useHook;
        private bool _allowCompatible;
        private string _planInputFingerprint = "";
        private UpdateManifest? _pendingUpdate;
        private bool _busy;
        private bool _isUpdatingUi;
        private IntegrationStatus _shortcutState;
        /// <summary>바탕화면 아이콘이 v1.7.8까지 쓰던 이름인지. 쓸 수는 있으며 사용자가 누를 때만 새 이름으로 바꾼다.</summary>
        private bool _shortcutIsLegacy;
        private IntegrationStatus _assocState;
        private IntegrationStatus _startMenuState;
        private CancellationTokenSource? _observation;

        private readonly CancellationTokenSource _shutdown = new();
        private bool _checkingUpdate;
        private bool _modeAvailable;
        private CancellationTokenSource? _cancellableOperation;
        private bool _closeAfterOperation;
        private bool _advancedShown;
        /// <summary>사용자가 [바꾸기]로 경로 편집을 펼쳤는지. 한글을 못 찾았을 때는 이 값과 관계없이 펼친다.</summary>
        private bool _pathEditorOpen;
        /// <summary>첫 탐색이 끝났는지. 탐색 중(_plan 없음)에 경로 편집이 잠깐 펼쳐졌다 접히는 깜빡임을 막는다.</summary>
        private bool _scanned;
        private bool _activatedRefreshInFlight;
        private bool _integrationRefreshInFlight;
        private bool _integrationRefreshQueued;
        private bool _pendingCatalogReplan;
        private int _operationGeneration;

        public MainWindow() : this(smoke: false) { }

        internal MainWindow(bool smoke)
        {
            InitializeComponent();
            Theme.Apply(this);
            Theme.KeepInWorkArea(this);
            if (smoke) return;
            HwpPath.TextChanged += (_, _) => UpdateButtons();
            RefreshMode();
            RefreshIntegrationStatus();
            ModeSwitch.Checked += ModeChanged;
            ModeSwitch.Unchecked += ModeChanged;
            AssocSwitch.Checked += AssocChanged;
            AssocSwitch.Unchecked += AssocChanged;
            CompatSwitch.Checked += CompatChanged;
            CompatSwitch.Unchecked += CompatChanged;
            VersionText.Text = $"버전 {FormatVersion(UpdateInstaller.CurrentVersion)}";
            Activated += async (_, _) =>
            {
                if (_busy || _activatedRefreshInFlight) return;
                _activatedRefreshInFlight = true;
                try
                {
                    bool planInputChanged = await RefreshModeAsync();
                    if (_shutdown.IsCancellationRequested || _busy) return;
                    RefreshIntegrationStatus();
                    if (planInputChanged && _plan is LaunchPlan current)
                    {
                        await RefreshPlanAsync(current.HwpPath);
                    }
                }
                finally
                {
                    _activatedRefreshInFlight = false;
                }
            };
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            string installDirectory = AppDomain.CurrentDomain.BaseDirectory;
            _ = Task.Run(() => UpdateInstaller.CleanupAfterStart(installDirectory));
            _ = Task.Run(HwpxExport.CleanupAbandonedExports);
            _ = Task.Run(() => SaveHookSettings.PruneTempFiles());
            await Scan();
            // 한컴 업데이트로 한글 빌드가 바뀐 안내는 뒤이은 문구에 덮이지 않게 함께 보여 준다.
            string? buildNotice = _scanBuildNotice;
            UpdateResult? previous = UpdateInstaller.ConsumeResult(installDirectory);
            string? updateNotice = previous is null ? null : LauncherWindowController.FormatUpdateOutcome(previous);
            if (updateNotice is not null)
            {
                SetStatus(LauncherWindowController.JoinStatus(updateNotice, buildNotice), StatusKinds.For(previous!));
            }
            // 후킹한 한글이 HWPX로 바꿔 저장한 기록이 있으면 업데이트 결과·빌드 변경 안내와 함께 알린다.
            string startupCarry = LauncherWindowController.JoinStatus(updateNotice, buildNotice);
            bool alerted = await ShowConversionAlertsAsync(string.IsNullOrEmpty(startupCarry) ? null : startupCarry);
            // 직전 업데이트 결과를 보여 준 경우에도 새 버전 확인은 한다. 버튼만 바꾸고 결과 문구는 덮지 않는다.
            await CheckForUpdate(userInitiated: false, keepStatus: previous is not null || alerted || buildNotice is not null);
            await RefreshBuildCatalogAsync(_shutdown.Token);
        }

        private static string DescribeBuild(LaunchPlan? plan) => SaveHookLauncher.DescribePlan(plan);

        /// <summary>실행 중인 한글의 HWP 저장 모드 적용 여부 안내. 실행 중인 한글이 없으면 null.</summary>
        private static string? DescribeRunningHangul(RunningHangulState state) =>
            LauncherWindowController.DescribeRunningHangul(state);

        private static string FormatVersion(Version version) =>
            version.Build > 0 || version.Revision <= 0 ? version.ToString(3) : version.ToString();

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_cancellableOperation is null) return;
            e.Cancel = true;
            _closeAfterOperation = true;
            _cancellableOperation.Cancel();
        }

        protected override void OnClosed(EventArgs e)
        {
            _observation?.Cancel();
            _shutdown.Cancel();
            base.OnClosed(e);
        }

        private StatusKind _activityKind;
        private StatusKind? _profilingKind;
        private Action? _statusAction;

        /// <summary>
        /// 상태 상자의 안내를 바꾼다. 앞 안내에 딸린 후속 버튼은 새 안내와 맞지 않으므로 함께 바꾼다.
        /// </summary>
        private void SetStatus(string text, StatusKind kind = StatusKind.Info, string? actionLabel = null, Action? action = null)
        {
            ActivityStatus.Text = text;
            _activityKind = kind;
            _statusAction = action;
            StatusActionButton.Content = actionLabel;
            StatusActionButton.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
            RefreshStatusKind();
            Theme.Announce(ActivityStatus);
        }

        /// <summary>지금 안내의 중요도와 후속 버튼을 유지한 채 한 줄을 덧붙인다.</summary>
        private void AppendStatus(string text)
        {
            ActivityStatus.Text = LauncherWindowController.JoinStatus(ActivityStatus.Text, text);
            Theme.Announce(ActivityStatus);
        }

        private void SetProfilingStatus(string text, StatusKind kind = StatusKind.Info)
        {
            ProfilingStatus.Text = text;
            ProfilingStatus.Visibility = Visibility.Visible;
            _profilingKind = kind;
            RefreshStatusKind();
            Theme.Announce(ProfilingStatus);
        }

        private void ClearProfilingStatus()
        {
            ProfilingStatus.Visibility = Visibility.Collapsed;
            _profilingKind = null;
            RefreshStatusKind();
        }

        private void RefreshStatusKind()
        {
            StatusKind kind = StatusKinds.Combine(_activityKind, _profilingKind);
            StatusIcon.Kind = kind;
            StatusBox.SetResourceReference(Border.BackgroundProperty, $"Status{kind}Fill");
            StatusBox.SetResourceReference(Border.BorderBrushProperty, $"Status{kind}Line");
        }

        private void StatusAction_Click(object sender, RoutedEventArgs e)
        {
            if (!_busy) _statusAction?.Invoke();
        }

        private async void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.F1 or Key.F5)) return;
            e.Handled = true;
            if (e.Key == Key.F1) OpenUrl(UpdateInstaller.HelpUrl);
            else if (!_busy) await Scan();
        }

        private void CancelOperation_Click(object sender, RoutedEventArgs e) => _cancellableOperation?.Cancel();

        private async Task RunCancellableOperation(Func<CancellationToken, Task> action)
        {
            await RunOperation(async () =>
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                _cancellableOperation = cancellation;
                CancelOperationButton.Visibility = Visibility.Visible;
                try { await action(cancellation.Token); }
                catch (OperationCanceledException error) when (cancellation.IsCancellationRequested)
                {
                    if (!_shutdown.IsCancellationRequested)
                        SetStatus(error is HwpxExportCanceledException ? error.Message : "작업을 취소했습니다.");
                }
                finally
                {
                    _cancellableOperation = null;
                    CancelOperationButton.Visibility = Visibility.Collapsed;
                    if (_closeAfterOperation) _ = Dispatcher.BeginInvoke(new Action(Close));
                }
            });
        }

        private async Task RunOperation(Func<Task> action)
        {
            if (_busy) return;
            _busy = true;
            _operationGeneration++;
            UpdateButtons();
            try { await action(); }
            catch (HangulAlreadyRunningException error)
            {
                SetStatus(LauncherWindowController.FormatBusyLaunchMessage(
                    await Task.Run(HangulProcesses.GetState), error.Message), StatusKind.Warning);
            }
            catch (TimeoutException)
            {
                SetStatus("한글 설치 경로 확인이 지연됐습니다. [바꾸기]에서 Hwp.exe를 직접 지정하거나 [새로 고침]을 누르세요.", StatusKind.Error);
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException
                                          or Win32Exception or InvalidOperationException or InvalidDataException or NotSupportedException or SecurityException)
            {
                SetStatus(error.Message, StatusKind.Error);
            }
            finally
            {
                _busy = false;
                UpdateButtons();
                if (_pendingCatalogReplan && !_shutdown.IsCancellationRequested && _plan is LaunchPlan pendingPlan && !pendingPlan.Hooked)
                {
                    _pendingCatalogReplan = false;
                    string pendingPath = pendingPlan.HwpPath;
                    _ = Dispatcher.BeginInvoke(new Action(async () =>
                    {
                        try { await ReplanFromUpdatedCatalogAsync(pendingPath); }
                        catch { /* 백그라운드 카탈로그 재평가 실패는 현재 화면 상태를 유지한다. */ }
                    }));
                }
            }
        }

        private void UpdateButtons()
        {
            VerifyButton.IsEnabled = !_busy;
            StatusActionButton.IsEnabled = !_busy;
            LaunchButton.IsEnabled = LauncherWindowController.ShouldEnableLaunch(_busy, _modeAvailable, _plan, HwpPath.Text);
            LaunchButton.Content = LauncherWindowController.GetLaunchButtonLabel(_useHook, _plan);
            BusyBar.Visibility = _busy ? Visibility.Visible : Visibility.Hidden;
            ModeSwitch.IsEnabled = !_busy;
            ScanButton.IsEnabled = !_busy;
            BrowseButton.IsEnabled = !_busy;
            FolderButton.IsEnabled = !_busy;
            AutoPathButton.IsEnabled = !_busy;
            ApplyPathButton.IsEnabled = !_busy;
            HwpPath.IsEnabled = !_busy;
            InstallationChoices.IsEnabled = !_busy;
            ShortcutButton.IsEnabled = !_busy;
            AssocSwitch.IsEnabled = !_busy;
            CompatSwitch.IsEnabled = !_busy;
            UpdateButton.IsEnabled = !_busy;
            ExportButton.IsEnabled = !_busy;
            SelfTestButton.IsEnabled = !_busy && _plan is not null;
            StartMenuButton.IsEnabled = !_busy;
            CopyBuildInfoButton.IsEnabled = !_busy;
            ApproveBuildButton.IsEnabled = !_busy;
            ChangePathButton.IsEnabled = !_busy;
            RefreshPathEditor();
            RefreshModeDescription();
        }

        /// <summary>
        /// 경로 편집 영역은 평소 접어 두고, [바꾸기]를 눌렀거나 사용할 한글이 없을 때만 펼친다.
        /// 입력만 바꾸고 반영하지 않아 [한글 열기]가 잠긴 경우 그 이유를 바로 아래에 보여 준다.
        /// </summary>
        private void RefreshPathEditor()
        {
            bool mustShow = _scanned && _plan is null;
            PathEditor.Visibility = _pathEditorOpen || mustShow ? Visibility.Visible : Visibility.Collapsed;
            ChangePathButton.Content = _pathEditorOpen ? "접기" : "바꾸기";
            System.Windows.Automation.AutomationProperties.SetName(ChangePathButton,
                _pathEditorOpen ? "경로 편집 접기" : "사용할 한글 바꾸기");
            ChangePathButton.Visibility = mustShow ? Visibility.Collapsed : Visibility.Visible;
            PathHint.Visibility = !_busy && _plan is not null &&
                                  LauncherWindowController.NeedsPathConfirmation(_plan, HwpPath.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            BuildStatus.ToolTip = _plan?.HwpPath;
        }

        /// <summary>스위치 아래 문구를 스위치 상태가 아니라 선택한 한글에서의 실제 효과로 맞춘다.</summary>
        private void RefreshModeDescription()
        {
            if (_modeAvailable)
            {
                ModeSettingStatus.Text = LauncherWindowController.DescribeSaveMode(_useHook, _plan);
                ModeSettingStatus.SetResourceReference(TextBlock.ForegroundProperty,
                    LauncherWindowController.SaveModeNeedsAttention(_useHook, _plan) ? "Warn" : "Muted");
            }
            else
            {
                ModeSettingStatus.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
            }
            // 실험 옵션이 켜져 있거나 켜야 적용할 수 있는 한글이면 고급 설정을 펼쳐 둔다(사용자가 접는 것은 막지 않는다).
            bool needsAdvanced = _allowCompatible || _plan?.Reason is "compatible-needs-opt-in" or "compatible-signature";
            if (needsAdvanced && !_advancedShown)
            {
                AdvancedExpander.IsExpanded = true;
                _advancedShown = true;
            }
        }
}
