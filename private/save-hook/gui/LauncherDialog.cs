using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using HwpSaveHook.Launcher.Execution;

namespace HwpSaveHook.Gui;

/// <summary>
/// 버튼에 실제 동작을 적는 확인 창. [예]/[아니요]가 무엇을 뜻하는지 본문에서 찾아 읽지 않게 한다.
/// 닫기(X)와 Esc는 항상 마지막 버튼(취소)과 같다.
/// </summary>
internal sealed class LauncherDialog : Window
{
    private int _choice;

    /// <param name="buttons">동작 순서대로. 마지막이 취소다.</param>
    /// <param name="defaultButton">Enter로 눌리고 처음 초점을 받는 버튼. 위험한 동작이면 취소를 준다.</param>
    internal LauncherDialog(string heading, string body, StatusKind kind, IReadOnlyList<string> buttons, int defaultButton)
    {
        _choice = buttons.Count - 1;
        Title = "한글 HWP 저장 런처";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var mark = new StatusMark { Kind = kind, Margin = new Thickness(0, 3, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(mark, Dock.Left);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = heading, FontSize = 16, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(0, 8, 0, 0) });
        // 본문이 길거나 화면이 작아도 버튼은 항상 보이게 본문만 스크롤한다.
        var message = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
            Content = new DockPanel { Margin = new Thickness(22, 20, 22, 20), Children = { mark, text } },
        };

        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14, 12, 22, 14) };
        for (int index = 0; index < buttons.Count; index++)
        {
            int choice = index;
            var button = new Button
            {
                Content = buttons[index],
                MinWidth = 88,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = index == defaultButton,
                IsCancel = index == buttons.Count - 1,
            };
            button.SetResourceReference(StyleProperty, index == defaultButton ? "PrimaryButton" : "LauncherButton");
            button.Click += (_, _) => { _choice = choice; DialogResult = true; };
            row.Children.Add(button);
            if (index == defaultButton) Loaded += (_, _) => button.Focus();
        }
        var footer = new Border { Child = row, BorderThickness = new Thickness(0, 1, 0, 0) };
        footer.SetResourceReference(Border.BorderBrushProperty, "Line");
        footer.SetResourceReference(Border.BackgroundProperty, "Page");
        DockPanel.SetDock(footer, Dock.Bottom);

        var layout = new DockPanel { Children = { footer, message } };
        Content = layout;
        // 화면 읽기 프로그램이 창을 열자마자 버튼 이름만이 아니라 질문까지 읽게 한다.
        AutomationProperties.SetName(this, heading);
        AutomationProperties.SetHelpText(this, body);
        Theme.Apply(this);
        SetResourceReference(BackgroundProperty, "Surface");
        Theme.KeepInWorkArea(this);
    }

    /// <summary>누른 버튼의 순번. <paramref name="owner"/>가 없으면(문서 더블클릭) 작업 표시줄에 보이고 앞으로 나온다.</summary>
    public static int Ask(Window? owner, string heading, string body, StatusKind kind, string[] buttons, int defaultButton = 0)
    {
        var dialog = new LauncherDialog(heading, body, kind, buttons, defaultButton);
        if (owner is { IsVisible: true })
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dialog.ShowInTaskbar = false;
        }
        else
        {
            dialog.ContentRendered += (_, _) => dialog.Activate();
        }
        dialog.ShowDialog();
        return dialog._choice;
    }

    public static bool Confirm(Window? owner, string heading, string body, StatusKind kind, string action, bool cancelIsDefault = false) =>
        Ask(owner, heading, body, kind, [action, "취소"], cancelIsDefault ? 1 : 0) == 0;

    public static void Notify(Window? owner, string heading, string body, StatusKind kind) =>
        Ask(owner, heading, body, kind, ["확인"]);
}
