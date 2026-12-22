using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace HwpSaveHook.Gui;

/// <summary>모든 창이 함께 쓰는 모양: 고대비 색 전환, 글자 크기 배율, 아이콘, 화면 안에 창 유지, 화면 읽기 알림.</summary>
internal static class Theme
{
    private static bool _watching;

    /// <summary>창에 공통 글꼴·배경·아이콘과 Windows 글자 크기 배율을 적용한다. 내용(Content)을 넣은 뒤 부른다.</summary>
    public static void Apply(Window window, double? textScale = null)
    {
        WatchHighContrast();
        window.FontFamily = new FontFamily("Malgun Gothic");
        window.FontSize = 14;
        window.Language = System.Windows.Markup.XmlLanguage.GetLanguage("ko-KR");
        window.SetResourceReference(Window.BackgroundProperty, "Page");
        window.SetResourceReference(Window.ForegroundProperty, "Ink");
        window.Icon = AppIcon;

        double scale = textScale ?? TextScale;
        if (scale > 1 && window.Content is FrameworkElement content)
        {
            content.LayoutTransform = new ScaleTransform(scale, scale);
            double limit = SystemParameters.WorkArea.Width;
            window.MinWidth = Math.Min(window.MinWidth * scale, limit);
            if (!double.IsNaN(window.Width)) window.Width = Math.Min(window.Width * scale, limit);
            if (!double.IsNaN(window.Height)) window.Height = Math.Min(window.Height * scale, SystemParameters.WorkArea.Height);
        }
    }

    private static ImageSource? _appIcon;

    private static ImageSource AppIcon =>
        _appIcon ??= BitmapFrame.Create(new Uri("pack://application:,,,/HwpSaveHook;component/Assets/app.ico"));

    /// <summary>Windows 설정 &gt; 접근성 &gt; 텍스트 크기(100~225%). WPF는 이 값을 스스로 반영하지 않는다.</summary>
    private static double TextScale
    {
        get
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
                return key?.GetValue("TextScaleFactor") is int percent ? Math.Min(Math.Max(percent, 100), 225) / 100.0 : 1;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                return 1;
            }
        }
    }

    private static void WatchHighContrast()
    {
        if (_watching) return;
        _watching = true;
        if (SystemParameters.HighContrast) UseHighContrast(true);
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast))
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => UseHighContrast(SystemParameters.HighContrast)));
        };
    }

    /// <summary>고대비에서는 색 이름을 모두 사용자가 고른 시스템 색으로 덮고, 끄면 덮은 값을 지워 Theme.xaml로 돌아간다.</summary>
    internal static void UseHighContrast(bool enabled)
    {
        ResourceDictionary resources = Application.Current.Resources;
        foreach (KeyValuePair<string, Func<Color>> entry in HighContrastColors)
        {
            // 병합 사전 앞에 놓인 최상위 값이 우선한다. App.xaml은 Theme.xaml을 최상위로 쓰므로 원래 값을 기억해 둔다.
            if (!Originals.ContainsKey(entry.Key)) Originals[entry.Key] = resources[entry.Key];
            resources[entry.Key] = enabled ? new SolidColorBrush(entry.Value()) : Originals[entry.Key];
        }
    }

    /// <summary>이름을 잘못 적으면 DynamicResource는 조용히 색을 잃는다. 배포 EXE의 --smoke에서 빠진 이름을 찾는다.</summary>
    internal static void CheckResources()
    {
        foreach (string name in HighContrastColors.Keys)
            if (Application.Current.FindResource(name) is not Brush) throw new InvalidOperationException($"Theme brush missing: {name}");
        foreach (string kind in Enum.GetNames(typeof(HwpSaveHook.Launcher.Execution.StatusKind)))
        {
            _ = (Geometry)Application.Current.FindResource($"Mark{kind}");
            foreach (string part in new[] { "Fill", "Line", "Mark" }) _ = (Brush)Application.Current.FindResource($"Status{kind}{part}");
        }
        UseHighContrast(true);
        UseHighContrast(false);
        if (AppIcon.Width <= 0) throw new InvalidOperationException("The application icon is empty.");
    }

    private static readonly Dictionary<string, object> Originals = [];

    private static readonly Dictionary<string, Func<Color>> HighContrastColors = BuildHighContrastColors();

    private static Dictionary<string, Func<Color>> BuildHighContrastColors()
    {
        var map = new Dictionary<string, Func<Color>>();
        void Use(Func<Color> color, params string[] names)
        {
            foreach (string name in names) map[name] = color;
        }
        Use(() => SystemColors.WindowColor, "Page", "Surface", "Header", "Field", "DisabledSurface",
            "ControlHover", "ControlPressed",
            "StatusInfoFill", "StatusSuccessFill", "StatusWarningFill", "StatusErrorFill");
        Use(() => SystemColors.WindowTextColor, "Ink", "Muted", "Line", "LineStrong", "OnHeader", "OnHeaderMuted", "Warn",
            "StatusInfoLine", "StatusSuccessLine", "StatusWarningLine", "StatusErrorLine",
            "StatusInfoMark", "StatusSuccessMark", "StatusWarningMark", "StatusErrorMark");
        Use(() => SystemColors.HighlightColor, "Accent", "AccentHover", "AccentPressed", "AccentLine");
        Use(() => SystemColors.HighlightTextColor, "OnAccent");
        Use(() => SystemColors.GrayTextColor, "DisabledInk", "SwitchOff");
        return map;
    }

    /// <summary>
    /// 창이 있는 모니터의 작업 영역(그 모니터 배율의 WPF 단위). 창 핸들이 없으면 기본 모니터 값을 쓴다.
    /// </summary>
    private static Rect GetWorkArea(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || PresentationSource.FromVisual(window)?.CompositionTarget is not CompositionTarget target)
            return SystemParameters.WorkArea;
        System.Drawing.Rectangle area = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        return Rect.Transform(new Rect(area.X, area.Y, area.Width, area.Height), target.TransformFromDevice);
    }

    /// <summary>
    /// 높이가 내용에 맞춰 늘어나는 창이 화면 아래로 벗어나지 않게 한다. 안내문이 길어지거나 [바꾸기]를 펼치면
    /// 창은 아래로만 자라므로, 넘친 만큼 위로 올린다.
    /// </summary>
    public static void KeepInWorkArea(Window window)
    {
        void Limit() => window.MaxHeight = Math.Max(window.MinHeight, GetWorkArea(window).Height);
        window.SourceInitialized += (_, _) => Limit();
        window.DpiChanged += (_, _) => window.Dispatcher.BeginInvoke(new Action(Limit));
        window.SizeChanged += (_, e) =>
        {
            if (!e.HeightChanged || window.WindowState != WindowState.Normal) return;
            Rect area = GetWorkArea(window);
            Limit();
            if (window.Top + e.NewSize.Height > area.Bottom)
                window.Top = Math.Max(area.Top, area.Bottom - e.NewSize.Height);
        };
    }

    /// <summary>
    /// 바뀐 안내문을 화면 읽기 프로그램에 알린다. .NET Framework WPF는 LiveSetting만 지정해서는 알리지 않는다.
    /// </summary>
    public static void Announce(UIElement element)
    {
        if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        AutomationPeer? peer = UIElementAutomationPeer.FromElement(element) ?? UIElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
