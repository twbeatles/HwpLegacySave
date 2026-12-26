using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using HwpSaveHook.Launcher;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;
using Microsoft.Win32;

namespace HwpSaveHook.Gui;

/// <summary>MainWindow 분할: 한컴 업데이트 대응(빌드별 승인·빌드 변경 안내·변환 감지·자가 진단·검증 목록 갱신).</summary>
public partial class MainWindow
{
        /// <summary>[이 빌드에 실험 적용]/[실험 적용 취소] 버튼을 현재 계획에 맞춘다.</summary>
        private void RefreshApproveButton()
        {
            if (_plan is LaunchPlan plan && TransparentRunner.CanTryThisBuild(plan))
            {
                ApproveBuildButton.Content = "이 빌드에 실험 적용";
                ApproveBuildButton.Visibility = Visibility.Visible;
            }
            else if (_plan is { ApprovedBuild: true })
            {
                ApproveBuildButton.Content = "이 빌드의 실험 적용 취소";
                ApproveBuildButton.Visibility = Visibility.Visible;
            }
            else
            {
                ApproveBuildButton.Visibility = Visibility.Collapsed;
            }
            ApproveBuildButton.IsEnabled = !_busy;
        }

        private async void ApproveBuild_Click(object sender, RoutedEventArgs e)
        {
            if (_plan is not LaunchPlan plan || plan.ActualSha256 is not string sha) return;
            bool revoke = plan.ApprovedBuild;
            if (!revoke && !LauncherDialog.Confirm(this, "이 빌드에 HWP 저장 고정을 시도할까요?",
                    "이 한글 빌드는 검증 목록에 없지만 같은 방식이 통하는 구조입니다. " +
                    "이 빌드에만 적용하며, 한글이 다시 업데이트되면 새 빌드는 다시 묻습니다.\n\n" +
                    "중요한 문서는 먼저 백업하고, 처음 한 번은 [저장 자가 진단…]으로 결과를 확인하세요.",
                    StatusKind.Warning, "실험 적용", cancelIsDefault: true))
            {
                return;
            }

            await RunOperation(async () =>
            {
                try
                {
                    await Task.Run(() =>
                    {
                        if (revoke) SaveHookSettings.RevokeBuild(sha);
                        else SaveHookSettings.ApproveBuild(sha);
                    });
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
                {
                    SetStatus($"설정을 저장하지 못했습니다. {error.Message}", StatusKind.Error);
                    return;
                }

                LaunchPlan updated = await HwpInstallations.InspectWithTimeoutAsync(_ => CreatePlan(plan.HwpPath));
                ShowPlan(updated, _isManualPath);
                if (revoke && updated.ApprovedBuild)
                    SetStatus("이 빌드가 다시 승인되었습니다. 실험 적용 상태를 확인하세요.", StatusKind.Warning);
                else if (revoke) SetStatus("이 빌드의 실험 적용을 취소했습니다.");
                else if (updated.Hooked)
                    SetStatus("이 빌드에 HWP 저장 고정을 시도합니다. 처음 저장한 뒤 [저장 자가 진단…]이나 [저장 파일 형식 확인]으로 결과를 꼭 확인하세요.");
                else SetStatus("이 빌드를 승인했지만 HWP 저장 고정을 적용할 수 없습니다. 위 안내를 확인하세요.", StatusKind.Warning);
            });
        }

        /// <summary>표시할 빌드 변경 안내(경로, SHA-256, 문구). 사용자에게 보인 뒤 확인 처리한다.</summary>
        private (string Path, string Sha, string Text)? _buildNotice;

        /// <summary>
        /// 한컴 업데이트로 빌드가 바뀌었으면 안내를 준비한다. 확인 처리(<see cref="ShowStatusWithBuildNotice"/>)를 하기 전까지는
        /// 다음 계획 표시나 다음 실행에서도 다시 나온다. 바로 뒤에 다른 문구가 덮어도 안내가 사라지지 않게 하려는 것이다.
        /// </summary>
        private void NotifyBuildChange(LaunchPlan plan)
        {
            _buildNotice = null;
            if (plan.ActualSha256 is not string sha) return;
            string? previous;
            try { previous = SaveHookSettings.ObserveBuild(plan.HwpPath, sha, plan.BuildLabel); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException)
            {
                return; // 안내용 기록이다. 실패해도 다른 기능에 영향을 주지 않는다.
            }
            if (previous is null) return;
            string text = LauncherWindowController.DescribeBuildChange(previous, plan);
            _buildNotice = (plan.HwpPath, sha, text);
            SetStatus(text);
        }

        /// <summary>
        /// 준비된 빌드 변경 안내를 상태 문구 앞에 붙이고 확인 처리한다. 붙인 안내를 돌려준다
        /// (시작할 때 뒤이은 업데이트 결과·변환 경고 문구에도 다시 붙인다).
        /// </summary>
        private string? ShowStatusWithBuildNotice(string status, StatusKind kind = StatusKind.Info)
        {
            if (_buildNotice is not var (path, sha, text))
            {
                SetStatus(status, kind);
                return null;
            }
            SetStatus(LauncherWindowController.JoinStatus(text, status), kind);
            _buildNotice = null;
            SaveHookSettings.AcknowledgeBuildChange(path, sha);
            return text;
        }

        /// <summary>지난번 이후 후킹한 한글에서 HWPX 변환이 감지됐으면 알린다. 알렸으면 true.</summary>
        private async Task<bool> ShowConversionAlertsAsync(string? buildNotice = null)
        {
            try
            {
                string? text = await Task.Run(() =>
                {
                    DateTime since = SaveHookSettings.ReadConversionAlertAck();
                    string? message = LauncherWindowController.DescribeConversionAlerts(RejitLog.FindConversionAlerts(since));
                    if (message is not null) SaveHookSettings.WriteConversionAlertAck(DateTime.UtcNow);
                    return message;
                });
                if (text is null) return false;
                SetStatus(LauncherWindowController.JoinStatus(text, buildNotice), StatusKind.Warning);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                return false;
            }
        }

        /// <summary>
        /// 서명된 온라인 검증 목록을 조용히 갱신한다. 새 목록을 받았고 현재 한글의 판정이 바뀌면 화면을 고친다.
        /// 실패(오프라인·목록 없음·서명 오류)는 내장 목록으로 계속 동작하므로 알리지 않는다.
        /// </summary>
        private async Task RefreshBuildCatalogAsync(CancellationToken token)
        {
            bool changed;
            try
            {
                changed = await Task.Run(() => SignedBuildCatalog.Refresh(cancellationToken: token), token);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or FormatException
                                          or System.Security.Cryptography.CryptographicException or InvalidOperationException
                                          or UnauthorizedAccessException or SecurityException or OperationCanceledException
                                          or ManifestExpiredException)
            {
                return;
            }
            if (_plan is not LaunchPlan current || current.Hooked) return;
            bool hasCachedMatch = changed;
            if (!hasCachedMatch && current.ActualSha256 is string sha)
            {
                try
                {
                    hasCachedMatch = await Task.Run(() => SignedBuildCatalog.LoadCachedBuilds().Any(entry =>
                        string.Equals(entry.Sha256, sha, StringComparison.OrdinalIgnoreCase)), token);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or OperationCanceledException)
                {
                    return;
                }
            }
            if (!hasCachedMatch) return;
            if (_busy)
            {
                _pendingCatalogReplan = true;
                return;
            }
            await ReplanFromUpdatedCatalogAsync(current.HwpPath);
        }

        private async Task ReplanFromUpdatedCatalogAsync(string hwpPath)
        {
            if (_shutdown.IsCancellationRequested || _busy || _plan is not LaunchPlan current || current.Hooked) return;
            if (!string.Equals(current.HwpPath, hwpPath, StringComparison.OrdinalIgnoreCase)) return;
            if (await RefreshPlanAsync(current.HwpPath) && _plan is { Hooked: true, DistributedBuild: not null })
            {
                SetStatus("온라인 검증 목록이 갱신돼 이 한글에도 HWP 저장 고정을 적용할 수 있게 됐습니다.", StatusKind.Success);
            }
        }

        private async void SelfTest_Click(object sender, RoutedEventArgs e)
        {
            if (_plan is not LaunchPlan selected) return;
            var picker = new OpenFileDialog
            {
                Title = "자가 진단에 쓸 HWP 문서 선택(원본은 바뀌지 않습니다)",
                Filter = "한글 문서 (*.hwp)|*.hwp",
                CheckFileExists = true
            };
            if (picker.ShowDialog(this) != true) return;
            if (!LauncherDialog.Confirm(this, "저장 자가 진단",
                    "고른 문서의 복사본을 HWP 저장 고정으로 엽니다. 원본 문서는 바뀌지 않습니다.\n\n" +
                    "1. 열려 있는 한글을 모두 닫아 주세요.\n" +
                    "2. 복사본이 열리면 내용을 조금 고친 뒤 [저장](Ctrl+S)합니다.\n" +
                    "3. 한글을 닫으면 결과를 자동으로 판정합니다.",
                    StatusKind.Info, "진단 시작"))
            {
                return;
            }

            string source = picker.FileName;
            await RunCancellableOperation(async token =>
            {
                SetStatus("자가 진단을 준비하는 중입니다.");
                // 자가 진단은 스위치와 관계없이 HWP 저장 고정으로 연다. 적용할 수 없는 빌드면 그 사유를 알린다.
                LaunchPlan plan = await HwpInstallations.InspectWithTimeoutAsync(_ => CreatePlan(selected.HwpPath),
                    cancellationToken: token);
                SelfTestOutcome outcome;
                try
                {
                    // 적용할 수 없는 빌드이거나 한글이 실행 중이면 문서 사본을 만들지 않는다.
                    SelfTestOutcome? blocked = await Task.Run(() => SaveSelfTest.CheckCanStart(plan), token);
                    if (blocked is not null)
                    {
                        outcome = blocked;
                    }
                    else
                    {
                        SelfTestSnapshot snapshot = await Task.Run(() => SaveSelfTest.Prepare(source), token);
                        SetStatus("자가 진단 중입니다. 열린 한글에서 내용을 조금 고쳐 저장(Ctrl+S)한 뒤 한글을 닫아 주세요.");
                        try
                        {
                            outcome = await SaveSelfTest.RunAsync(plan, snapshot, AppDomain.CurrentDomain.BaseDirectory, token);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            if (!_shutdown.IsCancellationRequested)
                                SetStatus(LauncherWindowController.SelfTestCanceledMessage, StatusKind.Warning);
                            return;
                        }
                    }
                }
                catch (HangulAlreadyRunningException)
                {
                    SetStatus("한글이 이미 실행 중이라 자가 진단을 시작하지 않았습니다. 한글을 모두 닫은 뒤 다시 시도하세요.", StatusKind.Warning);
                    return;
                }
                // N-1: 미등록 compatible 빌드에서 통과하면 검증 제보를 안내한다. 내장·온라인 검증 빌드는 제외한다.
                if (outcome.Passed && plan.Build?.HasCompatibleTarget == true && plan.DistributedBuild is null)
                {
                    SetStatus($"저장 자가 진단: {outcome.Message}\n" +
                        "이 결과를 제보하면 검증 목록에 추가할 수 있습니다. [빌드 정보 복사]로 복사해 알려주세요.", StatusKind.Success);
                }
                else
                {
                    SetStatus($"저장 자가 진단: {outcome.Message}", StatusKinds.For(outcome));
                }
                if (!outcome.Passed && outcome.Verdict != SelfTestVerdict.NotSaved)
                {
                    LauncherDialog.Notify(this, "저장 자가 진단 결과", outcome.Message + (outcome.EvidencePath is null ? ""
                            : $"\n\n확인한 파일: {outcome.EvidencePath}\n(자가 진단 사본은 {SaveSelfTest.Retention.Days}일 뒤 다음 진단 때 자동으로 지웁니다.)"),
                        StatusKinds.For(outcome));
                }
            });
        }

        private async void CopyBuildInfo_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_plan is not LaunchPlan selected)
            {
                SetStatus("먼저 사용할 한글을 찾은 뒤 [빌드 정보 복사]를 누르세요.", StatusKind.Warning);
                return;
            }
            await RunCancellableOperation(async token =>
            {
                SetStatus("빌드 정보를 준비하는 중입니다.");
                try
                {
                    (string? text, string? readError) = await HwpInstallations.InspectWithTimeoutAsync<(string? Text, string? Error)>(_ =>
                    {
                        // N-1: 설치 경로는 기본으로 뺀다. CLI inspect와 같은 조립을 쓴다.
                        string? hash = SaveHookLauncher.TryHashFile(selected.HwpPath);
                        HwpBuildInfo build = HwpBuildInspector.Inspect(selected.HwpPath);
                        if (build.Kind == HwpBuildKind.Unreadable)
                            return (null, build.Error ?? "실행 파일을 읽을 수 없습니다.");
                        KnownHwpBuild? known = HwpBuildCatalog.Find(hash);
                        var distributed = SignedBuildCatalog.LoadCachedBuilds();
                        KnownHwpBuild? dist = known is null && hash is not null
                            ? distributed.FirstOrDefault(entry =>
                                string.Equals(entry.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                            : null;
                        bool distMatch = dist is not null && SaveHookLauncher.MatchesDistributed(build, dist);
                        string reason = known is not null ? "build-hash-match" :
                            distMatch ? SaveHookLauncher.CatalogHashMatchReason :
                            SaveHookLauncher.EvaluateStructure(build, hash, allowCompatible: false,
                                x64ProfilerAvailable: SaveHookLauncher.HasX64Profiler()).Reason;
                        KnownHwpBuild? entry = BuildReport.BuildCatalogEntry(hash, build,
                            BuildReport.ResolveProductName(known, build));
                        var fields = BuildReport.BuildFields(hash, build, known, distMatch, reason,
                            UpdateInstaller.CurrentVersion.ToString());
                        return (BuildReport.FormatHumanReadable(fields, entry), null);
                    }, cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    if (text is null)
                    {
                        SetStatus($"한글 실행 파일을 읽지 못해 빌드 정보를 복사하지 못했습니다. ({readError})", StatusKind.Error);
                        return;
                    }
                    try
                    {
                        Clipboard.SetText(text);
                    }
                    catch (Exception error) when (error is System.Runtime.InteropServices.ExternalException or
                                                              System.Runtime.InteropServices.COMException)
                    {
                        // 다른 프로그램이 클립보드를 잡고 있으면 SetText가 실패한다. async void 크래시 대신 안내한다.
                        SetStatus("클립보드를 지금 사용하지 못했습니다. 다른 프로그램의 복사가 끝나면 다시 [빌드 정보 복사]를 눌러주세요.", StatusKind.Warning);
                        return;
                    }
                    SetStatus("빌드 정보를 클립보드에 복사했습니다. 설치 경로는 포함되지 않았습니다. 이슈에 붙여 넣으면 검증 목록 추가에 씁니다.",
                        StatusKind.Success, "제보 페이지 열기", () => OpenUrl(UpdateInstaller.ReportUrl));
                }
                catch (TimeoutException)
                {
                    SetStatus("빌드 정보 확인이 지연됐습니다. 한글 파일을 읽을 수 있는지 확인한 뒤 다시 시도하세요.", StatusKind.Error);
                }
            });
        }
}
