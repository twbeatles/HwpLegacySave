using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace HwpSaveHook.Gui;

internal sealed class InstallationChoiceWindow : Window
{
    private readonly ListBox _paths;
    public string? SelectedPath { get; private set; }

    public InstallationChoiceWindow(IReadOnlyList<string> paths)
    {
        Title = "사용할 한글 선택";
        Width = 600;
        MinWidth = 480;
        Height = 360;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;

        var layout = new DockPanel { Margin = new Thickness(22, 18, 22, 18) };
        var heading = new TextBlock { Text = "어느 한글을 쓸까요?", FontSize = 16, FontWeight = FontWeights.Bold };
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);
        var help = new TextBlock
        {
            Text = "한글이 여러 개 설치되어 있습니다. 고른 한글은 바탕화면 아이콘과 문서 더블클릭에도 사용합니다.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 12)
        };
        help.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        DockPanel.SetDock(help, Dock.Top);
        layout.Children.Add(help);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        Button Add(string content, string style)
        {
            var button = new Button { Content = content, MinWidth = 88, Margin = new Thickness(8, 14, 0, 0) };
            button.SetResourceReference(StyleProperty, style);
            buttons.Children.Add(button);
            return button;
        }
        Button confirm = Add("이 한글 사용", "PrimaryButton");
        confirm.IsEnabled = false;
        confirm.IsDefault = true;
        Button automatic = Add("자동 선택", "LauncherButton");
        automatic.ToolTip = "HWP 저장 고정을 적용할 수 있는 한글을 자동으로 고릅니다.";
        Add("취소", "LauncherButton").IsCancel = true;

        _paths = new ListBox { ItemsSource = paths, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        _paths.SetResourceReference(ItemsControl.ItemTemplateProperty, "InstallationItem");
        _paths.SetResourceReference(BorderBrushProperty, "LineStrong");
        _paths.SetResourceReference(BackgroundProperty, "Surface");
        _paths.SetResourceReference(ForegroundProperty, "Ink");
        AutomationProperties.SetName(_paths, "설치된 한글");
        ScrollViewer.SetHorizontalScrollBarVisibility(_paths, ScrollBarVisibility.Disabled);
        _paths.SelectionChanged += (_, _) => confirm.IsEnabled = _paths.SelectedItem is string;
        void Accept()
        {
            if (_paths.SelectedItem is not string path) return;
            SelectedPath = path;
            DialogResult = true;
        }
        confirm.Click += (_, _) => Accept();
        _paths.MouseDoubleClick += (_, e) =>
        {
            // 빈 곳이나 스크롤 막대를 두 번 누른 것은 선택이 아니다.
            if (e.ChangedButton == MouseButton.Left && e.OriginalSource is FrameworkElement { DataContext: string }) Accept();
        };
        automatic.Click += (_, _) => DialogResult = true;
        layout.Children.Add(_paths);
        Content = layout;
        Theme.Apply(this);
        Loaded += (_, _) =>
        {
            Activate();
            _paths.Focus();
        };
    }
}
