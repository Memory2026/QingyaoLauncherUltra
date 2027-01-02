using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Controls.Documents;
using Shapes = Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace Qingyao;

/// <summary>
/// 启动日志窗口：版式照 PCL 的「游戏日志」——顶部标题栏（标题 + 实例名 + 状态圆点）、
/// 中间一张工具卡（CPU / GPU / 内存 三个仪表 + 导出运行栈 / 复制日志 / 显示启动器 / 结束游戏）、
/// 下面一张日志卡（按级别筛选、自动滚动 / 自动换行、彩色等宽日志）。
/// 启动游戏时自动打开，贴在工作区右下角；关掉主窗口它也跟着退。
/// </summary>
public sealed class WinLaunchLog : Window
{
    private const string WrapKey = "log.wrap";
    private const string FollowKey = "log.follow";
    private const int LineLimit = 6000;

    private static WinLaunchLog? _open;

    private readonly ModServices _services = ModServices.Shared;
    private readonly LaunchLogPalette _palette = new();
    private readonly List<LaunchLogLine> _all = new();
    private readonly ObservableCollection<LaunchLogLine> _visible = new();
    private readonly ConcurrentQueue<(string Text, bool FromGame)> _incoming = new();
    private readonly LaunchLogXml _xml = new();
    private readonly int[] _kindCounts = new int[5];
    private readonly Dictionary<LaunchLogKind, (Border Chip, TextBlock Label, TextBlock Count)> _kindChips = new();
    private Border? _allChip;
    private TextBlock? _allCountText;
    private readonly ModGameSampler _sampler = new();
    private readonly string _version;
    private readonly ListBox _list;

    private readonly TextBlock _stateText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) };
    private readonly Shapes.Ellipse _stateDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    // 三条曲线各自一个颜色，跟 PCL 亮色主题一致：CPU 蓝、GPU 紫、内存绿
    private readonly Meter _cpuMeter = new(ModLang.T("log.meter.cpu"), "#1F7AE0");
    private readonly Meter _gpuMeter = new(ModLang.T("log.meter.gpu"), "#7C5CE0");
    private readonly Meter _memoryMeter = new(ModLang.T("log.meter.memory"), "#189C6A");
    private readonly TextBlock _copyText = new() { Text = ModLang.T("log.copy"), FontSize = 12.5 };
    private readonly TextBlock _stopText = new() { Text = ModLang.T("log.stop"), FontSize = 12.5 };

    private readonly DispatcherTimer _readTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer _sampleTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _copyReset = new() { Interval = TimeSpan.FromSeconds(1.6) };
    private readonly DispatcherTimer _stopDisarm = new() { Interval = TimeSpan.FromSeconds(3) };

    private LaunchLogKind _lastGameKind = LaunchLogKind.Info;
    private DateTime? _runningSince;
    private bool _wrap, _autoScroll = true, _stopArmed, _closed, _atTail = true;

    /// <summary>主窗口退掉时把日志窗一起收掉。</summary>
    public static void CloseOpen()
    {
        var open = _open;
        _open = null;
        try { open?.Close(); } catch { /* 已经关了 */ }
    }

    public static WinLaunchLog? Open(string version)
    {
        _open?.Close();
        var window = new WinLaunchLog(version);
        _open = window;
        window.Show();
        window.PlaceAtBottomRight();
        return window;
    }

    private WinLaunchLog(string version)
    {
        _version = version ?? "";
        Title = ModLang.T("log.windowTitle") + " · " + _version;
        Width = 980;
        Height = 620;
        MinWidth = 720;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = false;
        Background = UiKit.Res("QaBaseBrush", "#FFFFFF");
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 48;

        _wrap = _services.Config.Flag(false, "log", "wrap");
        _autoScroll = _services.Config.Flag(true, "log", "follow");

        _palette.Apply(ModTheme.IsDark,
            Color.Parse(ModTheme.IsDark ? "#E6E8EC" : "#1B1B1B"),
            Color.Parse(ModTheme.IsDark ? "#9BA1AA" : "#6B7280"),
            Color.Parse(ModTheme.IsDark ? "#FFFFFF" : "#2B2F33"));

        _list = BuildList();
        Content = BuildContent();

        foreach (var line in _services.RecentLog.ToArray()) _incoming.Enqueue((line, false));

        _readTimer.Tick += (_, _) => Drain();
        _sampleTimer.Tick += (_, _) => Sample();
        _copyReset.Tick += (_, _) => { _copyReset.Stop(); _copyText.Text = ModLang.T("log.copy"); };
        _stopDisarm.Tick += (_, _) => Disarm();
        _services.LogLine += OnLogLine;
        Closing += (_, _) => Cleanup();

        Opened += (_, _) =>
        {
            _readTimer.Start();
            _sampleTimer.Start();
            Sample();
            SetWrap(_wrap, save: false);
            ShowShownKinds(LaunchLogKind.All);
        };
    }

    private LaunchLogKind _shownKinds = LaunchLogKind.All;

    // ---------- 界面 ----------

    private Control BuildContent()
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("48,*") };

        root.Children.Add(BuildCaption());
        var body = BuildBody();
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        return root;
    }

    /// <summary>标题栏：游戏日志 + 实例名 + 状态胶囊；窗口按钮在 Windows 下自绘，macOS 用系统那三个。</summary>
    private Control BuildCaption()
    {
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (OperatingSystem.IsMacOS()) left.Margin = new Thickness(78, 0, 0, 0);
        else left.Margin = new Thickness(18, 0, 0, 0);

        left.Children.Add(new TextBlock
        {
            Text = ModLang.T("log.title"),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = UiKit.Res("QaTextBrush", "#1B1B1B"),
        });
        var name = new TextBlock
        {
            Text = "   " + _version,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.8,
            Foreground = UiKit.Res("QaTextDimBrush", "#3D3D3D"),
        };
        left.Children.Add(name);

        _stateDot.Fill = new SolidColorBrush(Color.FromRgb(0xF2, 0xB2, 0x3C));
        _stateDot.Stroke = UiKit.Res("QaSurfaceBrush", "#FFFFFF");
        _stateDot.StrokeThickness = 1;
        _stateText.Foreground = UiKit.Res("QaTextBrush", "#1B1B1B");
        var pill = new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 3, 11, 3),
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { _stateDot, _stateText },
            },
        };
        left.Children.Add(pill);

        var caption = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        caption.Children.Add(left);

        if (!OperatingSystem.IsMacOS())
        {
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            };
            buttons.Children.Add(CaptionButton("—", () => WindowState = WindowState.Minimized));
            buttons.Children.Add(CaptionButton("✕", Close));
            Grid.SetColumn(buttons, 2);
            caption.Children.Add(buttons);
        }

        var bar = new Border
        {
            Background = UiKit.Res("QaChromeBrush", "#F7F7F7"),
            BorderBrush = UiKit.Res("QaLineBrush", "#E6E6E6"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = caption,
        };
        bar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        return bar;
    }

    private static Button CaptionButton(string glyph, Action onClick)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = glyph, FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
            Width = 30,
            Height = 26,
            Padding = new Thickness(0),
            Margin = new Thickness(2, 0, 0, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Theme = (ControlTheme?)Application.Current?.FindResource("QaButton"),
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private Control BuildBody()
    {
        var body = new Grid
        {
            Margin = new Thickness(20, 16, 20, 20),
            RowDefinitions = new RowDefinitions("Auto,*"),
        };
        body.Children.Add(BuildToolbar());

        var logCard = new Border
        {
            Background = UiKit.Res("QaSurfaceBrush", "#FFFFFF"),
            BorderBrush = UiKit.Res("QaLineBrush", "#E6E6E6"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4, 4, 2, 4),
            Child = BuildLogCard(),
        };
        Grid.SetRow(logCard, 1);
        body.Children.Add(logCard);
        return body;
    }

    /// <summary>工具卡：左边三个仪表，右边四个动作，跟 PCL 一样都在同一张卡里。</summary>
    private Control BuildToolbar()
    {
        var meters = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 18,
            Children = { _cpuMeter, _gpuMeter, _memoryMeter },
        };

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 10,
        };
        actions.Children.Add(ActionButton(ModLang.T("log.export"), ModLang.T("log.exportTip"), () => _ = ExportStackAsync(), primary: false));
        var copy = ActionButton(ModLang.T("log.copy"), ModLang.T("log.copyTip"), () => _ = CopyAsync(), primary: false);
        copy.Content = _copyText;
        actions.Children.Add(copy);
        actions.Children.Add(ActionButton(ModLang.T("log.showLauncher"), ModLang.T("log.showLauncherTip"), ShowLauncher, primary: false));
        var stop = ActionButton(ModLang.T("log.stop"), ModLang.T("log.stopTip"), StopGame, primary: true);
        stop.Content = _stopText;
        _stopButton = stop;
        actions.Children.Add(stop);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(meters);
        Grid.SetColumn(actions, 1);
        row.Children.Add(actions);

        var card = new Border
        {
            Background = UiKit.Res("QaSurfaceBrush", "#FFFFFF"),
            BorderBrush = UiKit.Res("QaLineBrush", "#E6E6E6"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 12),
            Child = row,
        };
        return card;
    }

    private Button? _stopButton;

    private static Button ActionButton(string text, string tip, Action onClick, bool primary)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = text, FontSize = 12.5 },
            Height = 32,
            MinWidth = 96,
            Padding = new Thickness(13, 0, 13, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12.5,
            Theme = (ControlTheme?)Application.Current?.FindResource(primary ? "QaPrimaryButton" : "QaButton"),
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => onClick();
        return button;
    }

    private Control BuildLogCard()
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };

        // 筛选行照 PCL 的样子做成「胶囊 + 彩色圆点」：左边一颗「全部」胶囊（选中时填成石板蓝），
        // 右边每个级别是「圆点 + 名称 + 计数」，点圆点那一项就是开关，不再用复选框。
        var filters = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 7, 10, 7),
        };

        _allChip = BuildAllChip();
        filters.Children.Add(_allChip);

        foreach (var kind in Kinds)
        {
            var dot = new Shapes.Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(KindDotColor(kind)),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = new TextBlock
            {
                Text = KindName(kind),
                FontSize = 12.5,
                FontWeight = FontWeight.Medium,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var count = new TextBlock
            {
                Text = "0",
                FontSize = 12.5,
                Foreground = UiKit.Res("QaMutedBrush", "#8A8A8A"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var inner = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                VerticalAlignment = VerticalAlignment.Center,
            };
            inner.Children.Add(dot);
            inner.Children.Add(label);
            inner.Children.Add(count);

            var chip = new Border
            {
                Height = 26,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(0, 0, 15, 0),
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(7),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = inner,
            };
            ToolTip.SetTip(chip, ModLang.F("log.filterTip", KindName(kind)));
            var captured = kind;
            chip.PointerPressed += (_, _) =>
            {
                if (_syncingKinds) return;
                var shown = LaunchLogKind.None;
                foreach (var (each, item) in _kindChips)
                    if (item.Chip.Opacity > 0.9) shown |= each;
                // 点一下 = 切这一档
                SetShownKinds(shown ^ captured);
            };
            _kindChips[kind] = (chip, label, count);
            filters.Children.Add(chip);
        }

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 6, 14, 6),
            Spacing = 14,
        };
        _wrapCheck = new CheckBox { Content = ModLang.T("log.wrap"), IsChecked = _wrap, Height = 26, FontSize = 12.5 };
        ToolTip.SetTip(_wrapCheck, ModLang.T("log.wrapTip"));
        _wrapCheck.IsCheckedChanged += (_, _) =>
        {
            if (_wrapCheck.IsChecked == _wrap) return;
            SetWrap(_wrapCheck.IsChecked == true);
        };
        _followCheck = new CheckBox { Content = ModLang.T("log.follow"), IsChecked = _autoScroll, Height = 26, FontSize = 12.5 };
        ToolTip.SetTip(_followCheck, ModLang.T("log.followTip"));
        _followCheck.IsCheckedChanged += (_, _) =>
        {
            _autoScroll = _followCheck.IsChecked == true;
            _services.Config.SetFlag(_autoScroll, "log", "follow");
            _services.Config.Save();
            if (_autoScroll) ScrollToEnd();
        };
        right.Children.Add(_wrapCheck);
        right.Children.Add(_followCheck);

        var row = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(filters);
        grid.Children.Add(row);

        var rule = new Border
        {
            Height = 1,
            Margin = new Thickness(12, 0, 12, 2),
            Background = UiKit.Res("QaLineBrush", "#E6E6E6"),
            Opacity = 0.5,
        };
        Grid.SetRow(rule, 1);
        grid.Children.Add(rule);

        Grid.SetRow(_list, 2);
        grid.Children.Add(_list);
        return grid;
    }

    private CheckBox _wrapCheck = new();
    private CheckBox _followCheck = new();
    private bool _syncingKinds;

    private ListBox BuildList()
    {
        var list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 8, 4, 8),
            FontFamily = new FontFamily("SF Mono,Menlo,Consolas,monospace"),
            FontSize = 12.5,
            ItemsSource = _visible,
            SelectionMode = SelectionMode.Single,
        };
        // Fluent 的 ListBoxItem 自带 32px 最小高度和大内边距，日志行会被撑得很松；
        // 这里压回 PCL 的「一行一行紧挨着」，行内 padding 只留左右。
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(Layoutable.MinHeightProperty, 0.0),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 1, 8, 1)),
                new Setter(Layoutable.MarginProperty, new Thickness(0)),
                new Setter(ListBoxItem.CornerRadiusProperty, new CornerRadius(4)),
            },
        });
        list.ItemTemplate = new FuncDataTemplate<LaunchLogLine>((line, _) =>
        {
            if (line is null) return new Panel();
            return new LogRow(line, _palette, _wrap);
        }, supportsRecycling: true);
        // 关掉横向滚动：不然行宽是无限的，「自动换行」永远不会生效
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        list.AddHandler(ScrollViewer.ScrollChangedEvent, (object? _, ScrollChangedEventArgs _) => TrackTail());
        return list;
    }

    // ---------- 仪表 ----------

    /// <summary>
    /// PCL 同款仪表：标签在上、数值在下，右侧 64×26 的趋势线（线宽 1.5、下面压一层淡色面积）。
    /// 每个仪表自己留 40 个历史点，从右往左长，安静的时候也看得出节奏。
    /// </summary>
    private sealed class Meter : Grid
    {
        private const int HistoryLength = 40;
        private const double GraphWidth = 64;
        private const double GraphHeight = 26;

        private readonly double[] _history = new double[HistoryLength];
        private int _count;
        private readonly TextBlock _value = new() { FontSize = 16, FontWeight = FontWeight.SemiBold };
        private readonly Shapes.Path _trend = new()
        {
            Width = GraphWidth,
            Height = GraphHeight,
            StrokeThickness = 1.5,
            StrokeJoin = PenLineJoin.Round,
        };

        private readonly Shapes.Path _area = new() { Width = GraphWidth, Height = GraphHeight, Opacity = 0.18 };

        public Meter(string label, string color)
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto");
            _value.Text = "—";
            _value.MinWidth = 62;
            Margin = new Thickness(0, 0, 6, 0);
            Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeight.SemiBold, Opacity = 0.62 },
                    _value,
                },
            });

            var graph = new Grid
            {
                Width = GraphWidth,
                Height = GraphHeight,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _area, _trend },
            };
            Grid.SetColumn(graph, 1);
            Children.Add(graph);

            var accent = Brush.Parse(color);
            _trend.Stroke = accent;
            _area.Fill = accent;
        }

        /// <summary>记一次读数：percent 决定曲线高度（拿不到就传 null，只更新文字）。</summary>
        public void Push(double? percent, string text)
        {
            _value.Text = text;
            if (percent is not { } value)
            {
                if (_count == 0) Redraw();
                return;
            }

            if (_count == HistoryLength) Array.Copy(_history, 1, _history, 0, HistoryLength - 1);
            else _count++;
            _history[_count - 1] = Math.Clamp(value, 0, 100);
            Redraw();
        }

        public void Clear()
        {
            _value.Text = "—";
            _count = 0;
            _trend.Data = null;
            _area.Data = null;
        }

        private void Redraw()
        {
            if (_count == 0)
            {
                _trend.Data = null;
                _area.Data = null;
                return;
            }

            var step = GraphWidth / (HistoryLength - 1);
            // 纵轴至少按 10% 算，游戏很闲的时候曲线也不会贴成一条直线
            var top = 10.0;
            for (var index = 0; index < _count; index++) top = Math.Max(top, _history[index]);
            top = Math.Min(100, top * 1.15);

            Point At(int index) => new(
                GraphWidth - (_count - 1 - index) * step,
                GraphHeight - 1 - (GraphHeight - 2) * _history[index] / top);

            var line = new StreamGeometry();
            using (var context = line.Open())
            {
                context.BeginFigure(At(0), false);
                for (var index = 1; index < _count; index++) context.LineTo(At(index));
                context.EndFigure(false);
            }

            var area = new StreamGeometry();
            using (var context = area.Open())
            {
                var first = At(0);
                context.BeginFigure(new Point(first.X, GraphHeight), true);
                for (var index = 0; index < _count; index++) context.LineTo(At(index));
                context.LineTo(new Point(GraphWidth, GraphHeight));
                context.EndFigure(true);
            }

            _trend.Data = line;
            _area.Data = area;
        }
    }

    // ---------- 日志流 ----------

    private void OnLogLine(string line, bool fromGame) => _incoming.Enqueue((line, fromGame));

    /// <summary>
    /// 一次把队列里的行都读出来：解析（切颜色）在后台线程做，回 UI 线程成批塞进列表，
    /// 同样的批量才不会每来一行就重排一次布局。
    /// </summary>
    private async void Drain()
    {
        if (_closed || _incoming.IsEmpty) return;
        var raw = new List<string>();
        while (_incoming.TryDequeue(out var item))
        {
            // 启动器自己写的行原本没有时间戳（PCL 的日志窗口是有的），这里补上，解析后才会落到「启动器」那一档并带上时间列
            if (!item.FromGame) _xml.Reset();
            raw.Add(item.FromGame ? item.Text : "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + item.Text);
        }
        if (raw.Count == 0) return;

        _readTimer.Stop();
        try
        {
            var last = _lastGameKind;
            var parsed = await Task.Run(() =>
            {
                var kind = last;
                var lines = new List<LaunchLogLine>(raw.Count);
                foreach (var text in raw)
                {
                    // 游戏的控制台输出是 log4j 的 XML 事件，先折成 [时间] [线程/级别]: 消息 再解析
                    foreach (var plain in _xml.Feed(text))
                        lines.AddRange(LaunchLogParser.ParseBatch(plain + "\n", ref kind));
                }

                return (Lines: lines, Kind: kind);
            });
            if (_closed) return;
            _lastGameKind = parsed.Kind;
            Append(parsed.Lines);
        }
        finally
        {
            if (!_closed) _readTimer.Start();
        }
    }

    private void Append(IReadOnlyList<LaunchLogLine> batch)
    {
        if (batch.Count == 0) return;
        var follow = _autoScroll && _atTail;
        var entrance = Environment.TickCount64;
        foreach (var line in batch)
        {
            line.Sequence = ++_sequence;
            line.ArrivedAt = follow ? entrance : 0;
            _all.Add(line);
            _kindCounts[KindIndex(line.Kind)]++;
            if ((line.Kind & _shownKinds) != 0) _visible.Add(line);
        }

        while (_all.Count > LineLimit * 3 / 2)
        {
            var drop = Math.Max(1, _all.Count - LineLimit);
            for (var index = 0; index < drop; index++)
            {
                var line = _all[index];
                _kindCounts[KindIndex(line.Kind)]--;
                if ((line.Kind & _shownKinds) != 0 && _visible.Count > 0 && ReferenceEquals(_visible[0], line)) _visible.RemoveAt(0);
            }

            _all.RemoveRange(0, drop);
        }

        ShowKindCounts();
        if (follow) ScrollToEnd();
    }

    private long _sequence;

    // ---------- 筛选 / 滚动 ----------

    private static readonly LaunchLogKind[] Kinds =
    {
        LaunchLogKind.Info, LaunchLogKind.Warn, LaunchLogKind.Error, LaunchLogKind.Debug, LaunchLogKind.Launcher,
    };

    private static int KindIndex(LaunchLogKind kind) => kind switch
    {
        LaunchLogKind.Warn => 1,
        LaunchLogKind.Error => 2,
        LaunchLogKind.Debug => 3,
        LaunchLogKind.Launcher => 4,
        _ => 0,
    };

    private static string KindName(LaunchLogKind kind) => kind switch
    {
        LaunchLogKind.Warn => ModLang.T("log.kind.warn"),
        LaunchLogKind.Error => ModLang.T("log.kind.error"),
        LaunchLogKind.Debug => ModLang.T("log.kind.debug"),
        LaunchLogKind.Launcher => ModLang.T("log.kind.launcher"),
        _ => ModLang.T("log.kind.info"),
    };

    private int KindCount(LaunchLogKind kind) => _kindCounts[KindIndex(kind)];

    private void SetShownKinds(LaunchLogKind kinds)
    {
        if (kinds == _shownKinds) return;
        _shownKinds = kinds;
        _visible.Clear();
        foreach (var line in _all)
            if ((line.Kind & kinds) != 0) _visible.Add(line);
        ShowShownKinds(kinds);
        if (_autoScroll) ScrollToEnd();
    }

    private void ShowShownKinds(LaunchLogKind shownKinds)
    {
        _syncingKinds = true;
        try
        {
            foreach (var (kind, item) in _kindChips)
                item.Chip.Opacity = (shownKinds & kind) != 0 ? 1 : 0.35;
            PaintAllChip(shownKinds == LaunchLogKind.All);
        }
        finally
        {
            _syncingKinds = false;
        }
    }

    private void ShowKindCounts()
    {
        foreach (var (kind, item) in _kindChips)
        {
            var text = KindCount(kind).ToString();
            if (item.Count.Text != text) item.Count.Text = text;
        }
        if (_allCountText is not null)
        {
            var total = Kinds.Sum(KindCount).ToString();
            if (_allCountText.Text != total) _allCountText.Text = total;
        }
    }

    /// <summary>「全部」胶囊：选中时填石板蓝 + 白字，未选中时是透明底 + 灰字。</summary>
    private static readonly Color PillColor = Color.FromRgb(0x5B, 0x76, 0x87);

    private Border BuildAllChip()
    {
        _allCountText = new TextBlock { Text = "0", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var inner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        inner.Children.Add(new TextBlock
        {
            Text = ModLang.T("log.kind.all"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        inner.Children.Add(_allCountText);

        var chip = new Border
        {
            Height = 26,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 16, 0),
            CornerRadius = new CornerRadius(13),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = inner,
        };
        ToolTip.SetTip(chip, ModLang.T("log.allTip"));
        chip.PointerPressed += (_, _) =>
        {
            if (_syncingKinds) return;
            SetShownKinds(LaunchLogKind.All);
        };
        PaintAllChip(true);
        return chip;
    }

    private void PaintAllChip(bool active)
    {
        if (_allChip?.Child is not StackPanel inner) return;
        _allChip.Background = active ? new SolidColorBrush(PillColor) : Brushes.Transparent;
        var fg = active ? Brushes.White : UiKit.Res("QaTextBrush", "#2E2E2E");
        foreach (var child in inner.Children.OfType<TextBlock>())
            child.Foreground = fg;
        if (_allCountText is not null) _allCountText.Opacity = active ? 0.85 : 1;
    }

    /// <summary>筛选行左边那颗小圆点的颜色——和日志正文里该级别的颜色保持一致。</summary>
    private static Color KindDotColor(LaunchLogKind kind) => kind switch
    {
        LaunchLogKind.Warn => Color.FromRgb(0xB8, 0x86, 0x0B),
        LaunchLogKind.Error => Color.FromRgb(0xD1, 0x2F, 0x35),
        LaunchLogKind.Debug => Color.FromRgb(0x97, 0x97, 0x97),
        LaunchLogKind.Launcher => Color.FromRgb(0x1F, 0x6F, 0xEB),
        _ => Color.FromRgb(0x1C, 0x8A, 0x4C),
    };

    private ScrollViewer? Scroller() => _list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    /// <summary>
    /// 是否还跟着尾巴。判断的是「用户是不是自己往上翻了」，而不是「现在离底部多远」——
    /// 内容还在长、布局还没量完的那一瞬间离底部总是有点距离，拿它当依据会把跟随误判成暂停。
    /// </summary>
    private void TrackTail()
    {
        var scroller = Scroller();
        if (scroller is null) return;
        var offset = scroller.Offset.Y;
        var bottom = scroller.Extent.Height - scroller.Viewport.Height;

        if (offset >= bottom - 3)
        {
            _atTail = true;          // 回到底部就恢复跟随
        }
        else if (offset < _lastOffset - 1)
        {
            _atTail = false;         // 只有往上翻（滚轮/拖条/方向键）才算暂停
        }

        _lastOffset = offset;
    }

    private double _lastOffset;

    /// <summary>
    /// 贴到底部。内容是在这一帧之后才量出来的，所以排一次 Loaded 再补一次 Background，
    /// 否则长行/换行的情况下会停在「差一点点」的位置，下一页又判定成不跟随。
    /// </summary>
    private void ScrollToEnd()
    {
        _atTail = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            var scroller = Scroller();
            if (scroller is null) return;
            scroller.ScrollToEnd();
            _lastOffset = scroller.Offset.Y;
            Dispatcher.UIThread.Post(() =>
            {
                if (_closed) return;
                var again = Scroller();
                if (again is null) return;
                again.ScrollToEnd();
                _lastOffset = again.Offset.Y;
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Loaded);
    }

    private void SetWrap(bool wrap, bool save = true)
    {
        _wrap = wrap;
        if (_wrapCheck.IsChecked != wrap) _wrapCheck.IsChecked = wrap;
        foreach (var container in _list.GetRealizedContainers())
            if (container is ListBoxItem { Content: LogRow row }) row.SetWrap(wrap);
        if (save)
        {
            _services.Config.SetFlag(wrap, "log", "wrap");
            _services.Config.Save();
        }

        if (_autoScroll) ScrollToEnd();
    }

    // ---------- 状态 / 采样 ----------

    private void Sample()
    {
        if (_closed) return;
        var running = _services.Game.IsRunning;
        var pid = _services.Game.Pid;
        var sample = _sampler.Sample(pid, running);

        if (sample.Running)
        {
            _runningSince ??= DateTime.Now;
        }
        else
        {
            _runningSince = null;
        }

        var exited = !running && _services.Game.LastExitCode is not null;
        var state = running ? StateKind.Running : exited ? StateKind.Exited : StateKind.Starting;
        _stateText.Text = state switch
        {
            StateKind.Running => _runningSince is { } since
                ? ModLang.F("log.state.running", FormatUptime(DateTime.Now - since))
                : ModLang.T("log.state.runningShort"),
            StateKind.Exited => ModLang.T("log.state.exited"),
            _ => ModLang.T("log.state.starting"),
        };
        if (_stateDot.Fill is SolidColorBrush brush) brush.Color = state switch
        {
            StateKind.Running => Color.FromRgb(0x3F, 0xC2, 0x6B),
            StateKind.Starting => Color.FromRgb(0xF2, 0xB2, 0x3C),
            _ => Color.FromRgb(0x9A, 0x9A, 0xA0),
        };

        if (sample.Running)
        {
            _cpuMeter.Push(sample.Cpu, Percent(sample.Cpu));
            _gpuMeter.Push(sample.Gpu >= 0 ? sample.Gpu : null, sample.Gpu >= 0 ? Percent(sample.Gpu) : "—");
            _memoryMeter.Push(sample.MemoryShare, Bytes(sample.MemoryMb));
        }
        else
        {
            _cpuMeter.Clear();
            _gpuMeter.Clear();
            _memoryMeter.Clear();
        }

        if (_stopButton is not null) _stopButton.IsEnabled = running;
        if (!running) Disarm();
    }

    private static string Percent(double value) =>
        (value >= 9.95 ? value.ToString("0") : value.ToString("0.0")) + "%";

    private static string Bytes(double megabytes) => megabytes >= 1024
        ? (megabytes / 1024).ToString("0.00") + " GB"
        : megabytes.ToString("0") + " MB";

    private enum StateKind
    {
        Starting,
        Running,
        Exited,
    }

    private static string FormatUptime(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
        : $"{time.Minutes:00}:{time.Seconds:00}";

    // ---------- 动作 ----------

    private async Task CopyAsync()
    {
        var text = string.Join("\n", _all.Select(line => line.Text));
        if (text.Length == 0) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null) await clipboard.SetTextAsync(text);
        }
        catch
        {
            ModNotify.Warning(ModLang.T("log.copyFailed"), "");
            return;
        }

        _copyText.Text = ModLang.T("log.copied");
        _copyReset.Stop();
        _copyReset.Start();
    }

    private void ShowLauncher()
    {
        try
        {
            var main = WinMain.Current;
            if (main is null) return;
            if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
            main.Activate();
        }
        catch
        {
            // 主窗口刚好关了就什么也不做
        }
    }

    /// <summary>第一次按是「上膛」，3 秒内再按一次才真的结束游戏——跟 PCL 一样防止误按。</summary>
    private void StopGame()
    {
        if (!_services.Game.IsRunning) return;
        if (!_stopArmed)
        {
            _stopArmed = true;
            _stopText.Text = ModLang.T("log.stopAgain");
            _stopDisarm.Stop();
            _stopDisarm.Start();
            return;
        }

        Disarm();
        _services.Game.Stop();
        _services.AppendLog(ModLang.T("log.stopSent"));
    }

    private void Disarm()
    {
        _stopDisarm.Stop();
        if (!_stopArmed) return;
        _stopArmed = false;
        _stopText.Text = ModLang.T("log.stop");
    }

    private async Task ExportStackAsync()
    {
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (picker is null) return;
        var file = await picker.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = ModLang.T("log.export"),
            SuggestedFileName = $"Qingyao-运行栈-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            DefaultExtension = "zip",
            FileTypeChoices = new[]
            {
                new Avalonia.Platform.Storage.FilePickerFileType("ZIP 压缩包") { Patterns = new[] { "*.zip" } },
            },
        });
        var path = file?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        var ok = true;
        try
        {
            var entries = new Dictionary<string, string>
            {
                ["launch.log"] = string.Join("\n", _all.Select(line => line.Text)),
            };
            var dump = await Task.Run(() => TryThreadDump());
            if (!string.IsNullOrEmpty(dump)) entries["threads.txt"] = dump!;

            await Task.Run(() =>
            {
                if (File.Exists(path)) File.Delete(path);
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (var (name, text) in entries)
                {
                    var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                    using var stream = entry.Open();
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                    writer.Write(text);
                }
            });
        }
        catch
        {
            ok = false;
        }

        if (ok) ModNotify.Success(ModLang.T("log.exported"), Path.GetFileName(path));
        else ModNotify.Error(ModLang.T("log.exportFailed"), "");
        _services.AppendLog(ok ? $"已导出运行栈：{path}" : "导出运行栈失败。");
    }

    /// <summary>有 jcmd 就打一份线程栈；没有就只导出日志，不假造就绪。</summary>
    private string? TryThreadDump()
    {
        var pid = _services.Game.Pid;
        if (pid is null) return null;
        try
        {
            var java = _services.Game.JavaExe;
            var dir = string.IsNullOrEmpty(java) ? null : Path.GetDirectoryName(java);
            if (dir is null) return null;
            var tool = Path.Combine(dir, OperatingSystem.IsWindows() ? "jcmd.exe" : "jcmd");
            if (!File.Exists(tool)) return null;
            var psi = new ProcessStartInfo(tool)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add(pid.Value.ToString());
            psi.ArgumentList.Add("Thread.print");
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            var text = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(4000);
            return text.Length == 0 ? null : text;
        }
        catch
        {
            return null;
        }
    }

    // ---------- 位置与生命周期 ----------

    /// <summary>贴到工作区右下角，留 16px 边距；屏幕小了就缩到放得下为止（PCL 一样的位置）。</summary>
    private void PlaceAtBottomRight()
    {
        try
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen is null) return;
            var area = screen.WorkingArea;
            var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
            var widthPx = (int)Math.Min(980 * scale, area.Width - 32 * scale);
            var heightPx = (int)Math.Min(620 * scale, area.Height - 32 * scale);
            Width = widthPx / scale;
            Height = heightPx / scale;
            Position = new PixelPoint(
                area.X + area.Width - widthPx - (int)(16 * scale),
                area.Y + area.Height - heightPx - (int)(16 * scale));
        }
        catch
        {
            // 屏幕信息拿不到就按系统默认位置放
        }
    }

    private void Cleanup()
    {
        _closed = true;
        _readTimer.Stop();
        _sampleTimer.Stop();
        _copyReset.Stop();
        _stopDisarm.Stop();
        _services.LogLine -= OnLogLine;
        if (ReferenceEquals(_open, this)) _open = null;
    }
}

/// <summary>
/// 一行日志：前缀（时间 / 线程 / 级别 / Logger）单独一列，消息一列；
/// 换行时消息只在自己那列往下续，不会绕回时间下面。
/// </summary>
public sealed class LogRow : Grid
{
    private const double FontSize = 12.5;
    private static readonly FontFamily Mono = new("SF Mono,Menlo,Consolas,monospace");

    private readonly LaunchLogLine _line;
    private readonly LaunchLogPalette _palette;
    private readonly TextBlock _number = new()
    {
        TextAlignment = TextAlignment.Right,
        FontFamily = Mono,
        FontSize = FontSize - 0.5,
        Margin = new Thickness(0, 0, 10, 0),
        MinWidth = 40,
        VerticalAlignment = VerticalAlignment.Top,
    };
    private readonly TextBlock _prefix = new() { TextWrapping = TextWrapping.NoWrap, FontFamily = Mono, FontSize = FontSize };
    private readonly TextBlock _message = new() { FontFamily = Mono, FontSize = FontSize };

    public LogRow(LaunchLogLine line, LaunchLogPalette palette, bool wrap)
    {
        _line = line;
        _palette = palette;
        ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*");
        _number.Text = line.Sequence.ToString();
        _number.Foreground = palette[LaunchLogTone.Muted];
        Background = palette.Band(line.Band);
        Margin = new Thickness(0, 0.5, 0, 0.5);
        Children.Add(_number);
        Grid.SetColumn(_prefix, 1);
        Children.Add(_prefix);
        Grid.SetColumn(_message, 2);
        Children.Add(_message);
        _message.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        Render();

        // PCL 一样的「新行淡入」：只有真正新到的那批才动画，翻历史时不会重播
        if (line.ArrivedAt != 0 && Environment.TickCount64 - line.ArrivedAt < 400)
        {
            Opacity = 0.32;
            Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(175), Easing = new CubicEaseOut() },
            };
            Dispatcher.UIThread.Post(() =>
            {
                if (VisualRoot is not null) Opacity = 1;
            }, DispatcherPriority.Background);
        }
    }

    public void SetWrap(bool wrap) => _message.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

    private void Render()
    {
        _prefix.Inlines?.Clear();
        _message.Inlines?.Clear();
        var text = _line.Text;
        var prefix = _line.PrefixLength;
        var at = 0;
        foreach (var span in _line.Spans)
        {
            if (span.Start > at) Write(text, at, span.Start - at, LaunchLogTone.Text, prefix);
            Write(text, span.Start, span.Length, span.Tone, prefix);
            at = span.Start + span.Length;
        }

        if (at < text.Length) Write(text, at, text.Length - at, LaunchLogTone.Text, prefix);
        _prefix.IsVisible = prefix > 0;
    }

    private void Write(string text, int start, int length, LaunchLogTone tone, int prefix)
    {
        var end = start + length;
        if (start < prefix) Add(_prefix, text, start, Math.Min(end, prefix), tone);
        if (end > prefix) Add(_message, text, Math.Max(start, prefix), end, tone);
    }

    private void Add(TextBlock block, string text, int from, int to, LaunchLogTone tone)
    {
        if (to <= from) return;
        var run = new Run(text[from..to]) { Foreground = _palette[tone] };
        if (LaunchLogPalette.Bold(tone)) run.FontWeight = FontWeight.SemiBold;
        block.Inlines?.Add(run);
    }
}
