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
                SetStatus($"같은 이름의 HWP 파일이 있습니다. 다른 파일 이름을 지정하세요. (다음 후보: {Path.GetFileName(LauncherWindowController.SuggestExportPath(sourceFile, File.Exists))})", StatusKind.Warning);
                destination.FileName = Path.GetFileName(LauncherWindowController.SuggestExportPath(sourceFile, File.Exists));
            }
        }

        private async Task RunSingleExportAsync(string sourceFile, string destinationFile)
        {
            await RunCancellableOperation(async token =>
            {
                SetStatus("HWP 파일로 변환하는 중입니다. 한글에서 파일 접근을 물으면 허용하세요.");
                HwpxExportResult result;
                try
                {
                    var worker = new ProcessStartInfo(WindowsIntegration.GetCurrentLauncherExecutablePath());
                    result = await HwpxExport.ExportAsync(sourceFile, destinationFile, worker, token);
                }
                catch (HangulAlreadyRunningException)
                {
                    SetStatus("열려 있는 문서를 저장하고 한글을 모두 닫은 뒤 변환을 다시 시도하세요.", StatusKind.Warning);
                    return;
                }
                catch (InvalidDataException error)
                {
                    SetStatus(error.Message, StatusKind.Error);
                    return;
                }
                string engine = result.Version is null ? "한글 오토메이션 버전을 확인할 수 없습니다." : $"한글 오토메이션 {result.Version}";
                SetStatus(LauncherWindowController.JoinStatus($"HWP 파일로 변환했습니다. {destinationFile}", engine, result.CleanupWarning),
                    result.CleanupWarning is null ? StatusKind.Success : StatusKind.Warning,
                    "폴더에서 보기", () => ShowInFolder(destinationFile));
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
                string? lastDone = null;
                // 하나라도 만들었으면 결과가 있는 폴더를 바로 열 수 있게 한다.
                void Finish(string text)
                {
                    StatusKind kind = StatusKinds.ForBatchExport(done, failures.Count, skipped);
                    if (kind == StatusKind.Success && cleanupWarning is not null) kind = StatusKind.Warning;
                    if (lastDone is string file) SetStatus(text, kind, "폴더에서 보기", () => ShowInFolder(file));
                    else SetStatus(text, kind);
                }
                for (int index = 0; index < plan.Count; index++)
                {
                    (string src, string dst) = plan[index];
                    token.ThrowIfCancellationRequested();
                    SetStatus(LauncherWindowController.FormatBatchExportProgress(index, plan.Count));
                    try
                    {
                        var worker = new ProcessStartInfo(WindowsIntegration.GetCurrentLauncherExecutablePath());
                        HwpxExportResult result = await HwpxExport.ExportAsync(src, dst, worker, token);
                        if (result.CleanupWarning is not null) cleanupWarning ??= result.CleanupWarning;
                        done++;
                        lastDone = dst;
                    }
                    catch (HangulAlreadyRunningException)
                    {
                        // 지금까지 끝난 분량을 버리지 않고 요약에 남긴다.
                        skipped = plan.Count - done - failures.Count;
                        Finish("열려 있는 문서를 저장하고 한글을 모두 닫은 뒤 변환을 다시 시도하세요. " +
                            LauncherWindowController.FormatBatchExportSummary(done, failures, skipped, cleanupWarning));
                        return;
                    }
                    catch (HwpxExportCanceledException error)
                    {
                        // 취소와 함께 정리 불확실 안내가 온 경우 메시지를 살리고, 앞선 파일의 별도 경고도 중복 없이 보존한다.
                        skipped = plan.Count - done - failures.Count;
                        string? extraWarning = cleanupWarning is not null && error.Message.Contains(cleanupWarning)
                            ? null : cleanupWarning;
                        Finish("변환을 중단했습니다. " +
                            LauncherWindowController.FormatBatchExportSummary(done, failures, skipped, extraWarning) +
                            $"\n{error.Message}");
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // 바깥 취소 문구가 요약을 덮지 않게 여기서 끝내고 정상 복귀한다.
                        skipped = plan.Count - done - failures.Count;
                        Finish("변환을 중단했습니다. " +
                            LauncherWindowController.FormatBatchExportSummary(done, failures, skipped, cleanupWarning));
                        return;
                    }
                    catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException)
                    {
                        failures.Add($"{Path.GetFileName(src)}: {error.Message}");
                    }
                }
                Finish("변환 완료: " +
                    LauncherWindowController.FormatBatchExportSummary(done, failures, skipped, cleanupWarning));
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
            await VerifyFileAsync(picker.FileName);
        }

        private async Task VerifyFileAsync(string file)
        {
            await RunCancellableOperation(async token =>
            {
                SetStatus("저장한 파일의 형식을 확인하는 중입니다.");
                try
                {
                    // E-1 문구 조립의 파일 I/O(형제 HWPX 존재·시각)까지 타임아웃 안에서 풀 스레드로 끝낸다.
                    // UI 스레드에서 멈춘 공유 폴더를 직접 읽으면 창이 멈출 수 있다.
                    (SavedFileCheck result, string? newerHwpx) = await HwpInstallations.InspectWithTimeoutAsync(_ =>
                    {
                        SavedFileCheck inspected = SavedFileInspector.Inspect(file);
                        string? sibling = inspected.Kind == SavedFileKind.HwpCandidate
                            ? LauncherWindowController.FindNewerSiblingHwpx(file, File.Exists, File.GetLastWriteTimeUtc)
                            : null;
                        return (inspected with
                        {
                            Note = LauncherWindowController.AppendVerifyHints(inspected.Note, inspected.Kind,
                                file, File.Exists, File.GetLastWriteTimeUtc),
                        }, sibling);
                    }, cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    // 끌어다 놓으면 파일 고르기 창이 없으므로 어느 파일의 결과인지 함께 적는다.
                    string text = $"{Path.GetFileName(file)}\n{result.Note}";
                    StatusKind kind = StatusKinds.For(result.Kind, newerHwpx is not null);
                    // HWPX면 같은 파일을 다시 고르지 않고 바로 변환으로 이어 준다. 변환 도우미는 .hwpx 확장자만 받는다.
                    string? convertible = newerHwpx ?? (result.Kind == SavedFileKind.HwpxCandidate &&
                        string.Equals(Path.GetExtension(file), ".hwpx", StringComparison.OrdinalIgnoreCase) ? file : null);
                    if (convertible is string hwpx) SetStatus(text, kind, "HWP로 변환…", () => ConvertFile(hwpx));
                    else SetStatus(text, kind);
                }
                catch (TimeoutException)
                {
                    SetStatus("파일 형식 확인이 지연됐습니다. 파일에 접근할 수 있는지 확인한 뒤 다시 시도하세요.", StatusKind.Error);
                }
            });
        }

        private async void ConvertFile(string hwpx)
        {
            if (_busy) return;
            if (PromptExportDestination(hwpx) is string destination) await RunSingleExportAsync(hwpx, destination);
        }

        private void ShowInFolder(string file)
        {
            try
            {
                using Process? process = Process.Start("explorer.exe", $"/select,\"{file}\"");
            }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
            {
                SetStatus($"폴더를 열지 못했습니다. {error.Message}", StatusKind.Error);
            }
        }

        /// <summary>끌어온 것이 한글 문서 하나면 그 경로. 형식 확인은 읽기만 하므로 문서를 바꾸지 않는다.</summary>
        private string? GetDroppedDocument(DragEventArgs e) =>
            !_busy && e.Data.GetData(DataFormats.FileDrop) is string[] files
                ? LauncherWindowController.SelectDroppedDocument(files)
                : null;

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return; // 경로 칸에 글자를 끌어오는 동작은 그대로 둔다.
            bool accepted = GetDroppedDocument(e) is not null;
            e.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            DropHint.Visibility = accepted ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Window_PreviewDragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

        private void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            DropHint.Visibility = Visibility.Collapsed;
            if (GetDroppedDocument(e) is not string file) return;
            e.Handled = true;
            // 탐색기가 놓기 처리를 기다리는 동안 멈추지 않게 처리기를 먼저 끝낸다.
            _ = Dispatcher.BeginInvoke(new Action(async () => await VerifyFileAsync(file)));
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
                SetStatus($"실행 로그를 열지 못했습니다. {error.Message}", StatusKind.Error);
            }
        }
}
