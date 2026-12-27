using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

namespace Qingyao;

/// <summary>用户在「安装模组前置确认」里选了什么。</summary>
public enum InstallConfirmChoice
{
    InstallWithDeps,
    BodyOnly,
    Cancel,
}

/// <summary>前置确认卡片里的一个前置（名字 + 来源 + 将下载的文件名）。</summary>
public sealed record InstallConfirmDep(string Title, string Source, string FileName);

/// <summary>
/// 照 PCL 的「安装模组前置确认」：主按钮装本体 + 必需前置，次按钮只下本体，
/// 第三个取消。卡片压在主窗里显示（不开独立窗口）。
/// </summary>
public partial class PageInstallConfirm : UserControl
{
    public event Action<InstallConfirmChoice>? Completed;

    private bool _closed;

    public PageInstallConfirm()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public void Setup(string modTitle, IReadOnlyList<InstallConfirmDep> deps)
    {
        var list = this.FindControl<StackPanel>("DepList")!;
        list.Children.Clear();

        foreach (var dep in deps)
        {
            var line = new StackPanel { Spacing = 1 };
            var head = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
            head.Children.Add(new TextBlock
            {
                Text = "· " + dep.Title,
                FontSize = 12.5,
                Foreground = Res("QaTextBrush"),
            });
            head.Children.Add(new TextBlock
            {
                Text = dep.Source,
                FontSize = 10.5,
                Classes = { "dim" },
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            });
            line.Children.Add(head);
            line.Children.Add(new TextBlock
            {
                Text = dep.FileName,
                FontSize = 11,
                Classes = { "dim" },
                Margin = new Avalonia.Thickness(12, 0, 0, 0),
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            });
            list.Children.Add(line);
        }

        this.FindControl<Button>("InstallAllButton")!.Click += (_, _) => Finish(InstallConfirmChoice.InstallWithDeps);
        this.FindControl<Button>("InstallBodyButton")!.Click += (_, _) => Finish(InstallConfirmChoice.BodyOnly);
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => Finish(InstallConfirmChoice.Cancel);
    }

    public void SetStatus(string text)
    {
        var block = this.FindControl<TextBlock>("StatusText");
        if (block is not null) block.Text = text;
    }

    private void Finish(InstallConfirmChoice choice)
    {
        if (_closed) return;
        _closed = true;
        Completed?.Invoke(choice);
    }

    private static IBrush? Res(string key) => Application.Current?.Resources[key] as IBrush;
}
