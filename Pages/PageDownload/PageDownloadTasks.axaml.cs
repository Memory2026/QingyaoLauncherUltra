using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Threading;
using Path = Avalonia.Controls.Shapes.Path;

namespace Qingyao;

/// <summary>
/// PCL 同款「任务管理」整页：左栏三段数值（总进度 / 下载速度 / 剩余文件），
/// 右栏每张卡是一条任务——标题 + × + 子步骤清单（完成打勾、进行中显示百分比、没开始是三点）。
/// 全部数字都从 <see cref="ModDownloads"/> 实时读，进度变一次刷一次。
/// </summary>
public partial class PageDownloadTasks : UserControl, IRefreshablePage
{
    // 勾 / 三点 / 叉，直接照抄 PCL 任务管理里的 Path Data
    private static readonly Geometry CheckGeo =
        Geometry.Parse("F1 M23.7501,33.25L 34.8334,44.3333L 52.2499,22.1668L 56.9999,26.9168L 34.8334,53.8333L 19.0001,38L 23.7501,33.25 Z");
    private static readonly Geometry DotsGeo =
        Geometry.Parse("F1 M5,0 a5,5 360 1 0 0,0.0001 m15,0 a5,5 360 1 0 0,0.0001 m15,0 a5,5 360 1 0 0,0.0001 Z");
    private static readonly Geometry CrossGeo =
        Geometry.Parse("F1 M2.5,0L0,2.5 7.5,10 0,17.5 2.5,20 10,12.5 17.5,20 20,17.5 12.5,10 20,2.5 17.5,0 10,7.5 2.5,0 Z");

    private sealed class StepRow
    {
        public required Grid Root { get; init; }
        public required Path Check { get; init; }
        public required Path Cross { get; init; }
        public required Path Dots { get; init; }
        public required TextBlock Percent { get; init; }
        public required TextBlock Label { get; init; }
    }

    private sealed class JobCard
    {
        public required Border Root { get; init; }
        public required TextBlock Title { get; init; }
        public required Grid StepGrid { get; init; }
        public required Button Close { get; init; }
        public readonly List<StepRow> Rows = new();
        public int Signature;
    }

    private readonly Dictionary<Guid, JobCard> _cards = new();
    private DispatcherTimer? _timer;
    private bool _refreshing;
    private bool _dirty;

    public event Action? BackRequested;

    public PageDownloadTasks()
    {
        AvaloniaXamlLoader.Load(this);

        var back = this.FindControl<Button>("BackButton");
        if (back is not null) back.Click += (_, _) => BackRequested?.Invoke();

        var clear = this.FindControl<Button>("ClearButton");
        if (clear is not null)
            clear.Click += (_, _) =>
            {
                ModDownloads.ClearFinished();
                Refresh();
            };

        ModDownloads.Changed += OnDownloadsChanged;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick += (_, _) => Refresh();
        AttachedToVisualTree += (_, _) => { _timer?.Start(); Refresh(); };
        DetachedFromVisualTree += (_, _) => { _timer?.Stop(); ModDownloads.Changed -= OnDownloadsChanged; };

        Refresh();
    }

    public void OnShown() => Refresh();

    private void OnDownloadsChanged()
    {
        // 下载线程里触发的，切到 UI 线程再刷；同一轮多次变化只刷一次
        if (_dirty) return;
        _dirty = true;
        Dispatcher.UIThread.Post(() =>
        {
            _dirty = false;
            Refresh();
        }, DispatcherPriority.Background);
    }

    // ---------- 刷新 ----------

    private void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            ExpireFinishedCards();
            SyncCards();
            RefreshSummary();
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>跟 PCL 一样，任务结束一会儿就把卡片收走，别一直堆着。</summary>
    private void ExpireFinishedCards()
    {
        foreach (var job in ModDownloads.Jobs.ToList())
        {
            if (job.IsRunning) continue;
            if (job.FinishedAt == default) continue;
            if ((DateTime.Now - job.FinishedAt).TotalSeconds < 60) continue;
            ModDownloads.Remove(job);
        }
    }

    private void SyncCards()
    {
        var host = this.FindControl<StackPanel>("TaskHost")!;
        var empty = this.FindControl<StackPanel>("EmptyBox")!;
        var scroll = this.FindControl<ScrollViewer>("TaskScroll")!;

        var jobs = ModDownloads.Jobs.Reverse().ToList();   // 新任务在最上面
        var alive = jobs.Select(j => j.Id).ToHashSet();

        foreach (var id in _cards.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            host.Children.Remove(_cards[id].Root);
            _cards.Remove(id);
        }

        var scrollBefore = scroll.Offset;
        var rebuilt = false;

        for (var i = 0; i < jobs.Count; i++)
        {
            var job = jobs[i];
            if (!_cards.TryGetValue(job.Id, out var card))
            {
                card = BuildCard(job);
                _cards[job.Id] = card;
                rebuilt = true;
            }
            else
            {
                UpdateCard(job, card);
            }

            var current = host.Children.IndexOf(card.Root);
            if (current < 0)
            {
                host.Children.Insert(Math.Min(i, host.Children.Count), card.Root);
                rebuilt = true;
            }
            else if (current != i)
            {
                host.Children.Move(current, i);
            }
        }

        if (rebuilt) scroll.Offset = scrollBefore;
        empty.IsVisible = jobs.Count == 0;
        scroll.IsVisible = jobs.Count > 0;
    }

    private void RefreshSummary()
    {
        var progress = this.FindControl<TextBlock>("LabProgress")!;
        var speed = this.FindControl<TextBlock>("LabSpeed")!;
        var file = this.FindControl<TextBlock>("LabFile")!;

        var active = ModDownloads.Jobs.Where(j => j.IsRunning).ToList();
        if (active.Count == 0)
        {
            progress.Text = "100 %";
            speed.Text = "0 B/s";
            file.Text = "0";
            return;
        }

        // 总进度：各任务平均，按 PCL 写成「58.21 %」
        var raw = active.Average(j => Math.Clamp(j.Fraction, 0, 1));
        var value = raw * 100;
        progress.Text = raw > 0.999999
            ? "100 %"
            : $"{Math.Floor(value)}.{Math.Floor((value - Math.Floor(value)) * 100):00} %";

        var bytesPerSecond = active.Sum(j => j.BytesPerSecond);
        speed.Text = bytesPerSecond > 0 ? ModCommunity.Size((long)bytesPerSecond) + "/s" : "0 B/s";
        file.Text = ModDownloads.RemainFiles.ToString();
    }

    // ---------- 卡片 ----------

    private JobCard BuildCard(DownloadJob job)
    {
        var title = new TextBlock
        {
            Text = job.Title,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush("QaTextBrush", "#1B1B1B"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var close = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Content = ModGlyph.Icon(ModGlyph.Close, 11, Brush("QaMutedBrush", "#6B7280"), 2.2),
        };
        ToolTip.SetTip(close, "从任务列表移除");

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(title);
        Grid.SetColumn(close, 1);
        head.Children.Add(close);

        var stepGrid = new Grid { Margin = new Thickness(0, 10, 0, 2) };

        var body = new StackPanel { Spacing = 0, Children = { head, stepGrid } };
        var root = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 12, 10),
            Background = Brush("QaSurfaceBrush", "#FFFFFF"),
            BorderBrush = Brush("QaLineBrush", "#E6E6E6"),
            BorderThickness = new Thickness(1),
            Child = body,
        };

        var card = new JobCard { Root = root, Title = title, StepGrid = stepGrid, Close = close };
        close.Click += (_, _) =>
        {
            ModDownloads.Remove(job);
            Refresh();
        };

        UpdateCard(job, card, force: true);
        return card;
    }

    private void UpdateCard(DownloadJob job, JobCard card, bool force = false)
    {
        card.Title.Text = job.Title;

        var steps = StepsOf(job);
        var signature = steps.Count * 31 + steps.Sum(s => s.Name.Length);
        if (force || signature != card.Signature)
        {
            card.Signature = signature;
            BuildStepRows(card, steps);
        }

        for (var i = 0; i < card.Rows.Count && i < steps.Count; i++)
            ApplyStep(card.Rows[i], steps[i]);
    }

    /// <summary>没有显式步骤的任务（比如单个模组文件）也给它一行，别让卡片空着。</summary>
    private static List<DownloadStep> StepsOf(DownloadJob job)
    {
        if (job.HasSteps) return job.Steps;
        if (job.SingleStep is null)
        {
            var name = string.IsNullOrWhiteSpace(job.Detail) ? "下载文件" : job.Detail;
            job.SingleStep = new DownloadStep(name);
        }

        var single = job.SingleStep;
        single.State = job.State switch
        {
            DownloadState.Done => StepState.Finished,
            DownloadState.Failed => StepState.Failed,
            _ => StepState.Loading,
        };
        single.Fraction = Math.Clamp(job.Fraction, 0, 1);
        return new List<DownloadStep> { single };
    }

    private void BuildStepRows(JobCard card, List<DownloadStep> steps)
    {
        card.StepGrid.Children.Clear();
        card.StepGrid.RowDefinitions.Clear();
        card.Rows.Clear();

        for (var i = 0; i < steps.Count; i++)
        {
            card.StepGrid.RowDefinitions.Add(new RowDefinition(26, GridUnitType.Pixel));

            var check = new Path
            {
                Data = CheckGeo,
                Stretch = Stretch.Uniform,
                Width = 15,
                Height = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 3, 0, 0),
                Fill = Brush("QaMutedBrush", "#6B7280"),
                IsVisible = false,
            };
            var cross = new Path
            {
                Data = CrossGeo,
                Stretch = Stretch.Uniform,
                Width = 15,
                Height = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 0, 0),
                Fill = Brushes.Transparent,
                Stroke = new SolidColorBrush(Color.Parse("#C0392B")),
                StrokeThickness = 2,
                IsVisible = false,
            };
            var dots = new Path
            {
                Data = DotsGeo,
                Stretch = Stretch.Uniform,
                Width = 18,
                Height = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 0, 0),
                Fill = Brush("QaMutedBrush", "#6B7280"),
                IsVisible = false,
            };
            var percent = new TextBlock
            {
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = Brush("QaMutedBrush", "#6B7280"),
                IsVisible = false,
            };
            var label = new TextBlock
            {
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brush("QaTextDimBrush", "#3D3D3D"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var iconCell = new Grid { Width = 50, ClipToBounds = false };
            iconCell.Children.Add(check);
            iconCell.Children.Add(cross);
            iconCell.Children.Add(dots);
            iconCell.Children.Add(percent);

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("50,*") };
            Grid.SetRow(row, i);
            row.Children.Add(iconCell);
            Grid.SetColumn(label, 1);
            row.Children.Add(label);

            card.StepGrid.Children.Add(row);
            card.Rows.Add(new StepRow
            {
                Root = row, Check = check, Cross = cross, Dots = dots, Percent = percent, Label = label,
            });
        }
    }

    private static void ApplyStep(StepRow row, DownloadStep step)
    {
        row.Label.Text = step.Name;

        switch (step.State)
        {
            case StepState.Finished:
                row.Check.IsVisible = true;
                row.Cross.IsVisible = false;
                row.Dots.IsVisible = false;
                row.Percent.IsVisible = false;
                row.Label.Opacity = 1;
                break;
            case StepState.Loading:
                row.Check.IsVisible = false;
                row.Cross.IsVisible = false;
                row.Dots.IsVisible = false;
                row.Percent.IsVisible = true;
                row.Percent.Text = $"{(int)Math.Floor(Math.Clamp(step.Fraction, 0, 1) * 100)}%";
                row.Label.Opacity = 1;
                break;
            case StepState.Failed:
                row.Check.IsVisible = false;
                row.Cross.IsVisible = true;
                row.Dots.IsVisible = false;
                row.Percent.IsVisible = false;
                row.Label.Opacity = 0.75;
                break;
            default:
                row.Check.IsVisible = false;
                row.Cross.IsVisible = false;
                row.Dots.IsVisible = true;
                row.Percent.IsVisible = false;
                row.Label.Opacity = 0.55;
                break;
        }
    }

    private static IBrush Brush(string key, string fallback)
    {
        if (Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value) &&
            value is IBrush brush)
            return brush;
        return new SolidColorBrush(Color.Parse(fallback));
    }
}
