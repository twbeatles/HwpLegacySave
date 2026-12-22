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
                if (userInitiated) SetStatus("이 빌드에는 업데이트 서명 키가 없어 자동 업데이트를 사용할 수 없습니다.", StatusKind.Warning);
                return;
            }

            // 시작 시 자동 확인은 다른 버튼을 잠그지 않는다(오프라인이면 요청 시한까지 걸릴 수 있다).
            if (_checkingUpdate)
            {
                if (userInitiated) SetStatus("이미 새 버전을 확인하는 중입니다.");
                return;
            }
            int startGeneration = _operationGeneration;
            async Task Check(CancellationToken token)
            {
                _checkingUpdate = true;
                if (userInitiated) SetStatus("새 버전을 확인하는 중입니다.");
                try
                {
                    UpdateManifest? manifest = await Task.Run(() => UpdateInstaller.Check(token));
                    token.ThrowIfCancellationRequested();
                    _pendingUpdate = manifest;
                    UpdateButton.Content = manifest is null ? "업데이트 확인" : $"{FormatVersion(manifest.Version)} 설치";
                    UpdateButton.SetResourceReference(StyleProperty, manifest is null ? "SmallButton" : "SmallPrimaryButton");
                    if (!LauncherWindowController.ShouldApplyBackgroundUpdateStatus(
                            userInitiated, _busy, keepStatus, startGeneration, _operationGeneration))
                    {
                        return; // 진행 중인 작업이나 이후 사용자 작업·직전 결과의 안내 문구를 덮지 않는다.
                    }
                    if (manifest is not null)
                    {
                        SetStatus($"새 버전 {FormatVersion(manifest.Version)}이 있습니다. 아래 [{UpdateButton.Content}]를 눌러 설치하세요.");
                    }
                    else if (userInitiated)
                    {
                        SetStatus("현재 최신 버전입니다.", StatusKind.Success);
                    }
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
                catch (ManifestExpiredException error) when (!userInitiated)
                {
                    // 만료는 설정 문제가 아니라 방치하면 구버전에 머무르므로 한 번만 알린다.
                    if (LauncherWindowController.ShouldApplyBackgroundUpdateStatus(
                            userInitiated: false, _busy, keepStatus, startGeneration, _operationGeneration))
                    {
                        SetStatus($"업데이트 정보를 확인할 수 없습니다. {error.Message}", StatusKind.Warning);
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
                    SetStatus($"업데이트 정보를 확인할 수 없습니다. {error.Message}", StatusKind.Warning);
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
                SetStatus(preflight.Message ?? "자동 업데이트를 진행할 수 없습니다.", StatusKind.Warning);
                if (preflight.OpenReleasesPage) OpenUrl(UpdateInstaller.ReleasesUrl);
                return;
            }

            if (!LauncherDialog.Confirm(this, $"버전 {FormatVersion(manifest.Version)}을 설치할까요?",
                    "새 버전을 내려받아 설치합니다. 설치 중 런처가 닫혔다가 다시 열립니다. 열려 있는 한글은 먼저 저장하고 닫아 주세요.",
                    StatusKind.Info, "설치")) return;

            bool launched = false;
            await RunCancellableOperation(async token =>
            {
                if (SaveHookLauncher.IsHangulRunningInSession())
                {
                    SetStatus("한글이 실행 중입니다. 문서를 저장하고 한글을 닫은 뒤 다시 시도하세요.", StatusKind.Warning);
                    return;
                }
                SetStatus("새 버전을 내려받는 중입니다.");
                string work = await Task.Run(() => UpdateInstaller.Stage(manifest, token));
                token.ThrowIfCancellationRequested();
                using Process helper = UpdateInstaller.LaunchHelper(work, installDir, launcher, relaunch: true);
                launched = true;
            });
            if (launched) Application.Current.Shutdown();
        }

        private void Help_Click(object sender, RoutedEventArgs e) => OpenUrl(UpdateInstaller.HelpUrl);

        private void Report_Click(object sender, RoutedEventArgs e) => OpenUrl(UpdateInstaller.ReportUrl);

        private void OpenUrl(string url)
        {
            try
            {
                using Process? process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                AppendStatus($"페이지를 열지 못했습니다. 브라우저에서 직접 여세요: {url}");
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
                AppendStatus(repairedNotice);
            }

            (_shortcutState, _shortcutIsLegacy) = WindowsIntegration.GetDesktopShortcutStatus(launcherExe);
            _startMenuState = WindowsIntegration.GetStartMenuShortcutStatus(launcherExe);
            _assocState = WindowsIntegration.GetFileAssociationStatus(launcherExe);
            bool optedIn = WindowsIntegration.IsFileAssociationOptedIn();

            ShortcutButton.Content = _shortcutState switch
            {
                IntegrationStatus.Enabled when _shortcutIsLegacy => "이름 바꾸기",
                IntegrationStatus.Enabled => "삭제",
                IntegrationStatus.PointsElsewhere => "다시 만들기",
                _ => "만들기"
            };
            ShortcutStatus.Text = LauncherWindowController.DescribeShortcut(_shortcutState, WindowsIntegration.DefaultShortcutName, _shortcutIsLegacy);

            StartMenuButton.Content = _startMenuState switch
            {
                IntegrationStatus.Enabled => "삭제",
                IntegrationStatus.PointsElsewhere => "다시 만들기",
                _ => "만들기"
            };
            StartMenuStatus.Text = LauncherWindowController.DescribeStartMenuShortcut(_startMenuState);
            StartMenuStatus.SetResourceReference(TextBlock.ForegroundProperty,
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
            AssocStatus.SetResourceReference(TextBlock.ForegroundProperty,
                LauncherWindowController.AssociationNeedsAttention(_assocState) ? "Warn" : "Muted");
            ShortcutStatus.SetResourceReference(TextBlock.ForegroundProperty,
                _shortcutState == IntegrationStatus.PointsElsewhere ? "Warn" : "Muted");
        }

        private bool ConfirmTemporaryLaunch(string launcherExe)
        {
            if (!WindowsIntegration.IsTemporaryInstallPath(launcherExe)) return true;
            return LauncherDialog.Confirm(this, "임시 폴더에서 실행 중입니다", LauncherWindowController.TemporaryLaunchWarning,
                StatusKind.Warning, "그래도 계속", cancelIsDefault: true);
        }

        private void Shortcut_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _operationGeneration++;
            bool remove = _shortcutState == IntegrationStatus.Enabled && !_shortcutIsLegacy;
            string launcherExe = WindowsIntegration.GetCurrentLauncherExecutablePath();

            try
            {
                if (!remove && !ConfirmTemporaryLaunch(launcherExe)) return;

                if (remove)
                {
                    WindowsIntegration.RemoveOwnedShortcut(WindowsIntegration.GetDesktopShortcutPath(),
                        WindowsIntegration.GetLegacyDesktopShortcutPath(), launcherExe);
                    SetStatus("바탕화면 아이콘을 삭제했습니다.", StatusKind.Success);
                }
                else
                {
                    WindowsIntegration.CreateDesktopShortcut(launcherExe, _plan?.HwpPath);
                    SetStatus($"바탕화면에 '{Path.GetFileNameWithoutExtension(WindowsIntegration.DefaultShortcutName)}' 아이콘을 만들었습니다. " +
                        (_useHook ? "누르면 HWP 저장 고정이 적용된 한글이 열립니다." : "지금은 HWP 저장 고정이 꺼져 있어 기본 동작대로 열립니다."), StatusKind.Success);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or System.Runtime.InteropServices.COMException)
            {
                SetStatus($"바탕화면 아이콘을 처리하지 못했습니다. {error.Message}", StatusKind.Error);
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
                    WindowsIntegration.RemoveOwnedShortcut(
                        shortcutPath, WindowsIntegration.GetLegacyStartMenuShortcutPath(), launcherExe);
                    SetStatus("시작 메뉴 항목을 삭제했습니다.", StatusKind.Success);
                }
                else
                {
                    if (!ConfirmTemporaryLaunch(launcherExe)) return;
                    WindowsIntegration.CreateStartMenuShortcut(launcherExe, _plan?.HwpPath);
                    SetStatus("시작 메뉴에 '한글 (HWP 저장)'을 만들었습니다. Windows 검색에서 찾아 열 수 있고, 우클릭으로 작업 표시줄에 고정할 수 있습니다.", StatusKind.Success);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or System.Runtime.InteropServices.COMException)
            {
                SetStatus($"시작 메뉴 항목을 처리하지 못했습니다. {error.Message}", StatusKind.Error);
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
                SetStatus("한글 문서 더블클릭 연동을 바꾸는 중입니다.");
                try
                {
                    await Task.Run(() =>
                    {
                        if (enable) WindowsIntegration.EnableFileAssociation(launcherExe);
                        else WindowsIntegration.DisableFileAssociation();
                    });
                    SetStatus(enable
                        ? (_useHook
                            ? "이제 탐색기에서 한글 문서를 더블클릭해도 HWP 저장 고정이 적용됩니다."
                            : "더블클릭 연동을 켰습니다. 'HWP 저장 고정'이 꺼져 있어 지금은 기본 동작대로 열립니다.")
                        : "더블클릭 연동을 껐습니다. 한글 문서는 원래 한글 설정대로 열립니다.", StatusKind.Success);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                              or SecurityException or InvalidOperationException or ArgumentException)
                {
                    SetStatus($"더블클릭 연동을 바꾸지 못했습니다. {error.Message}", StatusKind.Error);
                }
                RefreshIntegrationStatus();
            });
        }
}
