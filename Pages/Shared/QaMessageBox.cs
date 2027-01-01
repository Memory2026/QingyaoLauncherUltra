using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Qingyao;

/// <summary>
/// 照 PCL CE 的 MsgBox 做的内置消息框：压在窗口里的白卡，标题带主题色 + 细分割线，
/// 正文一段话，右下角一个「确定」。不开独立窗口，走主窗口的 ModalLayer。
/// </summary>
public sealed class QaMessageBox : UserControl, IBuiltinModal
{
    private readonly Action? _onClose;

    public QaMessageBox(string title, string body, Color accent, string? okText = null, Action? onClose = null)
    {
        _onClose = onClose;

        var accentBrush = new SolidColorBrush(accent);
        var divider = new SolidColorBrush(Color.FromArgb(56, accent.R, accent.G, accent.B));

        var ok = new Button
        {
            Content = string.IsNullOrWhiteSpace(okText) ? ModLang.T("msg.ok") : okText,
            MinWidth = 76,
            Height = 30,
            Padding = new Thickness(14, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderBrush = new SolidColorBrush(Color.Parse("#D2D2D2")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.Parse("#1B1B1B")),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ok.Click += (_, _) => Close(true);

        var head = new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = accentBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 9),
        };

        var rule = new Border
        {
            Height = 1,
            Background = divider,
            Margin = new Thickness(0, 0, 0, 11),
        };

        var text = new TextBlock
        {
            Text = body,
            FontSize = 13.5,
            LineHeight = 22,
            Foreground = new SolidColorBrush(Color.Parse("#3D3D3D")),
            TextWrapping = TextWrapping.Wrap,
        };

        var foot = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { ok },
        };

        var card = new Border
        {
            Width = 480,
            Background = new SolidColorBrush(Color.Parse("#FFFFFF")),
            BorderBrush = new SolidColorBrush(Color.Parse("#E6E6E6")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(22, 18, 22, 16),
            BoxShadow = BoxShadows.Parse("0 12 32 0 #26000000"),
            Child = new StackPanel { Children = { head, rule, text, foot } },
        };

        Content = card;
        Focusable = true;

        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space)
            {
                Close(true);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                // Esc 只关掉消息框，不触发确认动作（删除类回调不会误执行）
                Close(false);
                e.Handled = true;
            }
        };
    }

    public void Cancel() => Close(false);

    private void Close(bool confirmed)
    {
        Owner?.CloseBuiltinModal();
        if (confirmed) _onClose?.Invoke();
    }

    private static WinMain? Owner =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow as WinMain
            : null;

    /// <summary>弹一条消息。拿不到主窗口时静默失败，不抛异常打断调用方。</summary>
    public static void Show(string title, string body, Color accent, string? okText = null, Action? onClose = null)
    {
        var owner = Owner;
        if (owner is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            owner.ShowBuiltinModal(new QaMessageBox(title, body, accent, okText, onClose));
        });
    }

    // PCL 的几个固定配色，用的时候直接引
    public static readonly Color AccentPink = Color.Parse("#D8618B");
    public static readonly Color AccentBlue = Color.Parse("#2F6FD0");
    public static readonly Color AccentGreen = Color.Parse("#2E7D55");
    public static readonly Color AccentRed = Color.Parse("#C0392B");
    public static readonly Color AccentOrange = Color.Parse("#C2703A");
}
