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

            await RunSingleExportAsync(sources[0]);
        }

        private static async Task<T> CheckExportPathsAsync<T>(Func<Func<string, bool>, T> check, CancellationToken token)
        {
            try
            {
                return await HwpInstallations.InspectWithTimeoutAsync(ct => check(path =>
                {
                    ct.ThrowIfCancellationRequested();
                    return File.Exists(path);
                }), cancellationToken: token);
            }
            catch (TimeoutException error)
            {
                throw new IOException("내보낼 폴더에 접근할 수 있는지 확인한 뒤 다시 시도하세요.", error);
            }
        }

        private async Task<string?> PromptExportDestinationAsync(string sourceFile, CancellationToken token)
        {
            string suggested = await CheckExportPathsAsync(
                exists => LauncherWindowController.SuggestExportPath(sourceFile, exists), token);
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
                token.ThrowIfCancellationRequested();
                if (destination.ShowDialog(this) != true) return null;
                string selected = destination.FileName;
                string? next = await CheckExportPathsAsync(exists => exists(selected)
                    ? LauncherWindowController.SuggestExportPath(sourceFile, exists) : null, token);
                if (next is null) return selected;
                SetStatus($"같은 이름의 HWP 파일이 있습니다. 다른 파일 이름을 지정하세요. (다음 후보: {Path.GetFileName(next)})", StatusKind.Warning);
                destination.FileName = Path.GetFileName(next);
            }
        }

        private async Task RunSingleExportAsync(string sourceFile)
        {
            await RunCancellableOperation(async token =>
            {
                string? destinationFile = await PromptExportDestinationAsync(sourceFile, token);
                if (destinationFile is null) return;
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
            await RunCancellableOperation(async token =>
            {
                var plan = await CheckExportPathsAsync(
                    exists => LauncherWindowController.SuggestBatchExportPaths(sources, exists), token);
                var result = await HwpxExport.RunBatchAsync(plan, (src, dst, ct) =>
                {
                    var worker = new ProcessStartInfo(WindowsIntegration.GetCurrentLauncherExecutablePath());
                    return HwpxExport.ExportAsync(src, dst, worker, ct);
                }, index => SetStatus(LauncherWindowController.FormatBatchExportProgress(index, plan.Count)), token);
                if (result.LastFile is string file)
                    SetStatus(result.Message, result.Kind, "폴더에서 보기", () => ShowInFolder(file));
                else SetStatus(result.Message, result.Kind);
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
            await RunSingleExportAsync(hwpx);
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
