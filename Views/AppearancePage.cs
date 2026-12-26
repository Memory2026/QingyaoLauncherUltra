using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Qingyao.Core;

namespace Qingyao.Views;

/// <summary>外观页：主题切换（与 Python 版 appearance.theme 的 bright / mist / dark / blue 对应）。</summary>
public sealed class AppearancePage : UserControl, IRefreshablePage
{
    private sealed record ThemeCard(string Key, string Label, string Description, string Base, string Accent, string Line);

    private static readonly ThemeCard[] Cards =
    {
        new("bright", "明亮", "白底淡灰（默认）", "#FFFFFF", "#2B2F33", "#E6E6E6"),
        new("mist", "雾灰", "整体淡灰，长时间看不刺眼", "#F0F0F0", "#2B2F33", "#DFDFDF"),
        new("dark", "深色", "暗色界面，夜里护眼", "#171717", "#E8EAEC", "#2C2C2C"),
        new("blue", "灰蓝", "白底 + 灰蓝强调色", "#FFFFFF", "#5B7C99", "#E3E3E3"),
    };

    private readonly StackPanel _cardHost = new() { Orientation = Orientation.Horizontal, Spacing = 12 };
    private readonly Dictionary<string, Border> _cardBorders = new();
    private readonly TextBlock _hint = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    public AppearancePage()
    {
        Content = Build();
        Rebuild();
    }

    private Control Build()
    {
        var root = new StackPanel { Margin = new Thickness(18, 16, 18, 18), Spacing = 14 };

        root.Children.Add(new TextBlock { Text = "外观", Classes = { "h2" } });
        root.Children.Add(new TextBlock
        {
            Text = "主题会立即生效，并写进 config.json 的 appearance.theme。",
            Classes = { "dim" },
            TextWrapping = TextWrapping.Wrap,
        });

        var themeCard = new Border { Classes = { "card" } };
        var themeStack = new StackPanel { Spacing = 12 };
        themeStack.Children.Add(new TextBlock { Text = "主题", Classes = { "h2" } });
        themeStack.Children.Add(_cardHost);
        themeStack.Children.Add(_hint);
        themeCard.Child = themeStack;
        root.Children.Add(themeCard);

        var info = new Border { Classes = { "card" } };
        info.Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "还没迁移过来的外观项", Classes = { "h2" } },
                new TextBlock
                {
                    Classes = { "body" },
                    TextWrapping = TextWrapping.Wrap,
                    Text = "自定义背景图、背景模糊/遮罩、界面语言切换还在 Python 版里，这一版先把主题配色做完整。" +
                           "窗口尺寸会自动记住（写在 config.json 的 ui.window_width / window_height）。",
                },
            },
        };
        root.Children.Add(info);
        return root;
    }

    private void Rebuild()
    {
        _cardHost.Children.Clear();
        _cardBorders.Clear();

        foreach (var card in Cards)
        {
            var swatch = new Border
            {
                Height = 62,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.Parse(card.Base)),
                BorderBrush = new SolidColorBrush(Color.Parse(card.Line)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10),
                Child = new StackPanel
                {
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new Border
                        {
                            Height = 10, Width = 76, CornerRadius = new CornerRadius(3),
                            Background = new SolidColorBrush(Color.Parse(card.Accent)),
                            HorizontalAlignment = HorizontalAlignment.Left,
                        },
                        new Border
                        {
                            Height = 6, Width = 52, CornerRadius = new CornerRadius(3),
                            Background = new SolidColorBrush(Color.Parse(card.Line)),
                            HorizontalAlignment = HorizontalAlignment.Left,
                        },
                    },
                },
            };

            var content = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    swatch,
                    new TextBlock { Text = card.Label, FontSize = 14, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = card.Description, Classes = { "dim" }, TextWrapping = TextWrapping.Wrap },
                },
            };

            var border = new Border
            {
                Width = 186,
                Padding = new Thickness(10),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Child = content,
            };
            border.PointerPressed += (_, _) => Apply(card.Key);

            _cardBorders[card.Key] = border;
            _cardHost.Children.Add(border);
        }

        Highlight();
    }

    private void Highlight()
    {
        var current = ThemeManager.Current;
        foreach (var (key, border) in _cardBorders)
        {
            border.BorderBrush = key == current
                ? (IBrush?)Application.Current?.Resources["QaAccentBrush"] ?? Brushes.Black
                : Brushes.Transparent;
        }

        _hint.Text = $"当前主题：{Cards.FirstOrDefault(c => c.Key == current)?.Label ?? current}";
    }

    private void Apply(string key)
    {
        ThemeManager.Apply(key);
        var cfg = AppServices.Shared.Config;
        cfg.Theme = key;
        cfg.Save();
        Highlight();
    }

    public void OnShown() => Highlight();
}
