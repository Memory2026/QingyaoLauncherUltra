using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;

namespace Qingyao;

/// <summary>
/// 设置 / 工具子页面的构件工厂：白卡 + 「标签 / 控件」两列行 + 滑块 + 折叠卡，
/// 版式照 PCL-CE 的设置页，颜色仍走启动器自己的中性黑白主题。
/// </summary>
public static class UiKit
{
    public static IBrush Res(string key, string fallback = "#1B1B1B")
    {
        if (Application.Current?.Resources.TryGetResource(key, null, out var value) == true && value is IBrush brush)
            return brush;
        return new SolidColorBrush(Color.Parse(fallback));
    }

    /// <summary>把控件属性绑到主题资源上：之后切主题 / 换主题色会立即跟着变，而不是停在创建时的颜色。</summary>
    public static void BindBrush(AvaloniaObject target, AvaloniaProperty property, string key)
    {
        target.Bind(property, new DynamicResourceExtension(key));
    }

    /// <summary>一整页的滚动容器（半透明表面，让全局自定义背景在卡片之间可见）。</summary>
    public static Control Page(params Control[] children)
    {
        var stack = new StackPanel
        {
            Margin = new Thickness(18, 16, 18, 26),
            Spacing = 12,
        };
        foreach (var child in children) stack.Children.Add(child);
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Res("QaPageGlassBrush", "#F7F7F7"),
            Content = stack,
        };
        BindBrush(scroll, ScrollViewer.BackgroundProperty, "QaPageGlassBrush");
        return scroll;
    }

    public static Border Card(string title, params Control[] children)
    {
        var stack = new StackPanel { Spacing = 10 };
        if (title.Length > 0)
            stack.Children.Add(new TextBlock { Text = title, Classes = { "h2" }, Margin = new Thickness(0, 0, 0, 2) });
        foreach (var child in children) stack.Children.Add(child);
        return new Border
        {
            Classes = { "card" },
            Padding = new Thickness(16, 14, 16, 15),
            Child = stack,
        };
    }

    public static Control Row(string label, string value) =>
        Row(label, new TextBlock
        {
            Text = value,
            Classes = { "body" },
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        });

    public static Control Row(string label, Control value)
    {
        // wave 风格输入框自带浮动标签：行里的文字标签并进输入框，提示文案（原来的 PlaceholderText）
        // 挪到 ToolTip，输入框仍占满整行；旁边带按钮的 Grid 只把按钮垂直居中。
        if (!string.IsNullOrWhiteSpace(label))
        {
            var boxes = new List<TextBox>();
            CollectTextBoxes(value, boxes);
            if (boxes.Count == 1)
            {
                ApplyWaveLabel(boxes[0], label);
                CenterRowButtons(value);
                return value;
            }
        }

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("150,*"),
        };
        // 右侧是 34 高的输入框 / 下拉 / 按钮时，标签要跟着控件里的正文中线走；
        // 右侧是多行文本时，标签对首行。以前统一 3px，对着输入框看就是「标签比文字高半行」的错位。
        var offset = 1.5;
        if (value is Avalonia.Controls.TextBox or Avalonia.Controls.ComboBox
            or Avalonia.Controls.Button or Avalonia.Controls.Slider)
            offset = 8.5;
        else if (value is Avalonia.Controls.CheckBox)
            offset = 4;
        var lb = new TextBlock
        {
            Text = label,
            Classes = { "dim" },
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, offset, 10, 2),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetColumn(lb, 0);
        Grid.SetColumn(value, 1);
        grid.Children.Add(lb);
        grid.Children.Add(value);
        return grid;
    }

    private static void CollectTextBoxes(Control root, List<TextBox> found)
    {
        switch (root)
        {
            case TextBox box:
                found.Add(box);
                break;
            case Panel panel:
                foreach (var child in panel.Children) CollectTextBoxes(child, found);
                break;
            case Border { Child: Control borderChild }:
                CollectTextBoxes(borderChild, found);
                break;
            case ContentControl { Content: Control content }:
                CollectTextBoxes(content, found);
                break;
            case Decorator { Child: Control decoratorChild }:
                CollectTextBoxes(decoratorChild, found);
                break;
        }
    }

    private static void ApplyWaveLabel(TextBox box, string label)
    {
        var hint = box.PlaceholderText;
        if (!string.IsNullOrWhiteSpace(hint) && hint != label && ToolTip.GetTip(box) is null)
            ToolTip.SetTip(box, hint);
        box.PlaceholderText = label;
    }

    private static void CenterRowButtons(Control root)
    {
        switch (root)
        {
            case Button { Height: > 0 } button:
                button.VerticalAlignment = VerticalAlignment.Center;
                break;
            case Panel panel:
                foreach (var child in panel.Children) CenterRowButtons(child);
                break;
            case Border { Child: Control borderChild }:
                CenterRowButtons(borderChild);
                break;
            case ContentControl { Content: Control content }:
                CenterRowButtons(content);
                break;
            case Decorator { Child: Control decoratorChild }:
                CenterRowButtons(decoratorChild);
                break;
        }
    }

    public static Control Field(string label, string value, string placeholder, Action<string> changed)
    {
        var box = new TextBox
        {
            Text = value,
            PlaceholderText = label,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (!string.IsNullOrWhiteSpace(placeholder)) ToolTip.SetTip(box, placeholder);
        box.TextChanged += (_, _) => changed(box.Text ?? "");
        return box;
    }

    public static Control Multiline(string label, string value, string placeholder, Action<string> changed, double height = 92)
    {
        var box = new TextBox
        {
            Text = value,
            PlaceholderText = label,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = Math.Max(height, 86),
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        if (!string.IsNullOrWhiteSpace(placeholder)) ToolTip.SetTip(box, placeholder);
        box.TextChanged += (_, _) => changed(box.Text ?? "");
        return box;
    }

    public static Control Pick(string label, IReadOnlyList<string> items, int index, Action<int> changed,
        double width = 230)
    {
        var combo = new ComboBox
        {
            ItemsSource = items,
            SelectedIndex = index,
            Width = width,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0) changed(combo.SelectedIndex);
        };
        return Row(label, combo);
    }

    /// <summary>一组单选（外观模式那种横排按钮）。</summary>
    public static Control Segmented(string label, IReadOnlyList<string> items, int index, Action<int> changed)
    {
        var host = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var buttons = new List<Button>();
        var current = index;
        var hooked = false;
        void OnTheme(string _) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Highlight(buttons, current));
        host.AttachedToVisualTree += (_, _) =>
        {
            if (hooked) return;
            hooked = true;
            ModTheme.ThemeChanged += OnTheme;
        };
        host.DetachedFromVisualTree += (_, _) =>
        {
            if (!hooked) return;
            hooked = false;
            ModTheme.ThemeChanged -= OnTheme;
        };

        for (var i = 0; i < items.Count; i++)
        {
            var id = i;
            var btn = new Button
            {
                Content = items[i],
                Theme = (ControlTheme?)Application.Current?.FindResource("QaButton"),
                Height = 30,
                Padding = new Thickness(13, 0, 13, 0),
                FontSize = 12.5,
            };
            btn.Click += (_, _) =>
            {
                current = id;
                changed(id);
                Highlight(buttons, id);
            };
            buttons.Add(btn);
            host.Children.Add(btn);
        }
        Highlight(buttons, index);
        return Row(label, host);
    }

    private static void Highlight(List<Button> buttons, int index)
    {
        for (var i = 0; i < buttons.Count; i++)
        {
            var on = i == index;
            buttons[i].Background = on ? Res("QaAccentBrush", "#2B2F33") : Res("QaSurfaceBrush", "#FFFFFF");
            buttons[i].Foreground = on ? Res("QaOnAccentBrush", "#FFFFFF") : Res("QaTextDimBrush", "#3D3D3D");
            buttons[i].BorderBrush = on ? Res("QaAccentBrush", "#2B2F33") : Res("QaLineStrongBrush", "#D2D2D2");
        }
    }

    public static Control Slider(string label, double min, double max, double value,
        Func<double, string> format, Action<double> changed)
    {
        var text = new TextBlock
        {
            Text = format(value),
            Classes = { "body" },
            Width = 150,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = Math.Clamp(value, min, max),
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var guard = true;
        slider.ValueChanged += (_, e) =>
        {
            text.Text = format(e.NewValue);
            if (guard) return;
            changed(e.NewValue);
        };
        guard = false;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(text, 1);
        text.Margin = new Thickness(12, 0, 0, 0);
        grid.Children.Add(slider);
        grid.Children.Add(text);
        return Row(label, grid);
    }

    public static Control Toggle(string text, bool value, Action<bool> changed, string? note = null)
    {
        var box = new CheckBox { Content = text, IsChecked = value, FontSize = 13 };
        box.IsCheckedChanged += (_, _) => changed(box.IsChecked == true);
        if (note is null) return box;
        return new StackPanel
        {
            Spacing = 2,
            Children =
            {
                box,
                new TextBlock
                {
                    Text = note, Classes = { "dim" },
                    Margin = new Thickness(24, 0, 0, 0), TextWrapping = TextWrapping.Wrap,
                },
            },
        };
    }

    public static TextBlock Note(string text, bool warn = false) => new()
    {
        Text = text,
        Classes = { "dim" },
        TextWrapping = TextWrapping.Wrap,
        Foreground = warn ? Res("QaErrorBrush", "#A33A2E") : Res("QaMutedBrush", "#6B7280"),
    };

    public static Button Button(string text, Action onClick, bool primary = false, double width = double.NaN)
    {
        var btn = new Button
        {
            Content = text,
            Theme = (ControlTheme?)Application.Current?.FindResource(primary ? "QaPrimaryButton" : "QaButton"),
            FontSize = 12.5,
            Height = 34,
        };
        if (!double.IsNaN(width)) btn.Width = width;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static Control Buttons(params Control[] items)
    {
        var host = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        foreach (var item in items) host.Children.Add(item);
        return host;
    }

    public static Control Hint(string text)
    {
        var box = new Border
        {
            Background = Res("QaSurface2Brush", "#F5F5F5"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 8, 11, 8),
            Child = new TextBlock { Text = text, Classes = { "dim" }, TextWrapping = TextWrapping.Wrap },
        };
        BindBrush(box, Avalonia.Controls.Border.BackgroundProperty, "QaSurface2Brush");
        return box;
    }

    /// <summary>可折叠卡片：标题行 + 右侧箭头，点整行展开 / 收起（高度、透明度、箭头一起做缓动）。</summary>
    public static Control Fold(string title, Control body, bool expanded = false)
    {
        var open = expanded;

        var glyph = QaIcon.Make("chevron", 13, Res("QaMutedBrush", "#6B7280"), 1.8);
        glyph.RenderTransformOrigin = RelativePoint.Center;
        var spin = new RotateTransform(expanded ? 180 : 0)
        {
            Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = RotateTransform.AngleProperty,
                    Duration = TimeSpan.FromMilliseconds(260),
                    Easing = new CubicEaseInOut(),
                },
            },
        };
        glyph.RenderTransform = spin;

        var content = new Border
        {
            ClipToBounds = true,
            Child = body,
            Height = expanded ? double.NaN : 0,
            Opacity = expanded ? 1 : 0,
            Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = Layoutable.HeightProperty,
                    Duration = TimeSpan.FromMilliseconds(280),
                    Easing = new QuinticEaseInOut(),
                },
                new DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(170),
                    Easing = new CubicEaseOut(),
                },
            },
        };

        var titleText = new TextBlock
        {
            Text = title, Classes = { "h2" }, VerticalAlignment = VerticalAlignment.Center,
        };
        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(glyph, 1);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        headerGrid.Children.Add(titleText);
        headerGrid.Children.Add(glyph);

        var header = new Border
        {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(0, 1, 0, 1),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Child = headerGrid,
            Transitions = new Transitions
            {
                new BrushTransition { Property = Avalonia.Controls.Border.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(150) },
            },
        };
        header.PointerEntered += (_, _) => header.Background = Res("QaHoverBrush", "#F0F0F0");
        header.PointerExited += (_, _) => header.Background = Brushes.Transparent;

        var root = new Border
        {
            Classes = { "card" },
            Padding = new Thickness(16, 13, 16, 14),
            Child = new StackPanel { Spacing = 2, Children = { header, content } },
        };

        // 展开时要拿到像素高度才能做过渡：直接量一遍正文的自然高度。
        double NaturalHeight()
        {
            var width = content.Bounds.Width;
            if (width <= 1) width = Math.Max(0, root.Bounds.Width - 32);
            if (width <= 1) return 0;
            body.Measure(new Size(width, double.PositiveInfinity));
            return body.DesiredSize.Height;
        }

        // 窗口拉伸 / 换行导致正文高度变化时，把固定高度悄悄跟上，别让内容被裁。
        root.LayoutUpdated += (_, _) =>
        {
            if (!open) return;
            var h = Math.Round(NaturalHeight(), 1);
            if (h <= 0 || Math.Abs(content.Height - h) < 0.5) return;
            var keep = content.Transitions;
            content.Transitions = null;
            content.Height = h;
            content.Transitions = keep;
        };

        header.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            open = !open;
            spin.Angle = open ? 180 : 0;
            if (open)
            {
                var h = Math.Round(NaturalHeight(), 1);
                content.Height = 0;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    content.Opacity = 1;
                    content.Height = h > 0 ? h : double.NaN;
                }, Avalonia.Threading.DispatcherPriority.Render);
            }
            else
            {
                var h = Math.Round(content.Bounds.Height, 1);
                if (h > 1) content.Height = h;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    content.Opacity = 0;
                    content.Height = 0;
                }, Avalonia.Threading.DispatcherPriority.Render);
            }
        };

        return root;
    }
}
