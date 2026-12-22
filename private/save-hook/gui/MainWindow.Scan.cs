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

/// <summary>MainWindow 분할: 설치 탐색·경로 지정.</summary>
public partial class MainWindow
{
        private async void Scan_Click(object sender, RoutedEventArgs e) => await Scan();

        private async void AutoPath_Click(object sender, RoutedEventArgs e) => await Scan(useAutomatic: true);

        private async void ApplyPath_Click(object sender, RoutedEventArgs e) => await SelectPath(HwpPath.Text);

        private async void HwpPath_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || _busy) return;
            e.Handled = true;
            await SelectPath(HwpPath.Text);
        }

        private void ChangePath_Click(object sender, RoutedEventArgs e)
        {
            _pathEditorOpen = !_pathEditorOpen;
            // 접을 때 반영하지 않은 입력은 버리고 지금 쓰는 경로로 되돌린다([한글 열기]가 이유 없이 잠기지 않게).
            if (!_pathEditorOpen && _plan is not null) HwpPath.Text = _plan.HwpPath;
            UpdateButtons();
            if (_pathEditorOpen) HwpPath.Focus();
        }

        /// <summary>
        /// 목록에서 고른 한글은 [사용]을 다시 누르지 않아도 바로 쓴다. 키보드로 닫힌 목록을 넘길 때마다
        /// 탐색이 돌지 않도록, 펼친 목록에서 고른 경우는 닫힐 때(<see cref="InstallationChoices_DropDownClosed"/>) 반영한다.
        /// </summary>
        private async void InstallationChoices_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUi || _busy || InstallationChoices.SelectedItem is not string path) return;
            if (_pathEditorOpen) HwpPath.Text = path;
            if (InstallationChoices.IsDropDownOpen) return;
            await SelectPath(path);
        }

        private async void InstallationChoices_DropDownClosed(object sender, EventArgs e)
        {
            if (_isUpdatingUi || _busy || InstallationChoices.SelectedItem is not string path) return;
            if (string.Equals(path, _plan?.HwpPath, StringComparison.OrdinalIgnoreCase)) return;
            await SelectPath(path);
        }

        private async void Browse_Click(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog
            {
                Title = "한글 실행 파일 또는 바로가기 선택",
                Filter = "한글 실행 파일|Hwp.exe|바로가기|*.lnk",
                DereferenceLinks = false,
                CheckFileExists = true,
                InitialDirectory = Path.GetDirectoryName(_plan?.HwpPath),
            };
            if (picker.ShowDialog(this) == true)
                await SelectPath(picker.FileName);
        }

        private async void Folder_Click(object sender, RoutedEventArgs e)
        {
            using var picker = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "한글 설치 폴더를 선택하세요.",
                SelectedPath = Path.GetDirectoryName(_plan?.HwpPath) ?? "",
                ShowNewFolderButton = false,
            };
            if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                await SelectPath(picker.SelectedPath);
        }

        private async Task SelectPath(string input)
        {
            await RunOperation(async () =>
            {
                bool planCommitted = false;
                bool preserveMultipleChoices = false;
                try
                {
                    SetStatus("지정한 경로를 확인하는 중입니다.");
                    var (matches, plan) = await HwpInstallations.InspectWithTimeoutAsync(token =>
                    {
                        var paths = HwpInstallations.ResolveInput(input, token);
                        InstallationNames.Load(paths);
                        return (paths, paths.Count == 1 ? CreatePlan(paths[0]) : null);
                    });
                    if (plan is null)
                    {
                        if (matches.Count > 1)
                        {
                            preserveMultipleChoices = true;
                            ShowPaths(matches, selectedPath: null);
                            HwpPath.Text = input;
                        }
                        else if (_plan is null)
                        {
                            HwpPath.Text = input;
                        }
                        SetStatus(matches.Count == 0
                            ? LauncherWindowController.FormatPathNotFound(input, _plan)
                            : "이 위치에 한글이 여러 개 있습니다. 위 목록에서 사용할 한글을 고르세요.", StatusKind.Warning);
                        return;
                    }

                    SaveHookSettings.WriteSelectedPath(plan.HwpPath);
                    var previous = InstallationChoices.ItemsSource as string[] ?? [];
                    ShowPaths(previous, plan.HwpPath);
                    _pathEditorOpen = false;
                    ShowPlan(plan, manual: true);
                    planCommitted = true;
                    ShowStatusWithBuildNotice("이 한글을 사용합니다. 바탕화면 아이콘과 문서 더블클릭에도 적용됩니다.", StatusKind.Success);
                }
                finally
                {
                    if (!planCommitted && !preserveMultipleChoices && _plan is LaunchPlan existing)
                    {
                        SyncSelectionToPlan(existing);
                    }
                }
            });
        }

        private void SyncSelectionToPlan(LaunchPlan existing)
        {
            _isUpdatingUi = true;
            try
            {
                HwpPath.Text = existing.HwpPath;
                if (InstallationChoices.ItemsSource is IEnumerable<string> items)
                {
                    InstallationChoices.SelectedItem = items.FirstOrDefault(path =>
                        string.Equals(path, existing.HwpPath, StringComparison.OrdinalIgnoreCase));
                }
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        private async Task Scan(bool useAutomatic = false)
        {
            _scanBuildNotice = null;
            try { await ScanCore(useAutomatic); }
            finally
            {
                _scanned = true;
                UpdateButtons();
            }
        }

        private async Task ScanCore(bool useAutomatic)
        {
            await RunOperation(async () =>
            {
                SetStatus("설치된 한글을 찾는 중입니다.");
                string? stored;
                bool automatic;
                try
                {
                    (stored, automatic) = useAutomatic ? (null, true) : SaveHookSettings.ReadPathPreference();
                }
                catch (Exception error) when (error is IOException or InvalidDataException)
                {
                    ShowPlan(null, manual: false);
                    BuildStatus.Text = error.Message;
                    throw;
                }
                LaunchPlan? manual = null;
                try
                {
                    if (stored is not null)
                        manual = await HwpInstallations.InspectWithTimeoutAsync(token =>
                        {
                            string? path = HwpInstallations.TryValidateSavedPath(stored, token);
                            return path is null ? null : CreatePlan(path);
                        });
                }
                finally
                {
                    if (stored is not null && manual is null)
                    {
                        ShowPlan(null, manual: false);
                        HwpPath.Text = stored;
                    }
                }
                if (manual is not null) ShowPlan(manual, manual: true);
                bool missingManual = stored is not null && manual is null;

                var (paths, plan, needsChoice) = await HwpInstallations.InspectWithTimeoutAsync(token =>
                {
                    var found = HwpInstallations.FindAll(token);
                    InstallationNames.Load(found);
                    bool needsChoice = stored is null && HwpInstallations.RequiresPathChoice(found, automatic);
                    string? preferred = stored is null && !needsChoice ? HwpInstallations.ChoosePreferred(found, token) : null;
                    return (found, manual ?? (preferred is null ? null : CreatePlan(preferred)), needsChoice);
                });
                if (useAutomatic) SaveHookSettings.WriteAutomaticPath();
                ShowPaths(paths, plan?.HwpPath, showSingleCandidate: missingManual);
                if (missingManual)
                {
                    SetStatus("전에 고른 한글을 찾지 못했습니다(삭제·이동됐을 수 있습니다). 위 목록에서 다시 고르거나 [자동 선택]을 누르세요.", StatusKind.Warning);
                    return;
                }

                ShowPlan(plan, manual is not null);
                if (needsChoice)
                {
                    BuildStatus.Text = "한글이 여러 개 설치되어 있습니다. 위 목록에서 사용할 한글을 고르세요.";
                    _scanBuildNotice = ShowStatusWithBuildNotice("고른 한글은 바탕화면 아이콘과 문서 더블클릭에도 사용합니다.");
                    return;
                }
                if (manual is null && automatic) SaveHookSettings.TryWriteDetectedPath(plan?.HwpPath);
                RunningHangulState running = await Task.Run(HangulProcesses.GetState);
                StatusKind kind = StatusKinds.ForScan(_modeAvailable, _useHook, plan, running);
                string status = plan is null
                    ? "한글을 찾지 못했습니다. [폴더 선택…]으로 한글 설치 폴더를 고르거나 Hwp.exe 경로를 붙여넣고 Enter를 누르세요."
                    : !_modeAvailable
                        // 설정 파일이 손상돼 켜짐/꺼짐을 모르면 [한글 열기]가 잠긴다. "준비됐습니다"라고 하지 않는다.
                        ? "HWP 저장 고정 설정을 읽지 못해 한글 열기를 잠갔습니다. 위 스위치를 눌러 켜거나 끄면 다시 열 수 있습니다."
                        : DescribeRunningHangul(running)
                          ?? $"준비됐습니다. [{LauncherWindowController.GetLaunchButtonLabel(_useHook, plan)}]를 누르세요.";
                // 빌드 변경 안내는 ShowPlan에서 준비만 하고, 마지막 상태 문구와 함께 보여 준 뒤 확인 처리한다.
                _scanBuildNotice = ShowStatusWithBuildNotice(status, kind);
            });
        }

        /// <summary>마지막 Scan이 상태 문구에 붙여 보여 준 빌드 변경 안내. 시작할 때 이후 문구에도 다시 붙인다.</summary>
        private string? _scanBuildNotice;

        private void ShowPaths(IEnumerable<string> paths, string? selectedPath, bool showSingleCandidate = false)
        {
            string[] choices = selectedPath is null
                ? paths.ToArray()
                : paths.Concat(new[] { selectedPath }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            _isUpdatingUi = true;
            try
            {
                InstallationChoices.ItemsSource = choices;
                InstallationChoices.SelectedItem = choices.FirstOrDefault(path =>
                    string.Equals(path, selectedPath, StringComparison.OrdinalIgnoreCase));
                InstallationChoices.Visibility = choices.Length > (showSingleCandidate ? 0 : 1) ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        private void ShowPlan(LaunchPlan? plan, bool manual)
        {
            if (!string.Equals(_plan?.HwpPath, plan?.HwpPath, StringComparison.OrdinalIgnoreCase))
            {
                _observation?.Cancel();
                _observation = null;
                _logPath = null;
                LogButton.Visibility = Visibility.Collapsed;
                ClearProfilingStatus();
            }
            _plan = plan;
            _isManualPath = manual;
            _planInputFingerprint = ReadExternalPlanFingerprint();
            HwpPath.Text = plan?.HwpPath ?? "";
            if (plan is not null) NotifyBuildChange(plan);
            else _buildNotice = null;
            RefreshBuildStatus();
            UpdateButtons();
        }

        /// <summary>경로 카드의 빌드 안내. 저장 고정 스위치에 따라 덧붙이는 행동 안내가 달라진다.</summary>
        private void RefreshBuildStatus()
        {
            string status = DescribeBuild(_plan);
            string? hint = LauncherWindowController.DescribeLaunchHint(_useHook, _plan);
            BuildStatus.Text = _plan is null ? status
                : $"{(_isManualPath ? "직접 지정" : "자동 선택")} · {status}{(hint is null ? "" : "\n" + hint)}";
            RefreshApproveButton();
        }
}
