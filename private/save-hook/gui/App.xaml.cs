using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using HwpSaveHook.Launcher;
using HwpSaveHook.Launcher.Discovery;
using HwpSaveHook.Launcher.Execution;
using HwpSaveHook.Launcher.Inspection;
using HwpSaveHook.Launcher.Platform;
using HwpSaveHook.Launcher.Update;

namespace HwpSaveHook.Gui;

public partial class App : Application
{
    private async void App_Startup(object sender, StartupEventArgs e)
    {
        if (e.Args.Length > 0 && e.Args[0] == "--export-worker")
        {
            Shutdown(HwpxExport.RunWorker(e.Args));
            return;
        }

        if (e.Args.Length > 0 && e.Args[0] == "--smoke")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                string directory = AppDomain.CurrentDomain.BaseDirectory;
                if (!UpdateInstaller.CheckRuntimeFiles(directory))
                {
                    Shutdown(1);
                    return;
                }
                var window = new MainWindow(smoke: true);
                if (window.VerifyButton.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("File format verification is hidden at startup.");
                new TransparentProgress(Dispatcher, TimeSpan.FromSeconds(2)).Close();
                // TransparentRunner.RunAsync의 ConfigureAwait(false) 이후 스레드풀(MTA)에서
                // UI 스레드(STA)로 마샬링해 InstallationChoiceWindow를 생성할 수 있는지 검증한다.
                var interaction = new WpfTransparentInteraction(Dispatcher);
                await Task.Run(() => interaction.InvokeOnUi(() =>
                {
                    _ = new InstallationChoiceWindow(["Hwp 2022", "Hwp 2024"]);
                    return true;
                }));
                VerifyNetFrameworkRuntimeInvariants();
                Shutdown(0);
            }
            catch (Exception)
            {
                Shutdown(1);
            }
            return;
        }

        if (e.Args.Length > 0 && e.Args[0] is "--apply-update" or "--recover-update")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await Task.Run(() => ApplyUpdate(e.Args)));
            return;
        }

        string launcher = WindowsIntegration.GetCurrentLauncherExecutablePath();
        if (!UpdateInstaller.CanRelaunch(Path.GetDirectoryName(launcher)!))
        {
            try
            {
                using Process helper = UpdateInstaller.LaunchRecoveryHelper(launcher, e.Args);
                Shutdown(0);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                          System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                MessageBox.Show($"중단된 업데이트를 복구하지 못했습니다.\n{error.Message}", Title,
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
            return;
        }

        // 일반 창·문서 열기 모드의 마지막 방어선. 개별 처리기의 예외 필터가 놓친 예외로 런처가
        // 안내 없이 종료되지 않게 한다(--smoke·--export-worker·업데이트 도우미는 자체 처리).
        DispatcherUnhandledException += OnUnexpectedError;

        var (isOpenMode, forwardedArgs) = SaveHookSettings.ParseOpenArgs(e.Args);
        if (!isOpenMode)
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        int exitCode = await RunTransparentAsync(forwardedArgs);
        Shutdown(exitCode);
    }

    // .NET Framework 4.8 전용 동작(Path.GetFileName 불법 문자 예외, #if NETFRAMEWORK 인자 인용 등)을
    // 배포 EXE의 --smoke 경로에서 직접 검증해 .NET 10 단위 테스트와의 런타임 격차를 막는다.
    private static void VerifyNetFrameworkRuntimeInvariants()
    {
        foreach (string malformed in new[]
        {
            "cmd /c \"C:\\Program Files\\App\\viewer.exe\" \"%1\"",
            "foo|bar.exe \"%1\"",
            "app<1>.exe --open \"%1\"",
        })
        {
            if (WindowsIntegration.IsHangulCommand(malformed) ||
                WindowsIntegration.IsWrapperCommand(malformed) ||
                WindowsIntegration.ClassifyWrapperCommand(malformed, @"C:\Tools\HwpSaveHook.exe") != IntegrationStatus.Disabled)
            {
                throw new InvalidOperationException($"Unexpected command classification in net48 smoke check: {malformed}");
            }
        }

        if (!UpdateInstaller.IsExpectedLauncherExecutable(@"C:\Tools\hwpsavehook.exe") ||
            UpdateInstaller.IsExpectedLauncherExecutable(@"C:\Tools\HwpSaveHook (1).exe"))
        {
            throw new InvalidOperationException("Unexpected launcher executable validation in net48 smoke check.");
        }

        Uri httpsBase = new("https://github.com/twbeatles/HwpLegacySave/releases/latest");
        if (UpdateInstaller.ResolveHttpsRedirect(httpsBase, "https://objects.githubusercontent.com/pkg.zip").Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("HTTPS redirect resolution failed.");
        bool blockedHttp = false;
        try { _ = UpdateInstaller.ResolveHttpsRedirect(httpsBase, "http://example.com/pkg.zip"); }
        catch (InvalidOperationException) { blockedHttp = true; }
        if (!blockedHttp) throw new InvalidOperationException("HTTP downgrade redirect was not blocked.");

        var dummyPlan = new LaunchPlan(
            @"C:\HNC\Hwp.exe", false, "forced-no-hook", null, SaveHookLauncher.ProfilerClsid,
            null, SaveHookLauncher.DefaultExpectedSha256, new Dictionary<string, string>(StringComparer.Ordinal));
        ProcessStartInfo start = SaveHookLauncher.CreateStartInfo(
            dummyPlan, applyProfiler: false, [@"C:\My Docs\공백 문서.hwp", @"C:\Dir With Trailing\"], profilerLog: null);
        if (!start.Arguments.Contains("\"C:\\My Docs\\공백 문서.hwp\"") ||
            !start.Arguments.Contains("\"C:\\Dir With Trailing\\\\\""))
        {
            throw new InvalidOperationException($"Unexpected net48 argument quoting: {start.Arguments}");
        }
    }

    /// <summary>임시 폴더에 복사된 헬퍼로 실행될 때 설치 폴더를 교체한다.</summary>
    private static int ApplyUpdate(string[] args)
    {
        string? Value(string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        string? installDir = Value("--install-dir");
        if (installDir is null ||
            !int.TryParse(Value("--parent-pid"), NumberStyles.None, CultureInfo.InvariantCulture, out int parent) ||
            !long.TryParse(Value("--parent-start"), NumberStyles.None, CultureInfo.InvariantCulture, out long parentStart))
        {
            return 2;
        }

        string helper = WindowsIntegration.GetCurrentLauncherExecutablePath();
        bool recovering = args[0] == "--recover-update";
        int forwardIndex = Array.IndexOf(args, "--forward");
        string[] forwardedArgs = forwardIndex < 0 ? [] : args.Skip(forwardIndex + 1).ToArray();
        UpdateResult result;
        while (true)
        {
            result = recovering
                ? UpdateInstaller.RecoverAfterParentExit(helper, installDir, parent, parentStart)
                : UpdateInstaller.Apply(helper, installDir, parent, parentStart, SaveHookLauncher.IsHangulRunningInSession);
            if (result.Status is not ("failed" or "recovery-required")) break;

            if (!recovering)
            {
                MessageBox.Show(result.Message ?? "업데이트를 완료하지 못했습니다.", Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            }

            // 복구가 끝나야 문서를 열 수 있다. 한글을 닫고 다시 시도할 기회를 주고, 열려던 문서를 알려 준다.
            var (isOpenMode, documents) = SaveHookSettings.ParseOpenArgs(forwardedArgs);
            string pending = isOpenMode && documents.Length > 0
                ? $"\n\n열려던 문서: {string.Join(", ", documents)}\n복구가 끝나면 이 문서를 엽니다."
                : "";
            MessageBoxResult answer = MessageBox.Show(
                $"{result.Message ?? "중단된 업데이트를 복구하지 못했습니다."}{pending}\n\n한글을 닫은 뒤 [확인]을 누르면 다시 시도합니다.",
                Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.OK) break;
        }
        // "failed"는 설치 파일을 바꾸기 전에 멈춘 경우다(한글 실행 중, 검증 실패 등). 이전 런처가 이미 종료됐으면
        // 그대로 다시 열어 사용자가 닫힌 런처를 직접 찾지 않게 한다. 이전 런처가 아직 살아 있으면(대기 시간 초과) 열지 않는다.
        bool unchangedAfterFailure = !recovering && result.Status == "failed" &&
                                     !UpdateInstaller.IsProcessRunning(parent, parentStart);
        if (args.Contains("--relaunch") &&
            (result.Status is ("applied" or "rolled-back" or "recovered") || unchangedAfterFailure) &&
            UpdateInstaller.CanRelaunch(installDir))
        {
            string launcher = Path.Combine(installDir, "HwpSaveHook.exe");
            try
            {
                using Process? restarted = Process.Start(UpdateInstaller.CreateRelaunchStartInfo(installDir, forwardedArgs));
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                MessageBox.Show($"업데이트 후 런처를 다시 열지 못했습니다.\n{launcher}\n{error.Message}",
                    "한글 HWP 저장 런처", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        return result.Status is "applied" or "recovered" || (recovering && result.Status == "rolled-back") ? 0 : 1;
    }

    private const string Title = "한글 HWP 저장 런처";

    private bool _reportingUnexpectedError;

    private void OnUnexpectedError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (_reportingUnexpectedError) return; // 안내 창이 떠 있는 동안 반복되는 예외로 창이 쌓이지 않게 한다.
        _reportingUnexpectedError = true;
        try
        {
            MessageBox.Show($"예상하지 못한 오류가 발생했습니다. 작업을 다시 시도하거나 런처를 다시 실행해 주세요.\n{e.Exception.Message}",
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception) { /* 안내조차 띄울 수 없으면 조용히 계속한다. */ }
        finally
        {
            _reportingUnexpectedError = false;
        }
    }

    /// <summary>투명 실행의 WPF 상호작용. 판정과 대기는 <see cref="TransparentRunner"/>가 맡는다.</summary>
    private sealed class WpfTransparentInteraction(Dispatcher dispatcher, TransparentProgress? progress = null)
        : ITransparentInteraction
    {
        internal T InvokeOnUi<T>(Func<T> action) =>
            dispatcher.CheckAccess() ? WithoutProgress(action) : dispatcher.Invoke(() => WithoutProgress(action));

        // 확인 창이 진행 표시 뒤에 가리지 않게 숨겼다가, 답한 뒤 다시 기다리는 동안에만 보인다.
        private T WithoutProgress<T>(Func<T> action)
        {
            progress?.Suspend();
            try { return action(); }
            finally { progress?.Resume(); }
        }

        public (bool Confirmed, string? SelectedPath) ChooseInstallation(IReadOnlyList<string> choices) =>
            InvokeOnUi(() =>
            {
                var choice = new InstallationChoiceWindow(choices);
                if (choice.ShowDialog() != true) return (false, (string?)null);
                return (true, choice.SelectedPath);
            });

        public NormalModeChoice ConfirmNormalMode(string detail, bool canTryThisBuild) =>
            InvokeOnUi(() =>
            {
                // 예: 한컴 자동 업데이트로 Hwp.exe 빌드가 바뀐 경우. 조용히 일반 모드로 열면 HWPX로 저장된다.
                string intro = "선택한 한글에는 지금 HWP 저장 고정을 적용할 수 없습니다.\n" +
                               "그대로 열어 저장하면 HWPX(.hwpx)로 바뀔 수 있습니다.\n\n" +
                               $"사유: {detail}\n\n";
                if (!canTryThisBuild)
                {
                    return MessageBox.Show(
                        intro + "고정 없이 열까요? 자세한 상태는 한글 HWP 저장 런처(HwpSaveHook.exe)에서 볼 수 있습니다.",
                        Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK
                        ? NormalModeChoice.OpenNormal
                        : NormalModeChoice.Cancel;
                }

                // 구조 판정은 통과한 빌드다. 이 빌드(SHA-256)에만 실험 적용을 승인할 수 있다.
                MessageBoxResult answer = MessageBox.Show(
                    intro +
                    "[예] 이 빌드에 실험 적용: 이 한글 빌드에만 HWP 저장 고정을 시도합니다. 처음 저장한 뒤 형식을 꼭 확인하세요.\n" +
                    "[아니요] 고정 없이 열기\n[취소] 열지 않기",
                    Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
                return answer switch
                {
                    MessageBoxResult.Yes => NormalModeChoice.TryThisBuild,
                    MessageBoxResult.No => NormalModeChoice.OpenNormal,
                    _ => NormalModeChoice.Cancel,
                };
            });

        public bool ConfirmUnverifiedRunning(string reason) =>
            InvokeOnUi(() =>
                MessageBox.Show(
                    $"{reason}\n이 문서는 그 한글 창에서 열리므로 저장하면 HWPX(.hwpx)로 바뀔 수 있습니다.\n" +
                    "안전하게 쓰려면 [아니요]를 누르고 한글을 모두 닫은 뒤 문서를 다시 여세요.\n\n그래도 지금 열까요?",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
    }

    private async Task<int> RunTransparentAsync(string[] forwardedArgs)
    {
        // 경로 확인·상태 대기·ReJIT 확인이 길어지면 창 없이 수십 초가 지날 수 있다. 다시 더블클릭하지 않도록
        // 잠시 뒤에도 끝나지 않았을 때만 작은 진행 창을 보인다.
        var progress = new TransparentProgress(Dispatcher, TimeSpan.FromSeconds(2));
        TransparentResult result;
        try
        {
            progress.Resume();
            result = await TransparentRunner.RunAsync(
                forwardedArgs, AppDomain.CurrentDomain.BaseDirectory, new WpfTransparentInteraction(Dispatcher, progress));
        }
        finally
        {
            progress.Close();
        }
        if (result.NoticeMessage is not null)
        {
            MessageBox.Show(result.NoticeMessage, result.NoticeTitle ?? Title,
                MessageBoxButton.OK, result.ExitCode == 1 ? MessageBoxImage.Error : MessageBoxImage.Warning);
        }
        return result.ExitCode;
    }
}
