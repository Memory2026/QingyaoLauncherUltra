// From Uiverse.io by AbanoubMagdy1 - https://uiverse.io/AbanoubMagdy1/afraid-yak-99
// MIT License, Copyright (c) AbanoubMagdy1 (Abanoub Magdy)
//
// Avalonia 适配版「wave-group」输入框：浮动逐字标签 + 聚焦时的中心向两侧展开的 2px 下划线。
// 用法：在 QaTextBox 模板里放 QaWaveLabel / QaWaveBar（见 Resources/Theme.axaml），
// 两个控件会自己找到模板所属的 TextBox 并监听焦点与文本变化，无需修改现有 TextBox 代码。

using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Qingyao.Controls;

/// <summary>
/// 逐字符浮动的标签。外观 / 动画参数照搬 Uiverse 原版：
/// 静止时 18px #999，位置 top 10px left 5px；聚焦或已有内容时 translateY(-20px)、14px、#5264AE，
/// 每个字符 transition 0.2s ease，延迟 index * 0.05s。
/// </summary>
public sealed class QaWaveLabel : StackPanel
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<QaWaveLabel, string?>(nameof(Text));

    // 模板顶部留出 14px 给上浮后的标签；静止位置 = 14 + CSS top:10px，上浮后 = 静止 - 20px。
    private const double RestTop = 24;
    private const double RaisedTop = 4;
    private const double CharHeight = 26;
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(0.2);
    private static readonly Color RestColor = Color.Parse("#999999");
    private static readonly Color ActiveColor = Color.Parse("#5264AE");
    private static readonly Easing CssEase = new SplineEasing(0.25, 0.1, 0.25, 1);

    private TextBox? _box;
    private bool _raised;
    private string? _rendered;

    public QaWaveLabel()
    {
        Orientation = Avalonia.Layout.Orientation.Horizontal;
        IsHitTestVisible = false;
        Margin = new Thickness(5, 0, 0, 0);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty) Rebuild(force: true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!AttachBox()) Dispatcher.UIThread.Post(() => AttachBox());
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachBox();
        base.OnDetachedFromVisualTree(e);
    }

    private bool AttachBox()
    {
        var box = TemplatedParent as TextBox ?? this.FindAncestorOfType<TextBox>();
        if (box is null) return false;
        if (ReferenceEquals(box, _box))
        {
            SyncState(immediate: true);
            return true;
        }
        DetachBox();
        _box = box;
        _box.TextChanged += OnBoxChanged;
        _box.GotFocus += OnBoxFocusChanged;
        _box.LostFocus += OnBoxFocusChanged;
        SyncState(immediate: true);
        return true;
    }

    private void DetachBox()
    {
        if (_box is null) return;
        _box.TextChanged -= OnBoxChanged;
        _box.GotFocus -= OnBoxFocusChanged;
        _box.LostFocus -= OnBoxFocusChanged;
        _box = null;
    }

    private void OnBoxChanged(object? sender, EventArgs e) => SyncState(immediate: false);

    private void OnBoxFocusChanged(object? sender, RoutedEventArgs e) => SyncState(immediate: false);

    private void SyncState(bool immediate)
    {
        if (_box is null) return;
        var target = _box.IsFocused || !string.IsNullOrEmpty(_box.Text);
        if (!immediate && target == _raised) return;
        _raised = target;
        if (immediate)
        {
            Rebuild(force: true);
            return;
        }
        foreach (var child in Children)
        {
            if (child is not TextBlock glyph) continue;
            glyph.FontSize = _raised ? 11 : 13;
            glyph.Foreground = new SolidColorBrush(_raised ? ActiveColor : RestColor);
            glyph.Margin = new Thickness(0, _raised ? RaisedTop : RestTop, 0, 0);
        }
    }

    private void Rebuild(bool force = false)
    {
        var text = Text ?? "";
        if (!force && text == _rendered) return;
        _rendered = text;
        Children.Clear();
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            var glyph = new TextBlock
            {
                Text = ch == ' ' ? "\u00A0" : ch.ToString(),
                Height = CharHeight,
                FontSize = _raised ? 11 : 13,
                Foreground = new SolidColorBrush(_raised ? ActiveColor : RestColor),
                Margin = new Thickness(0, _raised ? RaisedTop : RestTop, 0, 0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            };
            var delay = TimeSpan.FromSeconds(0.05 * i);
            glyph.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = TextBlock.FontSizeProperty, Duration = Duration, Delay = delay, Easing = CssEase,
                },
                new BrushTransition
                {
                    Property = TextBlock.ForegroundProperty, Duration = Duration, Delay = delay, Easing = CssEase,
                },
                new ThicknessTransition
                {
                    Property = TextBlock.MarginProperty, Duration = Duration, Delay = delay, Easing = CssEase,
                },
            };
            Children.Add(glyph);
        }
    }
}

/// <summary>
/// 聚焦时的 2px 中心向两侧展开下划线（对应原版 .bar:before / .bar:after：width 0 → 50%，0.2s ease）。
/// 起点在输入框水平中线，两侧各画一半。
/// </summary>
public sealed class QaWaveBar : Control
{
    public static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<QaWaveBar, double>(nameof(Progress));

    private static readonly IBrush ActiveBrush = new SolidColorBrush(Color.Parse("#5264AE"));
    private TextBox? _box;

    public QaWaveBar()
    {
        IsHitTestVisible = false;
        Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = ProgressProperty,
                Duration = TimeSpan.FromSeconds(0.2),
                Easing = new SplineEasing(0.25, 0.1, 0.25, 1),
            },
        };
    }

    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!AttachBox()) Dispatcher.UIThread.Post(() => AttachBox());
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachBox();
        base.OnDetachedFromVisualTree(e);
    }

    private bool AttachBox()
    {
        var box = TemplatedParent as TextBox ?? this.FindAncestorOfType<TextBox>();
        if (box is null) return false;
        if (ReferenceEquals(box, _box))
        {
            Progress = box.IsFocused ? 1 : 0;
            return true;
        }
        DetachBox();
        _box = box;
        _box.GotFocus += OnFocusChanged;
        _box.LostFocus += OnFocusChanged;
        Progress = _box.IsFocused ? 1 : 0;
        InvalidateVisual();
        return true;
    }

    private void DetachBox()
    {
        if (_box is null) return;
        _box.GotFocus -= OnFocusChanged;
        _box.LostFocus -= OnFocusChanged;
        _box = null;
    }

    private void OnFocusChanged(object? sender, RoutedEventArgs e)
    {
        if (_box is null) return;
        Progress = _box.IsFocused ? 1 : 0;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ProgressProperty) InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var width = Bounds.Width;
        var height = Bounds.Height;
        var p = Math.Clamp(Progress, 0, 1);
        if (width <= 0 || height <= 0 || p <= 0) return;
        var half = width * 0.5 * p;
        var center = width * 0.5;
        context.FillRectangle(ActiveBrush, new Rect(center - half, 0, half, height));
        context.FillRectangle(ActiveBrush, new Rect(center, 0, half, height));
    }
}
