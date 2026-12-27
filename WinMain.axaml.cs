using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace Qingyao;

/// <summary>页面切到前台时需要刷新的约定（账户/版本列表会变）。</summary>
public interface IRefreshablePage
{
    void OnShown();
}

/// <summary>能压在主窗口里显示的浮出页面（实例选择 / 实例设置 / 登录都是这类，不另开窗口）。</summary>
public interface IBuiltinModal
{
    void Cancel();
}

public partial class WinMain : Window
{
    private sealed class NavItem
    {
        public required Button Button { get; init; }
        public required Border Underline { get; init; }
        public required Func<Control> Factory { get; init; }
        public Control? Page { get; set; }
    }

    private readonly Dictionary<string, NavItem> _nav = new();
    private readonly ModServices _services = ModServices.Shared;
    private string _current = "";
    private readonly DateTime _openedAt = DateTime.Now;

    public WinMain()
    {
        AvaloniaXamlLoader.Load(this);
        Title = "Qingyao";

        // 恢复上次窗口大小（写回 config.json 的 ui.window_*）
        var size = _services.Config.WindowSize;
        Width = size.Width;
        Height = size.Height;
        Closing += (_, _) =>
        {
            var state = WindowState;
            if (state == WindowState.Normal)
                _services.Config.WindowSize = (Bounds.Width, Bounds.Height);
            _services.Config.Save();
        };

        // 选中版本的隔离目录先备好（首次会从启动器文件夹播种一次 mods / config / 存档）
        ModInstance.EnsureCurrent(_services.Config);

        var navBar = this.FindControl<StackPanel>("NavBar")!;
        var brandBox = this.FindControl<StackPanel>("BrandBox")!;
        var rightBox = this.FindControl<TextBlock>("HeaderStatus")?.Parent as Control;

        // macOS 的交通灯按钮画在窗口左上，留出空位；Windows 的原生按钮在右上
        brandBox.Margin = new Thickness(OperatingSystem.IsMacOS() ? 82 : 16, 0, 0, 0);
        if (OperatingSystem.IsWindows() && rightBox is not null)
            rightBox.Margin = new Thickness(0, 0, 140, 0);

        AddNav(navBar, "home", "首页 / 启动", () => new PageLaunchHome());
        AddNav(navBar, "versions", "游戏版本下载", () => new PageDownloadVersion());
        AddNav(navBar, "music", "音乐", () => new PageOtherPlaceholder("音乐", "背景音乐页面还没有迁移到 Avalonia 版本。"));
        AddNav(navBar, "settings", "设置", () => new PageSetup());

        Navigate("home");

        // 浮出层里按 Esc 收起（键盘事件落在窗口上，不依赖子控件焦点）
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (this.FindControl<ContentControl>("ModalHost")?.Content is IBuiltinModal modal)
            {
                modal.Cancel();
                e.Handled = true;
                return;
            }
            if (this.FindControl<ContentControl>("PageHost")?.Content is IBuiltinModal full)
            {
                full.Cancel();
                e.Handled = true;
            }
        };

        _services.Game.Exited += code =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                SetHeaderStatus(code == 0 ? "游戏已退出" : $"游戏已退出（退出码 {code}）"));
        };
        ModTheme.ThemeChanged += _ => Dispatcher.UIThread.Post(ApplyNavColors);

        SetupDropTarget();

        // 从命令行 / 拖到程序图标上启动时，直接进识别流程
        if (!string.IsNullOrWhiteSpace(Program.StartupPackPath))
        {
            var startup = Program.StartupPackPath!;
            Dispatcher.UIThread.Post(async () => await HandleDroppedPathAsync(startup));
        }
        _services.Game.LogReceived += _ =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_services.Game.IsRunning) SetHeaderStatus("游戏运行中");
            });
        };
    }

    // ---------- 拖拽安装：把整合包 / 模组拖到窗口上就装（PCL 同款） ----------

    private void SetupDropTarget()
    {
        var icon = this.FindControl<Image>("DropIcon");
        if (icon is not null) icon.Source = ModIcons.Load("block_grass_hero");

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragOverEvent);
        AddHandler(DragDrop.DragOverEvent, OnDragOverEvent);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeaveEvent);
        AddHandler(DragDrop.DropEvent, OnDropEvent);
    }

    private static string? FirstDroppedPath(DragEventArgs e)
    {
        try
        {
            return e.DataTransfer?.TryGetFiles()?
                .Select(item => item.TryGetLocalPath())
                .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        }
        catch
        {
            return null;
        }
    }

    private void OnDragOverEvent(object? sender, DragEventArgs e)
    {
        var path = FirstDroppedPath(e);
        if (string.IsNullOrWhiteSpace(path))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        var supported = ext is ".zip" or ".mrpack" or ".jar" || Directory.Exists(path);
        e.DragEffects = supported ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        var title = this.FindControl<TextBlock>("DropTitle");
        var sub = this.FindControl<TextBlock>("DropSub");
        if (title is not null)
            title.Text = ext switch
            {
                ".jar" => "松开就把这个模组装进 mods",
                ".zip" or ".mrpack" => "松开就装这个整合包",
                _ => Directory.Exists(path) ? "松开就装这个文件夹里的整合包" : "这个文件不认识",
            };
        if (sub is not null)
            sub.Text = supported
                ? Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))
                : $"只认识整合包压缩文件（.zip / .mrpack）和单个模组（.jar）：{Path.GetFileName(path)}";

        this.FindControl<Border>("DropHint")!.IsVisible = true;
    }

    private void OnDragLeaveEvent(object? sender, DragEventArgs e)
    {
        this.FindControl<Border>("DropHint")!.IsVisible = false;
    }

    private async void OnDropEvent(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        this.FindControl<Border>("DropHint")!.IsVisible = false;

        var path = FirstDroppedPath(e);
        if (!string.IsNullOrWhiteSpace(path)) await HandleDroppedPathAsync(path!);
    }

    /// <summary>识别 + 弹出确认卡片。拖拽、命令行走的都是这一条。</summary>
    public async Task HandleDroppedPathAsync(string path)
    {
        SetHeaderStatus("正在识别…");
        ModPackInfo pack;
        try
        {
            pack = await Task.Run(() => ModPack.InspectAsync(path)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            pack = ModPackInfo.Fail(ex.Message);
        }

        SetHeaderStatus(pack.Ok ? $"{pack.SourceLabel}已识别" : "没能识别这个文件");

        var page = new PageModPackDrop(pack);
        page.Finished += result =>
        {
            SetHeaderStatus(result.Ok ? "整合包装好了" : "安装失败");
            if (result.Ok && _nav.TryGetValue("home", out var home) && home.Page is IRefreshablePage refreshable)
                refreshable.OnShown();
        };
        ShowBuiltinModal(page);
    }

    private void AddNav(StackPanel host, string key, string label, Func<Control> factory)
    {
        var underline = new Border
        {
            Height = 2,
            Width = 22,
            CornerRadius = new CornerRadius(1),
            Background = new SolidColorBrush(Color.Parse("#2B2F33")),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
            Opacity = 0,
        };

        var text = new TextBlock
        {
            Text = label,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.Parse("#3D3D3D")),
        };

        var content = new StackPanel
        {
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { text, underline },
        };

        var button = new Button
        {
            Content = content,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(14, 0, 14, 0),
            Height = 52,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            FocusAdorner = null,
            Focusable = false,
        };

        underline.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(170),
                Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
            },
        };

        var item = new NavItem { Button = button, Underline = underline, Factory = factory };
        _nav[key] = item;
        button.Click += (_, _) =>
        {
            // 窗口刚出现时 macOS 会把激活点击透传给指针下的控件，这里挡掉误触
            if ((DateTime.Now - _openedAt).TotalMilliseconds < 500) return;
            Navigate(key);
        };
        host.Children.Add(button);
    }

    /// <summary>切页时做一次淡入 + 轻微上浮，让页面切换不再“硬切”。</summary>
    private static async void AnimatePageIn(Control? page)
    {
        if (page is null) return;
        try
        {
            var transform = new TranslateTransform(0, 10);
            page.RenderTransform = transform;
            page.Opacity = 0;
            const int steps = 12;
            for (var i = 1; i <= steps; i++)
            {
                var t = i / (double)steps;
                var eased = 1 - Math.Pow(1 - t, 3);
                page.Opacity = eased;
                transform.Y = 10 * (1 - eased);
                await Task.Delay(14);
            }
            page.Opacity = 1;
            transform.Y = 0;
        }
        catch
        {
            page.Opacity = 1;
        }
    }

    public void Navigate(string key)
    {
        if (!_nav.TryGetValue(key, out var item)) return;
        if (_current == key) return;

        // 登录对话框还开着就直接切页面：停掉后台轮询，别让它在看不见的地方继续等
        if (_loginPage is not null)
        {
            _loginPage.Stop();
            _loginPage = null;
            HideLoginLayer();
        }

        _current = key;
        ApplyNavColors();

        _fullPageBack = null;
        item.Page ??= item.Factory();
        var host = this.FindControl<ContentControl>("PageHost")!;
        host.Content = item.Page;
        AnimatePageIn(item.Page);
        if (item.Page is IRefreshablePage refreshable) refreshable.OnShown();
    }

    // ---------- 内置登录对话框（PCL 的做法：小卡片压在窗口里，不是独立窗口也不是整页） ----------
    private PageLoginMs? _loginPage;

    public void ShowLogin()
    {
        if (_loginPage is not null) return;

        var page = new PageLoginMs();
        _loginPage = page;
        this.FindControl<ContentControl>("ModalHost")!.Content = page;
        this.FindControl<Border>("ModalLayer")!.Background = new SolidColorBrush(Color.Parse("#59000000"));
        this.FindControl<Border>("ModalLayer")!.IsVisible = true;

        page.Completed += (_, account) =>
        {
            page.Stop();
            _loginPage = null;
            HideLoginLayer();

            if (_nav.TryGetValue("home", out var home) && home.Page is PageLaunchHome homePage)
                homePage.ReportLogin(account, page.ErrorMessage, account is null);
            if (account is not null) SetHeaderStatus("正版登录成功");
        };

        page.Start();
    }

    /// <summary>把一个页面压在窗口中央显示（内置浮出，不是独立窗口）。</summary>
    // ---------- 整页子页（实例选择 / 实例设置）：直接换掉内容区，返回时恢复 ----------
    private Control? _fullPageBack;

    public void ShowFullPage(Control page)
    {
        var host = this.FindControl<ContentControl>("PageHost")!;
        if (_fullPageBack is null) _fullPageBack = host.Content as Control;
        host.Content = page;
        AnimatePageIn(page);
    }

    public void CloseFullPage()
    {
        var host = this.FindControl<ContentControl>("PageHost");
        if (host is null) return;
        if (_fullPageBack is not null)
        {
            host.Content = _fullPageBack;
            AnimatePageIn(_fullPageBack);
            _fullPageBack = null;
        }
    }

    public void ShowBuiltinModal(Control page, bool dim = true)
    {
        var host = this.FindControl<ContentControl>("ModalHost")!;
        host.Content = page;
        var layer = this.FindControl<Border>("ModalLayer")!;
        layer.Background = new SolidColorBrush(Color.Parse(dim ? "#33000000" : "#00000000"));
        layer.IsVisible = true;

        // 入场动画：轻微放大 + 淡入，衔接主窗口的过渡节奏
        var scale = new ScaleTransform(0.985, 0.985);
        page.RenderTransform = scale;
        page.RenderTransformOrigin = RelativePoint.Center;
        page.Opacity = 0;
        AnimateModalIn(page, scale);
        Dispatcher.UIThread.Post(() => page.Focus(), DispatcherPriority.Input);
    }

    private static async void AnimateModalIn(Control page, ScaleTransform scale)
    {
        try
        {
            const int steps = 10;
            for (var i = 1; i <= steps; i++)
            {
                var t = i / (double)steps;
                var eased = 1 - Math.Pow(1 - t, 3);
                page.Opacity = eased;
                scale.ScaleX = scale.ScaleY = 0.985 + 0.015 * eased;
                await Task.Delay(12);
            }
            page.Opacity = 1;
            scale.ScaleX = scale.ScaleY = 1;
        }
        catch
        {
            page.Opacity = 1;
        }
    }

    /// <summary>收起内置浮出层。</summary>
    public void CloseBuiltinModal()
    {
        var host = this.FindControl<ContentControl>("ModalHost");
        if (host is not null && host.Content is PageLoginMs) return; // 登录层自己管
        if (host is not null) host.Content = null;
        var layer = this.FindControl<Border>("ModalLayer");
        if (layer is not null) layer.IsVisible = false;
    }

    private void HideLoginLayer()
    {
        this.FindControl<Border>("ModalLayer")!.IsVisible = false;
        this.FindControl<ContentControl>("ModalHost")!.Content = null;
    }

    /// <summary>导航配色按当前主题重取一次（主题切换时也要重跑）。</summary>
    private void ApplyNavColors()
    {
        foreach (var (k, nav) in _nav)
        {
            var active = k == _current;
            nav.Underline.Opacity = active ? 1 : 0;
            nav.Underline.Background = (IBrush?)Application.Current?.Resources["QaAccentBrush"] ?? Brushes.Black;
            if (nav.Button.Content is StackPanel panel && panel.Children[0] is TextBlock label)
            {
                label.Foreground = (IBrush?)Application.Current?.Resources[
                    active ? "QaTextBrush" : "QaTextDimBrush"] ?? Brushes.Black;
                label.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
            }
        }
    }

    public void SetHeaderStatus(string text)
    {
        var block = this.FindControl<TextBlock>("HeaderStatus");
        if (block is not null) block.Text = text;
    }

    private void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }

        BeginMoveDrag(e);
    }

    public static WinMain? Current =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as WinMain;
}
