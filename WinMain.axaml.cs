using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
namespace Qingyao;

/// <summary>页面切到前台时需要刷新的约定（账户/版本列表会变）。</summary>
public interface IRefreshablePage
{
    void OnShown();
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

        _services.Game.Exited += code =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                SetHeaderStatus(code == 0 ? "游戏已退出" : $"游戏已退出（退出码 {code}）"));
        };
        ModTheme.ThemeChanged += _ => Dispatcher.UIThread.Post(ApplyNavColors);
        _services.Game.LogReceived += _ =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_services.Game.IsRunning) SetHeaderStatus("游戏运行中");
            });
        };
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

        item.Page ??= item.Factory();
        var host = this.FindControl<ContentControl>("PageHost")!;
        host.Content = item.Page;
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
