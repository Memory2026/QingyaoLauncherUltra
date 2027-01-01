using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Qingyao;

/// <summary>
/// 「音乐」页：原生 Avalonia 界面的 Muonium 播放器（发现 / 搜索 / 榜单 / 收藏 / 队列 / 歌词）。
/// 数据与播放全部走 <see cref="ModMuonium"/>，页面本身只负责画界面和转发操作。
/// </summary>
public partial class PageMusic : UserControl
{
    private const string HeartPath =
        "M12 20.2 C6.2 15.8 3.8 12.6 3.8 9.6 A4.4 4.4 0 0 1 12 7.2 A4.4 4.4 0 0 1 20.2 9.6 C20.2 12.6 17.8 15.8 12 20.2 Z";
    private const string BarsPath = "M4 18 V12 M9 18 V6 M14 18 V10 M19 18 V4";
    private const string NotePath =
        "M9 18 V6 L19 4 V16 M9 18 A2.4 2.4 0 1 1 4.2 18 A2.4 2.4 0 0 1 9 18 Z M19 16 A2.4 2.4 0 1 1 14.2 16 A2.4 2.4 0 0 1 19 16 Z";

    private sealed class TrackRowRef
    {
        public required MusicTrack Track { get; init; }
        public required TextBlock Index { get; init; }
        public required Viewbox PlayMark { get; init; }
        public required TextBlock Title { get; init; }
        public required Path FavPath { get; init; }
    }

    private sealed class LyricLineRef
    {
        public required LyricLine Line { get; init; }
        public required TextBlock Main { get; init; }
        public required TextBlock Trans { get; init; }
    }

    private readonly ModMuonium _music = ModMuonium.Shared;
    private readonly List<TrackRowRef> _rowRefs = new();
    private readonly List<LyricLineRef> _lyricRefs = new();
    private List<MusicTrack> _tracks = new();
    private List<LyricLine> _lyrics = new();
    private List<MusicChart> _charts = new();
    private readonly DispatcherTimer _seekTimer;

    private bool _attached;
    private string _view = "discover";
    private string? _emptyTextOverride;
    private int _viewToken;
    private int _coverToken;
    private int _lyricToken;
    private long _uiTrackId = -2;
    private bool _updatingProgress;
    private bool _sliderInteracting;
    private bool _updatingVolume;
    private double _mutedRestore = 0.7;
    private bool _lyricsOpen;
    private int _activeLyric = -1;
    private bool _discoverLoaded;
    private bool _javaInstalling;
    private bool _sidebarChartsCollapsed;
    private string _searchCover = "";

    public PageMusic()
    {
        AvaloniaXamlLoader.Load(this);
        Wire();

        _seekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _seekTimer.Tick += async (_, _) =>
        {
            _seekTimer!.Stop();
            if (!_attached) return;
            await _music.SeekAsync(C<Slider>("PositionSlider").Value);
        };

        UpdateNavHighlight();
        UpdateQueueNav();
        UpdatePlaybackUi();
        UpdateVolumeUi(false);

        AttachedToVisualTree += (_, _) => OnAttached();
        DetachedFromVisualTree += (_, _) => OnDetached();
    }

    private T C<T>(string name) where T : Control => this.FindControl<T>(name)!;

    // ───────────────────────── 生命周期 ─────────────────────────

    private void OnAttached()
    {
        if (_attached) return;
        _attached = true;
        ModTheme.ThemeChanged += OnThemeChanged;
        _music.PlaybackChanged += OnMusicPlaybackChanged;
        _music.QueueChanged += OnMusicQueueChanged;
        _music.FavoritesChanged += OnMusicFavoritesChanged;

        UpdateNavHighlight();
        UpdateQueueNav();
        UpdatePlaybackUi();

        if (_music.IsReady)
        {
            _ = LoadDiscoverAsync();
            return;
        }
        _ = StartBackendAsync();
    }

    private void OnDetached()
    {
        if (!_attached) return;
        _attached = false;
        ModTheme.ThemeChanged -= OnThemeChanged;
        _music.PlaybackChanged -= OnMusicPlaybackChanged;
        _music.QueueChanged -= OnMusicQueueChanged;
        _music.FavoritesChanged -= OnMusicFavoritesChanged;
    }

    private void OnThemeChanged(string _) => Dispatcher.UIThread.Post(() =>
    {
        if (!_attached) return;
        UpdateNavHighlight();
        UpdatePlaybackUi();
        UpdateLyricHighlight(force: true);
        RefreshRowHoverSafe();
    });

    private void RefreshRowHoverSafe()
    {
        // 悬停态在离开时已经复位；主题切换后把正在显示的卡片重新取一次主题色
        foreach (var child in C<WrapPanel>("ChartCards").Children)
            if (child is Border card) UiKit.BindBrush(card, Border.BackgroundProperty, "QaSurfaceBrush");
    }

    private void OnMusicPlaybackChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_attached) UpdatePlaybackUi();
    });

    private void OnMusicQueueChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_attached) return;
        UpdateQueueNav();
        if (_view == "queue")
        {
            var list = _music.QueueSnapshot().ToList();
            _tracks = list;
            C<TextBlock>("TracksSub").Text = ModLang.F("music.count", list.Count);
            C<TextBlock>("ViewSub").Text = ModLang.F("music.count", list.Count);
            RebuildTrackRows();
        }
        UpdateTrackRowsHighlight();
    });

    private void OnMusicFavoritesChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_attached) return;
        RefreshFavIcons();
        if (_view == "favorites")
        {
            var list = _music.Favorites.ToList();
            _tracks = list;
            C<TextBlock>("TracksSub").Text = ModLang.F("music.count", list.Count);
            C<TextBlock>("ViewSub").Text = ModLang.F("music.count", list.Count);
            RebuildTrackRows();
        }
        UpdatePlaybackUi();
    });

    // ───────────────────────── 事件接线 ─────────────────────────

    private void Wire()
    {
        C<Button>("DiscoverButton").Click += (_, _) => ShowDiscover();
        C<Button>("FavoritesButton").Click += async (_, _) => await ShowFavoritesAsync();
        C<Button>("QueueNavButton").Click += (_, _) => ShowQueue();
        C<Button>("BackButton").Click += (_, _) => ShowDiscover();
        C<Button>("RefreshDiscoverButton").Click += async (_, _) => await LoadDiscoverAsync(force: true);
        C<Button>("ChartsToggleButton").Click += (_, _) => ToggleSidebarCharts();

        C<Button>("SearchButton").Click += async (_, _) => await SearchAsync();
        C<TextBox>("SearchBox").KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await SearchAsync();
        };

        C<Button>("PlayAllButton").Click += async (_, _) => await PlayAllAsync();
        C<Button>("QueueAllButton").Click += async (_, _) => await QueueAllAsync();

        C<Border>("PlayerCover").PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(C<Border>("PlayerCover")).Properties.IsLeftButtonPressed)
                SetLyricsOpen(!_lyricsOpen);
        };
        C<Button>("PlayerFavButton").Click += async (_, _) => await ToggleFavAsync(_music.Current);
        C<Button>("PlayButton").Click += async (_, _) => await _music.TogglePlayPauseAsync();
        C<Button>("PrevButton").Click += async (_, _) => await _music.PrevAsync();
        C<Button>("NextButton").Click += async (_, _) => await _music.NextAsync();
        C<Button>("ModeButton").Click += (_, _) =>
        {
            _music.CycleMode();
            UpdateModeUi();
        };
        C<Button>("QualityButton").Click += async (_, _) =>
        {
            await _music.CycleQualityAsync();
            UpdateQualityUi();
        };
        C<Button>("LyricsButton").Click += (_, _) => SetLyricsOpen(!_lyricsOpen);
        C<Button>("CloseLyricsButton").Click += (_, _) => SetLyricsOpen(false);
        C<Button>("VolumeButton").Click += async (_, _) => await ToggleMuteAsync();

        var slider = C<Slider>("PositionSlider");
        slider.AddHandler(PointerPressedEvent, (_, _) => { _sliderInteracting = true; _seekTimer.Stop(); },
            RoutingStrategies.Tunnel, handledEventsToo: true);
        slider.AddHandler(PointerReleasedEvent, (_, _) => { _sliderInteracting = false; },
            RoutingStrategies.Tunnel, handledEventsToo: true);
        slider.PointerCaptureLost += (_, _) => _sliderInteracting = false;
        slider.ValueChanged += OnPositionSliderChanged;

        C<Slider>("VolumeSlider").ValueChanged += OnVolumeSliderChanged;

        C<Button>("StateRetryButton").Click += async (_, _) =>
        {
            _music.ResetStartState();
            await StartBackendAsync();
        };
        C<Button>("StateInstallJavaButton").Click += async (_, _) => await InstallJavaAsync();
    }

    // ───────────────────────── 后端状态 ─────────────────────────

    private void ShowState(string title, string sub, bool indeterminate, bool progressVisible,
        bool showInstall, bool showRetry)
    {
        C<Grid>("StatePanel").IsVisible = true;
        C<TextBlock>("StateTitle").Text = title;
        C<TextBlock>("StateSub").Text = sub;
        var bar = C<ProgressBar>("StateProgress");
        bar.IsVisible = progressVisible;
        bar.IsIndeterminate = indeterminate;
        if (indeterminate) bar.Value = 0;
        var install = C<Button>("StateInstallJavaButton");
        install.IsVisible = showInstall;
        install.IsEnabled = !_javaInstalling;
        C<Button>("StateRetryButton").IsVisible = showRetry;
        C<Button>("StateRetryButton").IsEnabled = true;
    }

    private void HideState() => C<Grid>("StatePanel").IsVisible = false;

    private async Task StartBackendAsync()
    {
        ShowState(ModLang.T("music.state.starting"), ModLang.T("music.state.startingSub"),
            indeterminate: true, progressVisible: true, showInstall: false, showRetry: false);

        var result = await _music.EnsureStartedAsync(text => Dispatcher.UIThread.Post(() =>
        {
            if (!_attached) return;
            if (C<Grid>("StatePanel").IsVisible)
                C<TextBlock>("StateSub").Text = text;
        }));
        if (!_attached) return;

        if (result.Ok)
        {
            HideState();
            UpdateQueueNav();
            UpdatePlaybackUi();
            await LoadDiscoverAsync(force: _charts.Count == 0);
            if (_view == "favorites") await ShowFavoritesAsync();
        }
        else if (result.Message == "NEED_JAVA")
        {
            ShowJavaMissing();
        }
        else
        {
            ShowState(ModLang.T("music.state.fail"), result.Message,
                indeterminate: false, progressVisible: false, showInstall: false, showRetry: true);
        }
    }

    private void ShowJavaMissing()
    {
        var cfg = ModServices.Shared.Config;
        var java = ModJava.Detect(cfg.GameRoot, cfg.JavaPath);
        var best = java.FirstOrDefault();
        var sub = best is null
            ? ModLang.T("music.java.none")
            : ModLang.F("music.java.tooLow", best.Major);
        ShowState(ModLang.T("music.java.title"), sub,
            indeterminate: false, progressVisible: false, showInstall: true, showRetry: true);
    }

    private async Task InstallJavaAsync()
    {
        if (_javaInstalling) return;
        _javaInstalling = true;
        var preset = ModJavaPresets.All.First(p => p.Feature == 21);
        C<Button>("StateInstallJavaButton").IsEnabled = false;
        C<Button>("StateRetryButton").IsVisible = false;
        C<TextBlock>("StateTitle").Text = ModLang.T("music.java.installing");
        C<TextBlock>("StateSub").Text = ModLang.T("music.java.installingSub");
        var bar = C<ProgressBar>("StateProgress");
        bar.IsVisible = true;
        bar.IsIndeterminate = false;
        bar.Value = 0;

        var result = await ModJavaPresets.InstallAsync(ModServices.Shared.Config, preset, text =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!_attached) return;
                C<TextBlock>("StateSub").Text = text;
                var m = Regex.Match(text, @"(\d+)\s*%");
                if (m.Success && int.TryParse(m.Groups[1].Value, out var pct)) bar.Value = pct;
            }));

        _javaInstalling = false;
        if (!_attached) return;
        if (result.Ok)
        {
            ModNotify.Success(ModLang.T("music.java.installed"), preset.Title);
            _music.ResetStartState();
            await StartBackendAsync();
        }
        else
        {
            ShowState(ModLang.T("music.java.installFail"), result.Message,
                indeterminate: false, progressVisible: false, showInstall: true, showRetry: true);
        }
    }

    // ───────────────────────── 发现页 ─────────────────────────

    private void ShowDiscover()
    {
        _view = "discover";
        _tracks = new List<MusicTrack>();
        _viewToken++;
        C<StackPanel>("DiscoverView").IsVisible = true;
        C<StackPanel>("TrackListView").IsVisible = false;
        C<Button>("BackButton").IsVisible = false;
        C<TextBlock>("ViewTitle").Text = ModLang.T("music.view.discover");
        C<TextBlock>("ViewSub").Text = _charts.Count > 0
            ? ModLang.F("music.discover.subCount", _charts.Count)
            : ModLang.T("music.view.discoverSub");
        C<ScrollViewer>("MainScroll").Offset = new Vector(0, 0);
        UpdateNavHighlight();
        if (!_discoverLoaded || _charts.Count == 0) _ = LoadDiscoverAsync();
    }

    private async Task LoadDiscoverAsync(bool force = false)
    {
        if (_discoverLoaded && !force && _charts.Count > 0) return;
        if (!_music.IsReady) return;

        var status = C<TextBlock>("ChartsStatus");
        var hasCards = _charts.Count > 0;
        if (!hasCards || force)
        {
            status.IsVisible = true;
            status.Text = ModLang.T("music.discover.loadingCharts");
        }

        var chartsTask = _music.ChartsAsync();
        var hotTask = _music.HotAsync();
        var favTask = _music.LoadFavoritesAsync();

        try
        {
            var charts = await chartsTask;
            if (!_attached) return;
            _charts = charts;
            _discoverLoaded = true;
            BuildChartCards();
            BuildSidebarCharts();
            status.IsVisible = charts.Count == 0;
            status.Text = ModLang.T("music.discover.chartsEmpty");
            if (_view == "discover")
                C<TextBlock>("ViewSub").Text = ModLang.F("music.discover.subCount", charts.Count);
        }
        catch (Exception ex)
        {
            if (!_attached) return;
            status.IsVisible = true;
            status.Text = ModLang.F("music.discover.chartsFail", ex.Message);
        }

        try
        {
            var hot = await hotTask;
            if (_attached && hot.Count > 0) BuildHotChips(hot);
        }
        catch
        {
            // 热搜拿不到就不显示，不影响其它功能
        }

        try { await favTask; } catch { /* 收藏稍后重试 */ }
    }

    private void BuildHotChips(List<string> words)
    {
        var host = C<WrapPanel>("HotChips");
        host.Children.Clear();
        foreach (var word in words.Take(14))
        {
            var text = word;
            var btn = new Button
            {
                Content = word,
                Theme = (ControlTheme?)Application.Current?.FindResource("QaMusicChip"),
                Margin = new Thickness(0, 0, 8, 8),
            };
            btn.Click += async (_, _) =>
            {
                C<TextBox>("SearchBox").Text = text;
                await SearchAsync();
            };
            host.Children.Add(btn);
        }
    }

    private void BuildChartCards()
    {
        var host = C<WrapPanel>("ChartCards");
        host.Children.Clear();
        foreach (var chart in _charts.Take(12))
            host.Children.Add(BuildChartCard(chart));
    }

    private Border BuildChartCard(MusicChart chart)
    {
        var img = new Image { Stretch = Stretch.UniformToFill, IsVisible = false };
        var icon = new Viewbox
        {
            Width = 42,
            Height = 42,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas
            {
                Width = 24,
                Height = 24,
                Children = { AccentPath(BarsPath, 2.2) },
            },
        };
        var coverGrid = new Grid();
        coverGrid.Children.Add(icon);
        coverGrid.Children.Add(img);
        var cover = new Border
        {
            Width = 150,
            Height = 150,
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Background = ModTheme.BrushResource("QaAccentDimBrush", "#E7E9EB"),
            Child = coverGrid,
        };
        if (!string.IsNullOrWhiteSpace(chart.Cover)) _ = LoadCoverIntoAsync(chart.Cover, 300, img, icon);

        var name = new TextBlock
        {
            Text = chart.Name,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        UiKit.BindBrush(name, TextBlock.ForegroundProperty, "QaTextBrush");
        var count = new TextBlock
        {
            Text = ModLang.F("music.chart.count", chart.Count),
            FontSize = 11,
        };
        UiKit.BindBrush(count, TextBlock.ForegroundProperty, "QaMutedBrush");

        var stack = new StackPanel
        {
            Spacing = 7,
            Children = { cover, name, count },
        };

        var card = new Border
        {
            Width = 172,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = new Thickness(10, 10, 10, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = stack,
        };
        UiKit.BindBrush(card, Border.BackgroundProperty, "QaSurfaceBrush");
        UiKit.BindBrush(card, Border.BorderBrushProperty, "QaLineBrush");
        card.PointerEntered += (_, _) =>
        {
            card.Background = ModTheme.BrushResource("QaHoverBrush", "#F0F0F0");
            card.BorderBrush = ModTheme.BrushResource("QaAccentBrush", "#2B2F33");
        };
        card.PointerExited += (_, _) =>
        {
            UiKit.BindBrush(card, Border.BackgroundProperty, "QaSurfaceBrush");
            UiKit.BindBrush(card, Border.BorderBrushProperty, "QaLineBrush");
        };
        card.PointerPressed += async (_, e) =>
        {
            if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) await OpenChartAsync(chart);
        };
        return card;
    }

    private void ToggleSidebarCharts()
    {
        _sidebarChartsCollapsed = !_sidebarChartsCollapsed;
        C<StackPanel>("ChartsPanel").IsVisible = !_sidebarChartsCollapsed;
        C<Path>("ChartsChevron").RenderTransform = new RotateTransform(_sidebarChartsCollapsed ? -90 : 0);
    }

    private void BuildSidebarCharts()
    {
        var host = C<StackPanel>("ChartsPanel");
        host.Children.Clear();
        if (_charts.Count == 0)
        {
            var hint = new TextBlock
            {
                Text = ModLang.T("music.sidebar.chartsEmpty"),
                FontSize = 11.5,
                Margin = new Thickness(10, 2, 6, 2),
                TextWrapping = TextWrapping.Wrap,
            };
            UiKit.BindBrush(hint, TextBlock.ForegroundProperty, "QaMutedBrush");
            host.Children.Add(hint);
            return;
        }
        foreach (var chart in _charts)
            host.Children.Add(BuildSidebarChart(chart));
    }

    private Control BuildSidebarChart(MusicChart chart)
    {
        var img = new Image { Stretch = Stretch.UniformToFill, IsVisible = false };
        var icon = new Viewbox
        {
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { AccentPath(BarsPath, 2.4) } },
        };
        var coverGrid = new Grid();
        coverGrid.Children.Add(icon);
        coverGrid.Children.Add(img);
        var cover = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true,
            Background = ModTheme.BrushResource("QaAccentDimBrush", "#E7E9EB"),
            Child = coverGrid,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrWhiteSpace(chart.Cover)) _ = LoadCoverIntoAsync(chart.Cover, 120, img, icon);

        var name = new TextBlock
        {
            Text = chart.Name,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        UiKit.BindBrush(name, TextBlock.ForegroundProperty, "QaTextDimBrush");

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 9,
            Margin = new Thickness(6, 4, 4, 4),
        };
        Grid.SetColumn(name, 1);
        grid.Children.Add(cover);
        grid.Children.Add(name);

        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        row.PointerEntered += (_, _) => row.Background = ModTheme.BrushResource("QaHoverBrush", "#F0F0F0");
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.PointerPressed += async (_, e) =>
        {
            if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) await OpenChartAsync(chart);
        };
        return row;
    }

    private async Task OpenChartAsync(MusicChart chart)
    {
        var token = ShowTrackView("chart", chart.Name, ModLang.T("music.loading"),
            new List<MusicTrack>(), chart.Cover, emptyText: ModLang.T("music.loading"));
        try
        {
            var tracks = await _music.ChartTracksAsync(chart.Id);
            if (!_attached || token != _viewToken) return;
            ShowTrackView("chart", chart.Name, ModLang.F("music.chart.sub", tracks.Count), tracks, chart.Cover,
                emptyText: ModLang.T("music.empty.chart"));
        }
        catch (Exception ex)
        {
            if (!_attached || token != _viewToken) return;
            ShowTrackView("chart", chart.Name, ModLang.T("music.err.loadFail"), new List<MusicTrack>(), chart.Cover,
                emptyText: ModLang.T("music.empty.loadFail"));
            ModNotify.Error(ModLang.T("music.toast.loadFail"), ex.Message);
        }
    }

    // ───────────────────────── 列表视图 ─────────────────────────

    private int ShowTrackView(string view, string title, string sub, List<MusicTrack> tracks, string cover,
        string? hint = null, string? emptyText = null)
    {
        _view = view;
        _tracks = new List<MusicTrack>(tracks);
        _emptyTextOverride = emptyText;
        _searchCover = cover;
        var token = ++_viewToken;

        C<StackPanel>("DiscoverView").IsVisible = false;
        C<StackPanel>("TrackListView").IsVisible = true;
        C<Button>("BackButton").IsVisible = true;

        C<TextBlock>("ViewTitle").Text = title;
        C<TextBlock>("ViewSub").Text = sub;
        C<TextBlock>("TracksTitle").Text = title;
        C<TextBlock>("TracksSub").Text = sub;
        var hintBlock = C<TextBlock>("TracksHint");
        hintBlock.IsVisible = !string.IsNullOrWhiteSpace(hint);
        hintBlock.Text = hint ?? "";

        var img = C<Image>("TracksCoverImage");
        var icon = C<Viewbox>("TracksCoverIcon");
        if (string.IsNullOrWhiteSpace(cover))
        {
            img.IsVisible = false;
            img.Source = null;
            icon.IsVisible = true;
        }
        else
        {
            img.IsVisible = false;
            icon.IsVisible = true;
            _ = LoadViewCoverAsync(cover, token);
        }

        RebuildTrackRows();
        UpdateNavHighlight();
        C<ScrollViewer>("MainScroll").Offset = new Vector(0, 0);
        return token;
    }

    private async Task LoadViewCoverAsync(string cover, int token)
    {
        var bmp = await _music.LoadCoverAsync(cover, 300);
        if (!_attached || token != _viewToken || bmp is null) return;
        var img = C<Image>("TracksCoverImage");
        img.Source = bmp;
        img.IsVisible = true;
        C<Viewbox>("TracksCoverIcon").IsVisible = false;
    }

    private async Task SearchAsync()
    {
        var box = C<TextBox>("SearchBox");
        var kw = box.Text?.Trim() ?? "";
        if (kw.Length == 0)
        {
            box.Focus();
            return;
        }

        var token = ShowTrackView("search", ModLang.T("music.view.search"),
            ModLang.F("music.search.loading", kw), new List<MusicTrack>(), "",
            emptyText: ModLang.T("music.loading"));
        try
        {
            var tracks = await _music.SearchAsync(kw);
            if (!_attached || token != _viewToken) return;
            ShowTrackView("search", ModLang.T("music.view.search"),
                ModLang.F("music.search.sub", kw, tracks.Count), tracks, "",
                emptyText: ModLang.T("music.empty.search"));
        }
        catch (Exception ex)
        {
            if (!_attached || token != _viewToken) return;
            ShowTrackView("search", ModLang.T("music.view.search"), ModLang.T("music.err.loadFail"),
                new List<MusicTrack>(), "", emptyText: ModLang.T("music.empty.loadFail"));
            ModNotify.Error(ModLang.T("music.toast.searchFail"), ex.Message);
        }
    }

    private async Task ShowFavoritesAsync()
    {
        var list = _music.Favorites.ToList();
        ShowTrackView("favorites", ModLang.T("music.view.favorites"), ModLang.F("music.count", list.Count),
            list, "", emptyText: ModLang.T("music.empty.fav"));
        try
        {
            await _music.LoadFavoritesAsync();
        }
        catch
        {
            // 用缓存列表兜底
        }
    }

    private void ShowQueue()
    {
        var list = _music.QueueSnapshot().ToList();
        ShowTrackView("queue", ModLang.T("music.view.queue"), ModLang.F("music.count", list.Count),
            list, "", emptyText: ModLang.T("music.empty.queue"));
    }

    private void RebuildTrackRows()
    {
        _rowRefs.Clear();
        var host = C<StackPanel>("TrackRows");
        host.Children.Clear();
        var favView = _view == "favorites";
        var queueView = _view == "queue";

        var empty = C<TextBlock>("TracksEmpty");
        if (_tracks.Count == 0)
        {
            empty.IsVisible = true;
            empty.Text = _emptyTextOverride ?? ModLang.T("music.empty.generic");
            C<Button>("PlayAllButton").IsEnabled = false;
            C<Button>("QueueAllButton").IsEnabled = false;
            return;
        }

        empty.IsVisible = false;
        C<Button>("PlayAllButton").IsEnabled = true;
        C<Button>("QueueAllButton").IsEnabled = !queueView;

        for (var i = 0; i < _tracks.Count; i++)
            host.Children.Add(BuildTrackRow(_tracks[i], i, favView, queueView));

        UpdateTrackRowsHighlight();
    }

    private Border BuildTrackRow(MusicTrack track, int index, bool favView, bool queueView)
    {
        // 序号 / 正在播放标
        var indexText = new TextBlock
        {
            Text = (index + 1).ToString(),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        UiKit.BindBrush(indexText, TextBlock.ForegroundProperty, "QaMutedBrush");
        var bars = new Viewbox
        {
            Width = 15,
            Height = 15,
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { AccentPath(BarsPath, 2.3) } },
        };
        var indexGrid = new Grid();
        indexGrid.Children.Add(indexText);
        indexGrid.Children.Add(bars);

        // 封面
        var coverImg = new Image { Stretch = Stretch.UniformToFill, IsVisible = false };
        var coverIcon = new Viewbox
        {
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { AccentPath(NotePath, 1.2, fill: true) } },
        };
        var coverGrid = new Grid();
        coverGrid.Children.Add(coverIcon);
        coverGrid.Children.Add(coverImg);
        var cover = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true,
            Background = ModTheme.BrushResource("QaAccentDimBrush", "#E7E9EB"),
            Child = coverGrid,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrWhiteSpace(track.Cover)) _ = LoadCoverIntoAsync(track.Cover, 120, coverImg, coverIcon);

        // 标题 + 歌手
        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(track.Name) ? ModLang.T("music.unknownTitle") : track.Name,
            FontSize = 13.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        UiKit.BindBrush(title, TextBlock.ForegroundProperty, "QaTextBrush");
        var artist = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(track.Artist) ? ModLang.T("music.unknownArtist") : track.Artist,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            Margin = new Thickness(0, 2, 0, 0),
        };
        UiKit.BindBrush(artist, TextBlock.ForegroundProperty, "QaMutedBrush");
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 0,
            Children = { title, artist },
        };

        // 时长
        var duration = new TextBlock
        {
            Text = ModMuonium.FormatTime(track.DurationMs / 1000.0),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextAlignment = TextAlignment.Right,
            MinWidth = 38,
            Margin = new Thickness(4, 0, 6, 0),
        };
        UiKit.BindBrush(duration, TextBlock.ForegroundProperty, "QaMutedBrush");

        // 收藏
        var favPath = new Path
        {
            Data = Geometry.Parse(HeartPath),
            StrokeThickness = 1.8,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform,
            Width = 16,
            Height = 16,
        };
        ApplyHeart(favPath, _music.IsFavorite(track.Id));
        var favBtn = new Button
        {
            Theme = (ControlTheme?)Application.Current?.FindResource("QaIconButton"),
            Width = 30,
            Height = 30,
            Content = favPath,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = !queueView,
        };
        ToolTip.SetTip(favBtn, ModLang.T("music.fav.toggle"));
        favBtn.Click += async (_, _) => await ToggleFavAsync(track);

        // 加入队列 / 从队列移除
        Button actionBtn;
        if (queueView)
        {
            actionBtn = new Button
            {
                Theme = (ControlTheme?)Application.Current?.FindResource("QaIconButton"),
                Width = 30,
                Height = 30,
                VerticalAlignment = VerticalAlignment.Center,
                Content = MakeStrokeIcon("M6.4 6.4 L17.6 17.6 M17.6 6.4 L6.4 17.6", "QaMutedBrush", 1.8),
            };
            ToolTip.SetTip(actionBtn, ModLang.T("music.queue.remove"));
            actionBtn.Click += async (_, _) =>
            {
                await _music.RemoveFromQueueAsync(index);
            };
        }
        else
        {
            actionBtn = new Button
            {
                Theme = (ControlTheme?)Application.Current?.FindResource("QaIconButton"),
                Width = 30,
                Height = 30,
                VerticalAlignment = VerticalAlignment.Center,
                Content = MakeStrokeIcon("M12 5 V19 M5 12 H19", "QaTextDimBrush", 1.8),
            };
            ToolTip.SetTip(actionBtn, ModLang.T("music.queue.add"));
            actionBtn.Click += async (_, _) =>
            {
                var added = await _music.EnqueueAsync(track);
                ModNotify.Info(added ? ModLang.T("music.toast.queued") : ModLang.T("music.toast.alreadyQueued"), track.Name);
            };
        }

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("30,50,*,Auto,Auto,Auto"),
            ColumnSpacing = 8,
            Height = 56,
        };
        Grid.SetColumn(cover, 1);
        Grid.SetColumn(textStack, 2);
        Grid.SetColumn(duration, 3);
        Grid.SetColumn(favBtn, 4);
        Grid.SetColumn(actionBtn, 5);
        grid.Children.Add(indexGrid);
        grid.Children.Add(cover);
        grid.Children.Add(textStack);
        grid.Children.Add(duration);
        grid.Children.Add(favBtn);
        grid.Children.Add(actionBtn);

        var row = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 0, 6, 0),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        row.PointerEntered += (_, _) => row.Background = ModTheme.BrushResource("QaHoverBrush", "#F0F0F0");
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.PointerPressed += async (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            if (e.Source is Visual source &&
                (source is Button || source.FindAncestorOfType<Button>(includeSelf: true) is not null))
                return;
            if (index < 0 || index >= _tracks.Count) return;
            await _music.PlayQueueAsync(_tracks.ToArray(), index);
        };

        _rowRefs.Add(new TrackRowRef
        {
            Track = track,
            Index = indexText,
            PlayMark = bars,
            Title = title,
            FavPath = favPath,
        });
        return row;
    }

    private void UpdateTrackRowsHighlight()
    {
        var cur = _music.Current;
        foreach (var row in _rowRefs)
        {
            var on = cur is not null && cur.Id == row.Track.Id;
            row.Index.IsVisible = !on;
            row.PlayMark.IsVisible = on;
            UiKit.BindBrush(row.Title, TextBlock.ForegroundProperty, on ? "QaAccentBrush" : "QaTextBrush");
        }
    }

    private void RefreshFavIcons()
    {
        foreach (var row in _rowRefs) ApplyHeart(row.FavPath, _music.IsFavorite(row.Track.Id));
        var cur = _music.Current;
        var heart = this.FindControl<Path>("PlayerFavIcon");
        if (heart is not null) ApplyHeart(heart, cur is not null && _music.IsFavorite(cur.Id));
    }

    private async Task PlayAllAsync()
    {
        if (_tracks.Count == 0) return;
        await _music.PlayQueueAsync(_tracks.ToArray(), 0);
    }

    private async Task QueueAllAsync()
    {
        if (_tracks.Count == 0) return;
        var added = 0;
        foreach (var track in _tracks)
            if (await _music.EnqueueAsync(track)) added++;
        if (added > 0) ModNotify.Success(ModLang.F("music.toast.queuedMany", added), "");
        else ModNotify.Info(ModLang.T("music.toast.alreadyQueuedAll"), "");
    }

    private async Task ToggleFavAsync(MusicTrack? track)
    {
        if (track is null) return;
        try
        {
            var fav = await _music.ToggleFavoriteAsync(track);
            ModNotify.Success(fav ? ModLang.T("music.toast.faved") : ModLang.T("music.toast.unfaved"), track.Name);
        }
        catch (Exception ex)
        {
            ModNotify.Error(ModLang.T("music.toast.favFail"), ex.Message);
        }
    }

    // ───────────────────────── 播放条 ─────────────────────────

    private void UpdatePlaybackUi()
    {
        var cur = _music.Current;
        var state = _music.PlayerState;
        var playing = state is "playing" or "loading";
        C<Viewbox>("PlayIcon").IsVisible = !playing;
        C<Viewbox>("PauseIcon").IsVisible = playing;
        C<Button>("PlayButton").Opacity = state == "loading" ? 0.72 : 1;

        var trackId = cur?.Id ?? -1;
        if (trackId != _uiTrackId)
        {
            _uiTrackId = trackId;
            C<TextBlock>("PlayerTitle").Text = cur?.Name ?? ModLang.T("music.now.none");
            C<TextBlock>("PlayerArtist").Text = cur is null
                ? ModLang.T("music.now.noneSub")
                : (string.IsNullOrWhiteSpace(cur.Artist) ? ModLang.T("music.unknownArtist") : cur.Artist);
            C<TextBlock>("LyricsTitle").Text = cur?.Name ?? ModLang.T("music.now.none");
            C<TextBlock>("LyricsArtist").Text = cur?.Artist ?? "";
            _ = LoadTrackCoversAsync(cur);
            _ = LoadLyricsAsync(cur);
            UpdateTrackRowsHighlight();
        }

        ApplyHeart(C<Path>("PlayerFavIcon"), cur is not null && _music.IsFavorite(cur.Id));

        var dur = _music.DurationSeconds > 0 ? _music.DurationSeconds : (cur?.DurationMs ?? 0) / 1000.0;
        var pos = _music.PositionSeconds;
        var slider = C<Slider>("PositionSlider");
        var interacting = _sliderInteracting || _seekTimer.IsEnabled;
        slider.IsEnabled = cur is not null && dur > 0;
        if (!interacting)
        {
            _updatingProgress = true;
            slider.Maximum = Math.Max(1, dur);
            slider.Value = Math.Clamp(pos, 0, slider.Maximum);
            _updatingProgress = false;
            C<TextBlock>("ElapsedText").Text = ModMuonium.FormatTime(pos);
        }
        C<TextBlock>("TotalText").Text = ModMuonium.FormatTime(dur);

        UpdateModeUi();
        UpdateQualityUi();
        UpdateVolumeIcon();
        UpdateLyricHighlight();
    }

    private void OnPositionSliderChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updatingProgress) return;
        C<TextBlock>("ElapsedText").Text = ModMuonium.FormatTime(e.NewValue);
        if (_music.DurationSeconds <= 0) return;
        _seekTimer.Stop();
        _seekTimer.Start();
    }

    private async void OnVolumeSliderChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updatingVolume) return;
        var v = Math.Clamp(e.NewValue / 100.0, 0, 1);
        UpdateVolumeIconFor(v);
        await _music.SetVolumeAsync(v);
    }

    private async Task ToggleMuteAsync()
    {
        if (_music.Volume > 0.001)
        {
            _mutedRestore = _music.Volume;
            await _music.SetVolumeAsync(0);
        }
        else
        {
            await _music.SetVolumeAsync(_mutedRestore > 0.01 ? _mutedRestore : 0.7);
        }
        UpdateVolumeUi(true);
    }

    private void UpdateVolumeUi(bool syncSlider)
    {
        if (syncSlider)
        {
            _updatingVolume = true;
            C<Slider>("VolumeSlider").Value = Math.Round(_music.Volume * 100);
            _updatingVolume = false;
        }
        UpdateVolumeIcon();
    }

    private void UpdateVolumeIcon()
    {
        UpdateVolumeIconFor(_music.Volume);
    }

    private void UpdateVolumeIconFor(double volume)
    {
        var path = C<Path>("VolumeIcon");
        path.Data = Geometry.Parse(volume <= 0.001
            ? "M4 9.5 H8 L13 5.5 V18.5 L8 14.5 H4 Z M16.6 9.4 L21.2 14.6 M21.2 9.4 L16.6 14.6"
            : "M4 9.5 H8 L13 5.5 V18.5 L8 14.5 H4 Z M16.5 9 A4 4 0 0 1 16.5 15 M18.8 6.6 A7.4 7.4 0 0 1 18.8 17.4");
    }

    private void UpdateModeUi()
    {
        var mode = _music.Mode;
        C<Path>("ModeIcon").Data = Geometry.Parse(mode switch
        {
            "repeat" =>
                "M17 2.5 L20.5 6 L17 9.5 M4 11 V9 A3 3 0 0 1 7 6 H20.5 M7 21.5 L3.5 18 L7 14.5 M20 13 V15 A3 3 0 0 1 17 18 H3.5 M11.2 10.5 V15",
            "shuffle" =>
                "M16 3.5 L20.5 8 L16 12.5 M4 8 H7.5 A5 5 0 0 1 12 10.5 L14 13.5 A5 5 0 0 0 18.5 16 H20.5 M16 19.5 L20.5 16 L16 12.5 M4 16 H7.5 A5 5 0 0 0 11.5 14.3 M14.5 9.7 A5 5 0 0 1 18.5 8 H20.5",
            _ =>
                "M17 2.5 L20.5 6 L17 9.5 M4 11 V9 A3 3 0 0 1 7 6 H20.5 M7 21.5 L3.5 18 L7 14.5 M20 13 V15 A3 3 0 0 1 17 18 H3.5",
        });
        ToolTip.SetTip(C<Button>("ModeButton"), ModLang.F("music.mode.tip", ModMuonium.ModeLabel(mode)));
    }

    private void UpdateQualityUi()
    {
        var q = _music.Quality;
        var label = q switch
        {
            "STANDARD" => ModLang.T("music.quality.standard"),
            "HIGHER" => ModLang.T("music.quality.higher"),
            _ => ModLang.T("music.quality.exhigh"),
        };
        var btn = C<Button>("QualityButton");
        btn.Content = label;
        ToolTip.SetTip(btn, ModLang.F("music.quality.tip", label));
    }

    private void UpdateQueueNav()
    {
        var n = _music.QueueSnapshot().Count;
        C<TextBlock>("QueueNavText").Text = n > 0
            ? ModLang.F("music.nav.queueCount", n)
            : ModLang.T("music.nav.queue");
    }

    private void UpdateNavHighlight()
    {
        var dim = ModTheme.BrushResource("QaAccentDimBrush", "#E7E9EB");
        void Set(string name, bool active)
        {
            var button = this.FindControl<Button>(name);
            if (button is null) return;
            button.Background = active ? dim : Brushes.Transparent;
            if (button.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock text)
            {
                UiKit.BindBrush(text, TextBlock.ForegroundProperty, active ? "QaAccentBrush" : "QaTextBrush");
                text.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
            }
        }
        Set("DiscoverButton", _view == "discover");
        Set("FavoritesButton", _view == "favorites");
        Set("QueueNavButton", _view == "queue");
    }

    private static void ApplyHeart(Path path, bool fav)
    {
        if (fav)
        {
            UiKit.BindBrush(path, Shape.FillProperty, "QaAccentBrush");
            UiKit.BindBrush(path, Shape.StrokeProperty, "QaAccentBrush");
        }
        else
        {
            path.ClearValue(Shape.FillProperty);
            UiKit.BindBrush(path, Shape.StrokeProperty, "QaMutedBrush");
        }
    }

    private static Path AccentPath(string data, double thickness, bool fill = false)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data),
            StrokeThickness = thickness,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform,
            Width = 24,
            Height = 24,
        };
        if (fill) UiKit.BindBrush(path, Shape.FillProperty, "QaAccentBrush");
        else UiKit.BindBrush(path, Shape.StrokeProperty, "QaAccentBrush");
        return path;
    }

    private static Control MakeStrokeIcon(string data, string brushKey, double thickness)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data),
            StrokeThickness = thickness,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform,
            Width = 15,
            Height = 15,
        };
        UiKit.BindBrush(path, Shape.StrokeProperty, brushKey);
        return new Viewbox
        {
            Width = 15,
            Height = 15,
            Child = new Canvas { Width = 24, Height = 24, Children = { path } },
        };
    }

    private async Task LoadCoverIntoAsync(string cover, int size, Image img, Viewbox icon)
    {
        var bmp = await _music.LoadCoverAsync(cover, size);
        if (bmp is null) return;
        img.Source = bmp;
        img.IsVisible = true;
        icon.IsVisible = false;
    }

    private async Task LoadTrackCoversAsync(MusicTrack? cur)
    {
        var token = ++_coverToken;
        var ambient = C<Image>("AmbientImage");
        var playerImg = C<Image>("PlayerCoverImage");
        var playerIcon = C<Viewbox>("PlayerCoverIcon");
        var lyricImg = C<Image>("LyricsCoverImage");
        var lyricIcon = C<Viewbox>("LyricsCoverIcon");

        if (cur is null || string.IsNullOrWhiteSpace(cur.Cover))
        {
            ambient.IsVisible = false;
            ambient.Source = null;
            playerImg.IsVisible = false;
            playerImg.Source = null;
            playerIcon.IsVisible = true;
            lyricImg.IsVisible = false;
            lyricImg.Source = null;
            lyricIcon.IsVisible = true;
            return;
        }

        var smallTask = _music.LoadCoverAsync(cur.Cover, 120);
        var bigTask = _music.LoadCoverAsync(cur.Cover, 500);

        var small = await smallTask;
        if (!_attached || token != _coverToken) return;
        playerImg.Source = small;
        playerImg.IsVisible = small is not null;
        playerIcon.IsVisible = small is null;

        var big = await bigTask;
        if (!_attached || token != _coverToken) return;
        ambient.Source = big;
        ambient.IsVisible = big is not null;
        lyricImg.Source = big;
        lyricImg.IsVisible = big is not null;
        lyricIcon.IsVisible = big is null;
    }

    // ───────────────────────── 歌词 ─────────────────────────

    private void SetLyricsOpen(bool open)
    {
        _lyricsOpen = open;
        C<Grid>("LyricsOverlay").IsVisible = open;
        if (!open) return;
        UpdateLyricHighlight(force: true);
        if (_activeLyric >= 0) ScrollToLyric(_activeLyric);
    }

    private async Task LoadLyricsAsync(MusicTrack? cur)
    {
        var token = ++_lyricToken;
        _lyrics = new List<LyricLine>();
        _lyricRefs.Clear();
        _activeLyric = -1;
        var panel = C<StackPanel>("LyricsPanel");
        panel.Children.Clear();
        var empty = C<TextBlock>("LyricsEmpty");
        var scroll = C<ScrollViewer>("LyricsScroll");

        if (cur is null)
        {
            empty.Text = ModLang.T("music.lyric.none");
            empty.IsVisible = true;
            scroll.IsVisible = false;
            return;
        }

        empty.Text = ModLang.T("music.lyric.loading");
        empty.IsVisible = true;
        scroll.IsVisible = false;

        try
        {
            var (lrc, tlrc) = await _music.LyricAsync(cur.Id);
            if (!_attached || token != _lyricToken) return;
            var lines = ModMuonium.ParseLyrics(lrc, tlrc);
            _lyrics = lines;
            if (lines.Count == 0)
            {
                empty.Text = ModLang.T("music.lyric.none");
                empty.IsVisible = true;
                scroll.IsVisible = false;
                return;
            }
            empty.IsVisible = false;
            scroll.IsVisible = true;
            BuildLyricLines(lines);
            UpdateLyricHighlight(force: true);
        }
        catch
        {
            if (!_attached || token != _lyricToken) return;
            empty.Text = ModLang.T("music.lyric.fail");
            empty.IsVisible = true;
            scroll.IsVisible = false;
        }
    }

    private void BuildLyricLines(List<LyricLine> lines)
    {
        var panel = C<StackPanel>("LyricsPanel");
        panel.Children.Clear();
        _lyricRefs.Clear();
        foreach (var line in lines)
        {
            var main = new TextBlock
            {
                Text = line.Text,
                FontSize = 15,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 23,
            };
            var trans = new TextBlock
            {
                Text = line.Translation,
                FontSize = 11.8,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0),
                IsVisible = !string.IsNullOrWhiteSpace(line.Translation),
            };
            var stack = new StackPanel
            {
                Children = { main, trans },
                Margin = new Thickness(2, 0, 2, 0),
            };
            var holder = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 7, 10, 7),
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = stack,
            };
            var at = line.Time;
            holder.PointerPressed += async (_, e) =>
            {
                if (e.GetCurrentPoint(holder).Properties.IsLeftButtonPressed)
                    await _music.SeekAsync(at);
            };
            panel.Children.Add(holder);
            _lyricRefs.Add(new LyricLineRef { Line = line, Main = main, Trans = trans });
        }
    }

    private void UpdateLyricHighlight(bool force = false)
    {
        if (_lyricRefs.Count == 0 || _lyrics.Count == 0) return;
        var pos = _music.PositionSeconds;
        var idx = -1;
        for (var i = 0; i < _lyrics.Count; i++)
        {
            if (_lyrics[i].Time <= pos + 0.2) idx = i;
            else break;
        }
        if (idx == _activeLyric && !force) return;
        _activeLyric = idx;

        var accent = ModTheme.BrushResource("QaAccentBrush", "#2B2F33");
        var dim = ModTheme.BrushResource("QaTextDimBrush", "#3D3D3D");
        var muted = ModTheme.BrushResource("QaMutedBrush", "#6B7280");
        for (var i = 0; i < _lyricRefs.Count; i++)
        {
            var r = _lyricRefs[i];
            var on = i == idx;
            r.Main.FontSize = on ? 19 : 15;
            r.Main.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            r.Main.Foreground = on ? accent : dim;
            r.Trans.FontSize = on ? 12.8 : 11.8;
            r.Trans.Foreground = on ? dim : muted;
        }
        if (idx >= 0 && _lyricsOpen) ScrollToLyric(idx);
    }

    private void ScrollToLyric(int idx)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_lyricsOpen || idx < 0 || idx >= _lyricRefs.Count) return;
            var scroll = C<ScrollViewer>("LyricsScroll");
            var main = _lyricRefs[idx].Main;
            var top = main.TranslatePoint(new Point(0, 0), scroll);
            if (top is null) return;
            var viewport = scroll.Bounds.Height;
            if (viewport <= 1) return;
            var contentHeight = C<StackPanel>("LyricsPanel").Bounds.Height + 86;
            var target = scroll.Offset.Y + top.Value.Y - viewport * 0.38;
            target = Math.Clamp(target, 0, Math.Max(0, contentHeight - viewport));
            scroll.Offset = new Vector(0, target);
        }, DispatcherPriority.Background);
    }
}
