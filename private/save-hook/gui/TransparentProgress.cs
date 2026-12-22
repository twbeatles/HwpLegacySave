using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HwpSaveHook.Gui;

/// <summary>
/// 투명 실행(--open)이 오래 걸릴 때만 보이는 작은 진행 창. UI 스레드에서만 호출한다.
/// 확인 대화상자를 띄우는 동안에는 숨기고(Suspend), 답한 뒤 다시 지연을 두고 보인다(Resume).
/// </summary>
internal sealed class TransparentProgress
{
    private readonly DispatcherTimer _timer;
    private Window? _window;
    private bool _closed;

    public TransparentProgress(Dispatcher dispatcher, TimeSpan delay)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            if (!_closed) Show();
        };
    }

    /// <summary>지연 뒤에 진행 창을 보이도록 예약한다.</summary>
    public void Resume()
    {
        if (_closed) return;
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>예약을 취소하고 떠 있는 진행 창을 숨긴다.</summary>
    public void Suspend()
    {
        _timer.Stop();
        _window?.Hide();
    }

    public void Close()
    {
        _closed = true;
        _timer.Stop();
        _window?.Close();
        _window = null;
    }

    private void Show()
    {
        if (_window is not null)
        {
            _window.Show();
            return;
        }
        _window = new Window
        {
            Title = "한글 HWP 저장 런처",
            Width = 340,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.ToolWindow,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowActivated = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new TextBlock
                    {
                        Text = "한글을 여는 중입니다. 잠시만 기다려 주세요.",
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 10),
                    },
                    new ProgressBar { IsIndeterminate = true, Height = 6 },
                },
            },
        };
        Theme.Apply(_window);
        // 사용자가 창을 닫으면 다시 띄우지 않는다(닫힌 창은 Show할 수 없다).
        _window.Closed += (_, _) =>
        {
            _window = null;
            _closed = true;
        };
        _window.Show();
    }
}
