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

/// <summary>MainWindow 분할: 업데이트·연동 상태.</summary>
public partial class MainWindow
{
        private async void Update_Click(object sender, RoutedEventArgs e)
        {
            if (_pendingUpdate is null)
            {
                await CheckForUpdate(userInitiated: true);
                return;
            }
            await InstallUpdate(_pendingUpdate);
        }

        private async Task CheckForUpdate(bool userInitiated, bool keepStatus = false)
        {
            if (!UpdateInstaller.IsConfigured)
            {
                if (userInitiated) ActivityStatus.Text = "이 빌드에는 업데이트 서명 키가 없어 자동 업데이트를 사용할 수 없습니다.";
                return;
            }

            // 시작 시 자동 확인은 다른 버튼을 잠그지 않는다(오프라인이면 요청 시한까지 걸릴 수 있다).
            if (_checkingUpdate)
            {
                if (userInitiated) ActivityStatus.Text = "이미 새 버전을 확인하는 중입니다.";
                return;
            }
            int startGeneration = _operationGeneration;
            async Task Check(CancellationToken token)
            {
                _checkingUpdate = true;
                if (userInitiated) ActivityStatus.Text = "새 버전을 확인하는 중입니다.";
                try
                {
                    UpdateManifest? manifest = await Task.Run(() => UpdateInstaller.Check(token));
                    token.ThrowIfCancellationRequested();
                    _pendingUpdate = manifest;
                    UpdateButton.Content = manifest is null ? "업데이트 확인" : $"{FormatVersion(manifest.Version)} 설치";
                    if (!LauncherWindowController.ShouldApplyBackgroundUpdateStatus(
                            userInitiated, _busy, keepStatus, startGeneration, _operationGeneration))
                    {
                        return; // 진행 중인 작업이나 이후 사용자 작업·직전 결과의 안내 문구를 덮지 않는다.
                    }
                    if (manifest is not null)
                    {
                        ActivityStatus.Text = $"새 버전 {FormatVersion(manifest.Version)}이 있습니다. '{UpdateButton.Content}'를 눌러 설치하세요.";
                    }
                    else if (userInitiated)
                    {
                        ActivityStatus.Text = "현재 최신 버전입니다.";
                    }
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
                catch (ManifestExpiredException error) when (!userInitiated)
                {
                    // 만료는 설정 문제가 아니라 방치하면 구버전에 머무르므로 한 번만 알린다.
                    if (LauncherWindowController.ShouldApplyBackgroundUpdateStatus(
                            userInitiated: false, _busy, keepStatus, startGeneration, _operationGeneration))
                    {
                        ActivityStatus.Text = $"업데이트 정보를 확인할 수 없습니다. {error.Message}";
                    }
                }
                catch (Exception error) when (!userInitiated && error is IOException or InvalidDataException or FormatException
                                              or System.Security.Cryptography.CryptographicException or InvalidOperationException
                                              or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // 시작 시 자동 확인 실패는 조용히 넘긴다(오프라인 등).
                }
                catch (Exception error) when (error is InvalidDataException or FormatException
                                              or System.Security.Cryptography.CryptographicException)
                {
                    ActivityStatus.Text = $"업데이트 정보를 확인할 수 없습니다. {error.Message}";
                }
                finally { _checkingUpdate = false; }
            }

            if (userInitiated) await RunCancellableOperation(Check);
            else await Check(_shutdown.Token);
        }

        private async Task InstallUpdate(UpdateManifest manifest)
        {
            string launcher = WindowsIntegration.GetCurrentLauncherExecutablePath();
            string installDir = Path.GetDirectoryName(launcher)!;
            UpdatePreflightResult preflight = LauncherWindowController.ValidateUpdatePreflight(
                launcher, UpdateInstaller.CanWrite, UpdateInstaller.CountOtherLauncherProcesses);
            if (preflight.Outcome != UpdatePreflightOutcome.Ready)
            {
                ActivityStatus.Text = preflight.Message ?? "자동 업데이트를 진행할 수 없습니다.";
                if (preflight.OpenReleasesPage) OpenUrl(UpdateInstaller.ReleasesUrl);
                return;
            }

            var answer = MessageBox.Show(this,
                $"버전 {FormatVersion(manifest.Version)}을 내려받아 설치합니다.\n설치 중 런처가 닫혔다가 다시 열립니다. 열려 있는 한글은 먼저 저장하고 닫아 주세요.",
                "한글 HWP 저장 런처 업데이트", MessageBoxButton.OKCancel, MessageBoxImage.Information);
            if (answer != MessageBoxResult.OK) return;

            bool launched = false;
            await RunCancellableOperation(async token =>
            {
                if (SaveHookLauncher.IsHangulRunningInSession())
                {
                    ActivityStatus.Text = "한글이 실행 중입니다. 문서를 저장하고 한글을 닫은 뒤 다시 시도하세요.";
                    return;
                }
                ActivityStatus.Text = "새 버전을 내려받는 중입니다.";
                string work = await Task.Run(() => UpdateInstaller.Stage(manifest, token));
                token.ThrowIfCancellationRequested();
                using Process helper = UpdateInstaller.LaunchHelper(work, installDir, launcher, relaunch: true);
                launched = true;
            });
            if (launched) Application.Current.Shutdown();
        }

        private void OpenUrl(string url)
        {
            try
            {
                using Process? process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                ActivityStatus.Text += $" ({url})";
            }
        }

        private void RefreshIntegrationStatus()
        {
            // 파일 연결 복구는 전역 뮤텍스를 잡을 수 있어 UI 스레드에서 최대 5초 멈출 수 있다.
            // 복구는 백그라운드에서 직렬 병합(coalescing)하고 컨트롤 갱신만 UI 스레드에서 한다.
            if (_integrationRefreshInFlight)
            {
                _integrationRefreshQueued = true;
                return;
            }
            _integrationRefreshInFlight = true;
            string launcherExe = WindowsIntegration.GetCurrentLauncherExecutablePath();
            _ = Task.Run(() =>
            {
                bool repaired = false;
                try
                {
                    // 연동을 켜 둔 사용자에게서 한컴 업데이트·기본 앱 변경으로 풀린 한글 문서 연결을 다시 감싼다.
                    repaired = WindowsIntegration.RepairFileAssociation(launcherExe);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                              or SecurityException or InvalidOperationException or ArgumentException) { }
                if (_shutdown.IsCancellationRequested) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!_shutdown.IsCancellationRequested) RefreshIntegrationControls(launcherExe, repaired);
                    }
                    finally
                    {
                        _integrationRefreshInFlight = false;
                        if (_integrationRefreshQueued && !_shutdown.IsCancellationRequested)
                        {
                            _integrationRefreshQueued = false;
                            RefreshIntegrationStatus();
                        }
                    }
                }));
            });
        }

        private void RefreshIntegrationControls(string launcherExe, bool repaired)
        {
            const string repairedNotice = "한컴 업데이트 등으로 풀려 있던 문서 더블클릭 연동을 다시 연결했습니다.";
            if (repaired && !_busy && !ActivityStatus.Text.Contains(repairedNotice))
            {
                ActivityStatus.Text = LauncherWindowController.JoinStatus(ActivityStatus.Text, repairedNotice);
            }

            _shortcutState = WindowsIntegration.GetShortcutStatus(WindowsIntegration.GetDesktopShortcutPath(), launcherExe);
            _startMenuState = WindowsIntegration.GetStartMenuShortcutStatus(launcherExe);
            _assocState = WindowsIntegration.GetFileAssociationStatus(launcherExe);
            bool optedIn = WindowsIntegration.IsFileAssociationOptedIn();

            ShortcutButton.Content = _shortcutState switch
            {
                IntegrationStatus.Enabled => "삭제",
                IntegrationStatus.PointsElsewhere => "다시 만들기",
                _ => "만들기"
            };
            ShortcutStatus.Text = LauncherWindowController.DescribeShortcut(_shortcutState, WindowsIntegration.DefaultShortcutName);

            StartMenuButton.Content = _startMenuState switch
            {
                IntegrationStatus.Enabled => "삭제",
                IntegrationStatus.PointsElsewhere => "다시 만들기",
                _ => "만들기"
            };
            StartMenuStatus.Text = LauncherWindowController.DescribeStartMenuShortcut(_startMenuState);
            StartMenuStatus.Foreground = (System.Windows.Media.Brush)FindResource(
                _startMenuState == IntegrationStatus.PointsElsewhere ? "Warn" : "Muted");

            _isUpdatingUi = true;
            try
            {
                AssocSwitch.IsChecked = _assocState == IntegrationStatus.Enabled ||
                                        (_assocState == IntegrationStatus.OtherDefaultApp && optedIn);
            }
            finally
            {
                _isUpdatingUi = false;
            }

            AssocStatus.Text = LauncherWindowController.DescribeAssociation(_assocState, optedIn, _useHook,
                _assocState == IntegrationStatus.OtherDefaultApp ? WindowsIntegration.DescribeDefaultHwpApp() : null);
            // 스위치가 ON이어도 실제로 동작하지 않는 상태는 경고색으로 구분한다.
            AssocStatus.Foreground = (System.Windows.Media.Brush)FindResource(
                LauncherWindowController.AssociationNeedsAttention(_assocState) ? "Warn" : "Muted");
            ShortcutStatus.Foreground = (System.Windows.Media.Brush)FindResource(
                _shortcutState == IntegrationStatus.PointsElsewhere ? "Warn" : "Muted");
        }

        private bool ConfirmTemporaryLaunch(string launcherExe)
        {
            if (!WindowsIntegration.IsTemporaryInstallPath(launcherExe)) return true;
            return MessageBox.Show(this,
                    LauncherWindowController.TemporaryLaunchWarning + "\n\n그래도 계속할까요?",
                    Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
        }

        private void Shortcut_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _operationGeneration++;
            string shortcutPath = WindowsIntegration.GetDesktopShortcutPath();
            string launcherExe = WindowsIntegration.GetCurrentLauncherExecutablePath();

            try
            {
                if (_shortcutState != IntegrationStatus.Enabled && !ConfirmTemporaryLaunch(launcherExe)) return;

                if (_shortcutState == IntegrationStatus.Enabled)
                {
                    WindowsIntegration.RemoveShortcut(shortcutPath);
                    ActivityStatus.Text = "바탕화면 아이콘을 삭제했습니다.";
                }
                else
                {
                    WindowsIntegration.CreateShortcut(shortcutPath, launcherExe, _plan?.HwpPath);
                    ActivityStatus.Text = $"바탕화면에 '{Path.GetFileNameWithoutExtension(WindowsIntegration.DefaultShortcutName)}' 아이콘을 만들었습니다. " +
                        (_useHook ? "누르면 HWP 저장 고정이 적용된 한글이 열립니다." : "지금은 HWP 저장 고정이 꺼져 있어 기본 동작대로 열립니다.");
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or System.Runtime.InteropServices.COMException)
            {
                ActivityStatus.Text = $"바탕화면 아이콘을 처리하지 못했습니다. {error.Message}";
            }

            RefreshIntegrationStatus();
        }

        private void StartMenu_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _operationGeneration++;
            string shortcutPath = WindowsIntegration.GetStartMenuShortcutPath();
            string launcherExe = WindowsIntegration.GetCurrentLauncherExecutablePath();

            try
            {
                if (_startMenuState == IntegrationStatus.Enabled)
                {
                    WindowsIntegration.RemoveOwnedStartMenuShortcut(
                        shortcutPath, WindowsIntegration.GetLegacyStartMenuShortcutPath(), launcherExe);
                    ActivityStatus.Text = "시작 메뉴 항목을 삭제했습니다.";
                }
                else
                {
                    if (!ConfirmTemporaryLaunch(launcherExe)) return;
                    WindowsIntegration.CreateStartMenuShortcut(launcherExe, _plan?.HwpPath);
                    ActivityStatus.Text = "시작 메뉴에 '한글 (HWP 저장)'을 만들었습니다. Windows 검색에서 찾아 열 수 있고, 우클릭으로 작업 표시줄에 고정할 수 있습니다.";
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or System.Runtime.InteropServices.COMException)
            {
                ActivityStatus.Text = $"시작 메뉴 항목을 처리하지 못했습니다. {error.Message}";
            }

            RefreshIntegrationStatus();
        }

        private async void AssocChanged(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi || _busy) return;
            bool enable = AssocSwitch.IsChecked == true;
            string launcherExe = WindowsIntegration.GetCurrentLauncherExecutablePath();
            if (enable && !ConfirmTemporaryLaunch(launcherExe))
            {
                RefreshIntegrationStatus();
                return;
            }

            await RunOperation(async () =>
            {
                ActivityStatus.Text = "한글 문서 더블클릭 연동을 바꾸는 중입니다.";
                try
                {
                    await Task.Run(() =>
                    {
                        if (enable) WindowsIntegration.EnableFileAssociation(launcherExe);
                        else WindowsIntegration.DisableFileAssociation();
                    });
                    ActivityStatus.Text = enable
                        ? (_useHook
                            ? "이제 탐색기에서 한글 문서를 더블클릭해도 HWP 저장 고정이 적용됩니다."
                            : "더블클릭 연동을 켰습니다. 'HWP 저장 고정'이 꺼져 있어 지금은 기본 동작대로 열립니다.")
                        : "더블클릭 연동을 껐습니다. 한글 문서는 원래 한글 설정대로 열립니다.";
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                              or SecurityException or InvalidOperationException or ArgumentException)
                {
                    ActivityStatus.Text = $"더블클릭 연동을 바꾸지 못했습니다. {error.Message}";
                }
                RefreshIntegrationStatus();
            });
        }
}
