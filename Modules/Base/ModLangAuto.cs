using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Qingyao;

/// <summary>
/// 老页面里写死的中文（XAML 里的 Text、按钮 Content、输入框占位、窗口标题）不用逐处改成 ModLang.T：
/// 只要 <c>Languages/&lt;语言&gt;.json</c> 里有一条「简体中文原文 → 译文」，这里就会在每个文本属性变化时自动换掉。
/// 词条缺失就保持中文，不会把界面挖出空洞。
/// </summary>
public static class ModLangAuto
{
    private static bool _installed;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>((tb, _) =>
        {
            var text = tb.Text;
            var hit = Lookup(text);
            if (hit is null) return;
            tb.Text = hit;
        });

        TextBox.PlaceholderTextProperty.Changed.AddClassHandler<TextBox>((box, _) =>
        {
            if (box.PlaceholderText is not string text) return;
            var hit = Lookup(text);
            if (hit is null) return;
            box.PlaceholderText = hit;
        });

        ContentControl.ContentProperty.Changed.AddClassHandler<ContentControl>((control, _) =>
        {
            if (control.Content is not string text) return;
            var hit = Lookup(text);
            if (hit is null) return;
            control.Content = hit;
        });

        Window.TitleProperty.Changed.AddClassHandler<Window>((window, _) =>
        {
            var hit = Lookup(window.Title);
            if (hit is null) return;
            window.Title = hit;
        });

        // 文本是在构造里一次性赋好的，属性变化回调已经跑过一遍了：切语言后整棵树再刷一次。
        ModLang.Changed += () => Dispatcher.UIThread.Post(RefreshAll, DispatcherPriority.Background);
    }

    /// <summary>把已经显示出来的界面按当前语言重刷一遍（切语言后调用）。</summary>
    public static void RefreshAll()
    {
        if (ModLang.Code == ModLang.ZhHans) return;
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        foreach (var window in desktop.Windows) Refresh(window);
    }

    public static void Refresh(Avalonia.Visual? root)
    {
        if (root is null) return;
        foreach (var child in root.GetVisualChildren())
        {
            switch (child)
            {
                case TextBlock tb:
                {
                    var hit = Lookup(tb.Text);
                    if (hit is not null) tb.Text = hit;
                    break;
                }
                case TextBox box when box.PlaceholderText is string w:
                {
                    var hit = Lookup(w);
                    if (hit is not null) box.PlaceholderText = hit;
                    break;
                }
                case ContentControl control when control.Content is string c:
                {
                    var hit = Lookup(c);
                    if (hit is not null) control.Content = hit;
                    break;
                }
            }

            Refresh(child);
        }
    }

    /// <summary>取「简体中文原文」对应的译文；当前就是简体中文、或表里没有这条时返回 null（保持原样）。</summary>
    private static string? Lookup(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (ModLang.Code == ModLang.ZhHans) return null;
        var hit = ModLang.T(text);
        return hit == text ? null : hit;
    }
}
