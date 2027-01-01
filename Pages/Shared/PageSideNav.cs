using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

public sealed record SideNavItem(string Key, string Label, string Icon);

public sealed record SideNavGroup(string? Title, params SideNavItem[] Items);

/// <summary>
/// 设置 / 工具页共用的左侧二级导航：分组小标题 + 图标文字条目，
/// 选中项左侧一根 3px 竖条、底色变浅、文字加粗（PCL-CE 的层级，配色用启动器自己的黑白）。
/// </summary>
public sealed class PageSideNav : UserControl
{
    private sealed class Entry
    {
        public required SideNavItem Item { get; init; }
        public required Border Root { get; init; }
        public required Border Bar { get; init; }
        public required TextBlock Label { get; init; }
        public required Viewbox Icon { get; init; }
    }

    private readonly List<Entry> _entries = new();
    private readonly List<Control> _groupTitles = new();
    private string _current = "";

    public event Action<string>? Selected;

    public string Current => _current;

    public PageSideNav(IEnumerable<SideNavGroup> groups, string initial)
    {
        var host = new StackPanel { Spacing = 0, Margin = new Thickness(0, 6, 0, 14) };
        foreach (var group in groups)
        {
            if (group.Title is { Length: > 0 } title)
            {
                var tb = new TextBlock
                {
                    Text = title,
                    FontSize = 11,
                    Margin = new Thickness(15, 12, 6, 5),
                    Foreground = Res("QaMutedBrush", "#6B7280"),
                };
                _groupTitles.Add(tb);
                host.Children.Add(tb);
            }

            foreach (var item in group.Items)
                host.Children.Add(BuildEntry(item));
        }

        var root = new Border
        {
            Background = Res("QaPageGlassBrush", "#FFFFFF"),
            BorderBrush = Res("QaLineBrush", "#E6E6E6"),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = host,
            },
        };
        UiKit.BindBrush(root, Border.BackgroundProperty, "QaPageGlassBrush");
        UiKit.BindBrush(root, Border.BorderBrushProperty, "QaLineBrush");
        Content = root;

        AttachedToVisualTree += (_, _) =>
        {
            if (_themeHooked) return;
            _themeHooked = true;
            ModTheme.ThemeChanged += OnThemeChanged;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (!_themeHooked) return;
            _themeHooked = false;
            ModTheme.ThemeChanged -= OnThemeChanged;
        };

        Select(initial, notify: false);
    }

    private bool _themeHooked;

    private void OnThemeChanged(string _)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Select(_current, notify: false));
    }

    private Control BuildEntry(SideNavItem item)
    {
        var bar = new Border
        {
            Width = 3,
            Height = 15,
            CornerRadius = new CornerRadius(2),
            Background = Res("QaAccentBrush", "#2B2F33"),
            Opacity = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 0),
        };

        var icon = QaIcon.Make(item.Icon, 16, Res("QaMutedBrush", "#6B7280"), 1.55);

        var label = new TextBlock
        {
            Text = item.Label,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res("QaTextDimBrush", "#3D3D3D"),
        };

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            Children = { icon, label },
        };

        var root = new Border
        {
            Height = 33,
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(7, 1, 7, 1),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Children =
                {
                    bar,
                    WithColumn(row, 1),
                },
            },
        };

        root.PointerEntered += (_, _) =>
        {
            if (item.Key != _current) root.Background = Res("QaSurface2Brush", "#F5F5F5");
        };
        root.PointerExited += (_, _) =>
        {
            if (item.Key != _current) root.Background = Brushes.Transparent;
        };
        root.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(root).Properties.IsLeftButtonPressed)
                Select(item.Key);
        };

        _entries.Add(new Entry { Item = item, Root = root, Bar = bar, Label = label, Icon = icon });
        return root;
    }

    private static Control WithColumn(Control child, int column)
    {
        Grid.SetColumn(child, column);
        return child;
    }

    public void Select(string key, bool notify = true)
    {
        _current = key;
        foreach (var entry in _entries)
        {
            var on = entry.Item.Key == key;
            entry.Root.Background = on ? Res("QaSurface2Brush", "#F5F5F5") : Brushes.Transparent;
            entry.Bar.Opacity = on ? 1 : 0;
            entry.Label.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            entry.Label.Foreground = Res(on ? "QaTextBrush" : "QaTextDimBrush", on ? "#1B1B1B" : "#3D3D3D");
            if (entry.Icon.Child is Canvas canvas && canvas.Children.Count > 0 && canvas.Children[0] is Avalonia.Controls.Shapes.Path path)
                path.Stroke = Res(on ? "QaTextBrush" : "QaMutedBrush", on ? "#1B1B1B" : "#6B7280");
        }

        foreach (var title in _groupTitles)
        {
            if (title is TextBlock block) block.Foreground = Res("QaMutedBrush", "#6B7280");
        }

        if (notify) Selected?.Invoke(key);
    }

    private static IBrush Res(string key, string fallback)
    {
        if (Application.Current?.Resources.TryGetResource(key, null, out var value) == true && value is IBrush brush)
            return brush;
        return new SolidColorBrush(Color.Parse(fallback));
    }
}
