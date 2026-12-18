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

/// <summary>MainWindow 분할: 내보내기·형식 확인·로그.</summary>
public partial class MainWindow
{
        private async void Export_Click(object sender, RoutedEventArgs e)
        {
            var source = new OpenFileDialog
            {
                Title = "HWP로 변환할 HWPX 문서 선택(여러 개 가능)",
                Filter = "한글 표준 문서|*.hwpx",
                CheckFileExists = true,
                Multiselect = true,
            };
            if (source.ShowDialog(this) != true) return;

            string[] sources = source.FileNames.Length > 0 ? source.FileNames : [source.FileName];
            if (sources.Length > 1)
            {
                await RunBatchExportAsync(sources);
                return;
            }

            string single = sources[0];
            string? destinationPath = PromptExportDestination(single);
            if (destinationPath is null) return;

            await RunSingleExportAsync(single, destinationPath);
        }

        private string? PromptExportDestination(string sourceFile)
        {
            string suggested = LauncherWindowController.SuggestExportPath(sourceFile, File.Exists);
            var destination = new SaveFileDialog
            {
                Title = "변환한 HWP 파일을 저장할 위치",
                Filter = "한글 문서|*.hwp",
                DefaultExt = ".hwp",
                FileName = Path.GetFileName(suggested),
                InitialDirectory = Path.GetDirectoryName(suggested),
                OverwritePrompt = false,
            };
            while (true)
            {
                if (destination.ShowDialog(this) != true) return null;
                if (!File.Exists(destination.FileName)) return destination.FileName;
                // E-2: 도우미가 시작되기 전에 겹침을 알려주고 다음 후보로 다시 묻는다. 덮어쓰기는 허용하지 않는다.
                ActivityStatus.Text = $"같은 이름의 HWP 파일이 있습니다. 다른 파일 이름을 지정하세요. (다음 후보: {Path.GetFileName(LauncherWindowController.SuggestExportPath(sourceFile, File.Exists))})";
                destination.FileName = Path.GetFileName(LauncherWindowController.SuggestExportPath(sourceFile, File.Exists));
            }
        }

        private async Task RunSingleExportAsync(string sourceFile, string destinationFile)
        {
            await RunCancellableOperation(async token =>
            {
                ActivityStatus.Text = "HWP 파일로 변환하는 중입니다. 한글에서 파일 접근을 물으면 허용하세요.";
                HwpxExportResult result;
                try
                {
                    var worker = new ProcessStartInfo(WindowsIntegration.GetCurrentLauncherExecutablePath());
                    result = await HwpxExport.ExportAsync(sourceFile, destinationFile, worker, token);
                }
                catch (HangulAlreadyRunningException)
                {
                    ActivityStatus.Text = "열려 있는 문서를 저장하고 한글을 모두 닫은 뒤 변환을 다시 시도하세요.";
                    return;
                }
                catch (InvalidDataException error)
                {
                    ActivityStatus.Text = error.Message;
                    return;
                }
                string engine = result.Version is null ? "한글 오토메이션 버전을 확인할 수 없습니다." : $"한글 오토메이션 {result.Version}";
                ActivityStatus.Text = $"HWP 파일로 변환했습니다. {destinationFile}\n{engine}";
                if (result.CleanupWarning is not null) ActivityStatus.Text += $"\n{result.CleanupWarning}";
            });
        }

        private async Task RunBatchExportAsync(string[] sources)
        {
            // N-2: 같은 폴더·E-2 규칙으로 출력을 정하고 ExportAsync를 순차로 반복한다.
            IReadOnlyList<(string Source, string Destination)> plan =
                LauncherWindowController.SuggestBatchExportPaths(sources, File.Exists);
            await RunCancellableOperation(async token =>
            {
                int done = 0, skipped = 0;
                var failures = new List<string>();
                string? cleanupWarning = null;
                for (int index = 0; index < plan.Count; index++)
                {
                    (string src, string dst) = plan[index];
                    token.ThrowIfCancellationRequested();
                    ActivityStatus.Text = LauncherWindowController.FormatBatchExportProgress(index, plan.Count);
                    try
                    {
                        var worker = new ProcessStartInfo(WindowsIntegration.GetCurrentLauncherExecutablePath());
                        HwpxExportResult result = await HwpxExport.ExportAsync(src, dst, worker, token);
                        if (result.CleanupWarning is not null) cleanupWarning ??= result.CleanupWarning;
                        done++;
                    }
                    catch (HangulAlreadyRunningException)
                    {
                        // 지금까지 끝난 분량을 버리지 않고 요약에 남긴다.
                        skipped = plan.Count - done - failures.Count;
                        ActivityStatus.Text = "열려 있는 문서를 저장하고 한글을 모두 닫은 뒤 변환을 다시 시도하세요. " +
                            LauncherWindowController.FormatBatchExportSummary(done, failures, skipped, cleanupWarning);
                        return;
                    }
                    catch (HwpxExportCanceledException error)
                    {
                        // 취소와 함께 정리 불확실 안내가 온 경우 메시지를 살리고, 앞선 파일의 별도 경고도 중복 없이 보존한다.
                        skipped = plan.Count - done - failures.Count;
                        string? extraWarning = cleanupWarning is not null && error.Message.Contains(cleanupWarning)
                            ? null : cleanupWarning;
                        ActivityStatus.Text = "변환을 중단했습니다. " +
                            LauncherWindowController.FormatBatchExportSummary(done, failures, skipped, extraWarning) +
                            $"\n{error.Message}";
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // 바깥 취소 문구가 요약을 덮지 않게 여기서 끝내고 정상 복귀한다.
                        skipped = plan.Count - done - failures.Count;
                        ActivityStatus.Text = "변환을 중단했습니다. " +
                            LauncherWindowController.FormatBatchExportSummary(done, failures, skipped, cleanupWarning);
                        return;
                    }
                    catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException)
                    {
                        failures.Add($"{Path.GetFileName(src)}: {error.Message}");
                    }
                }
                ActivityStatus.Text = "변환 완료: " +
                    LauncherWindowController.FormatBatchExportSummary(done, failures, skipped, cleanupWarning);
            });
        }

        private async void Verify_Click(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog
            {
                Title = "저장한 파일 형식 확인",
                Filter = "한글 문서|*.hwp;*.hwpx|모든 파일|*.*",
                CheckFileExists = true
            };
            if (picker.ShowDialog(this) != true) return;
            await RunCancellableOperation(async token =>
            {
                ActivityStatus.Text = "저장한 파일의 형식을 확인하는 중입니다.";
                try
                {
                    // E-1 문구 조립의 파일 I/O(형제 HWPX 존재·시각)까지 타임아웃 안에서 풀 스레드로 끝낸다.
                    // UI 스레드에서 멈춘 공유 폴더를 직접 읽으면 창이 멈출 수 있다.
                    SavedFileCheck result = await HwpInstallations.InspectWithTimeoutAsync(_ =>
                    {
                        SavedFileCheck inspected = SavedFileInspector.Inspect(picker.FileName);
                        return inspected with
                        {
                            Note = LauncherWindowController.AppendVerifyHints(inspected.Note, inspected.Kind,
                                picker.FileName, File.Exists, File.GetLastWriteTimeUtc),
                        };
                    }, cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    ActivityStatus.Text = result.Note;
                }
                catch (TimeoutException)
                {
                    ActivityStatus.Text = "파일 형식 확인이 지연됐습니다. 파일에 접근할 수 있는지 확인한 뒤 다시 시도하세요.";
                }
            });
        }

        private void Log_Click(object sender, RoutedEventArgs e)
        {
            if (_logPath is null) return;
            try
            {
                using Process? process = Process.Start(new ProcessStartInfo(_logPath) { UseShellExecute = true });
            }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
            {
                ActivityStatus.Text = $"실행 로그를 열지 못했습니다. {error.Message}";
            }
        }
}
