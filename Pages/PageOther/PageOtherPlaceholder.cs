using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>尚未迁移的页面：明确写清楚状态，不装作已完成。</summary>
public sealed class PageOtherPlaceholder : UserControl
{
    public PageOtherPlaceholder(string title, string message)
    {
        Content = new StackPanel
        {
            Margin = new Thickness(18, 16, 18, 18),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = title, Classes = { "h2" } },
                new Border
                {
                    Classes = { "card" },
                    Child = new StackPanel
                    {
                        Spacing = 8,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = "迁移中",
                                FontWeight = FontWeight.SemiBold,
                                Foreground = Brushes.Gray,
                            },
                            new TextBlock { Text = message, Classes = { "body" }, TextWrapping = TextWrapping.Wrap },
                        },
                    },
                },
            },
        };
    }
}
