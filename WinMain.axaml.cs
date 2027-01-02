using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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
        public required TextBlock Label { get; init; }
        public Control? Page { get; set; }
    }

    private readonly Dictionary<string, NavItem> _nav = new();
    private readonly ModServices _services = ModServices.Shared;
    private string _current = "";
    private readonly DateTime _openedAt = DateTime.Now;
    private Bitmap? _globalBackgroundBitmap;
    private int _pageAnimationSerial;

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
            _globalBackgroundBitmap?.Dispose();
            _globalBackgroundBitmap = null;
            // 音乐服务（Java 子进程）跟着启动器一起收拾，并把播放设置写回配置
            ModMuonium.Shared.Shutdown();
            // 启动日志窗口是独立小窗，主窗口退掉时不能留个孤儿窗口在上面
            WinLaunchLog.CloseOpen();
        };

        // 选中版本的隔离目录先备好（首次会从启动器文件夹播种一次 mods / config / 存档）
        ModInstance.EnsureCurrent(_services.Config);

        var navBar = this.FindControl<StackPanel>("NavBar")!;

        // 界面词条：先读 Languages/<语言>.json，导航和工具页都从这里取字
        ModLang.Init();
        ModLangAuto.Install();

        AddNav(navBar, "home", ModLang.T("nav.home"), () => new PageLaunchHome());
        AddNav(navBar, "versions", ModLang.T("nav.versions"), () => new PageDownloadVersion());
        AddNav(navBar, "music", ModLang.T("nav.music"), () => new PageMusic());
        AddNav(navBar, "settings", ModLang.T("nav.settings"), () => new PageSetup());
        AddNav(navBar, "tools", ModLang.T("nav.tools"), () => new PageTools());
        ApplyGlobalBackground();

        _services.Config.Changed += () => Dispatcher.UIThread.Post(ApplyGlobalBackground);

        // 换语言：导航立刻换字，当前页重建（侧栏词条也跟着换）
        ModLang.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            foreach (var (key, item) in _nav)
            {
                var label = key switch
                {
                    "home" => "nav.home",
                    "versions" => "nav.versions",
                    "music" => "nav.music",
                    "settings" => "nav.settings",
                    _ => "nav.tools",
                };
                item.Label.Text = ModLang.T(label);
            }

            // 先把各页缓存全丢掉：不然切到别处还是上一门语言画出来的旧实例
            foreach (var item in _nav.Values) item.Page = null;

            // 当前页整个重建，侧栏与卡片标题才会换成新语言
            if (_nav.TryGetValue(_current, out var current))
            {
                current.Page = current.Factory();
                var host = this.FindControl<ContentControl>("PageHost");
                if (host is not null) host.Content = current.Page;
                if (current.Page is IRefreshablePage refreshable) refreshable.OnShown();
            }
        });

        // 启动日志：进程真的起来之后才弹（启动失败的抛错不该开窗），默认打开，可在设置 · 启动里关
        _services.Game.Started += version => Dispatcher.UIThread.Post(() =>
        {
            if (!_services.Config.Flag(true, "launch", "show_log")) return;
            WinLaunchLog.Open(version);
        });

        // 设置 · 启动 里的「启动器可见性」：游戏起来后最小化或隐藏自己
        ModLaunchBehavior.Started += mode => Dispatcher.UIThread.Post(() =>
        {
            if (mode == "minimize" || mode == "hide") WindowState = WindowState.Minimized;
        });

        Navigate("home");

        // 浮出层里按 Esc 收起（键盘事件落在窗口上，不依赖子控件焦点）
        // 首页按 Cmd/Ctrl+Enter 直接启动游戏（PCL 的快捷键习惯）
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter &&
                (e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                if (this.FindControl<ContentControl>("PageHost")?.Content is PageLaunchHome home)
                {
                    _ = home.LaunchFromShortcutAsync();
                    e.Handled = true;
                }
                return;
            }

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
            {
                SetHeaderStatus(code == 0 ? "游戏已退出" : $"游戏已退出（退出码 {code}）");
                if (code == 0) ModNotify.Info("游戏已退出", "");
                else ModNotify.Warning($"游戏异常退出（退出码 {code}）", "详情见实例 logs/latest.log");
            });
        };
        ModTheme.ThemeChanged += _ => Dispatcher.UIThread.Post(() =>
        {
            ApplyNavColors();
            // 其它页缓存里还有按旧主题取过色的控件，丢掉下次进入时按新主题重建
            foreach (var (key, item) in _nav)
                if (key != _current) item.Page = null;
        });

        SetupDropTarget();
        SetupDownloadUi();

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

    // ---------- 全局自定义背景图 ----------

    private void ApplyGlobalBackground()
    {
        var image = this.FindControl<Image>("GlobalBackgroundImage");
        var veil = this.FindControl<Border>("GlobalBackgroundVeil");
        if (image is null || veil is null) return;

        var path = _services.Config.Text("", "appearance", "background_image").Trim();
        try
        {
            if (path.Length == 0 || !File.Exists(path))
            {
                image.Source = null;
                image.IsVisible = false;
                image.Effect = null;
                veil.IsVisible = false;
                _globalBackgroundBitmap?.Dispose();
                _globalBackgroundBitmap = null;
                return;
            }

            var bitmap = new Bitmap(path);
            var opacity = Math.Clamp(_services.Config.Number(40, "appearance", "background_opacity"), 0, 100) / 100.0;
            var blur = Math.Clamp(_services.Config.Number(0, "appearance", "background_blur"), 0, 40);

            image.Source = bitmap;
            image.Opacity = opacity;
            image.Effect = blur > 0 ? new BlurEffect { Radius = blur } : null;
            image.IsVisible = true;
            veil.IsVisible = true;

            _globalBackgroundBitmap?.Dispose();
            _globalBackgroundBitmap = bitmap;
        }
        catch
        {
            image.Source = null;
            image.IsVisible = false;
            image.Effect = null;
            veil.IsVisible = false;
            _globalBackgroundBitmap?.Dispose();
            _globalBackgroundBitmap = null;
        }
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

    private static IReadOnlyList<string> DroppedPaths(DragEventArgs e)
    {
        try
        {
            return e.DataTransfer?.TryGetFiles()?
                .Select(item => item.TryGetLocalPath())
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => path!)
                .ToArray() ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>拖进窗口的东西能不能接：压缩包 / 模组 / 世界 / 文件夹。</summary>
    private static bool DropSupported(string path)
    {
        if (Directory.Exists(path)) return true;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".zip" or ".mrpack" or ".rar" or ".jar" or ".litemod" or ".mcworld";
    }

    private void OnDragOverEvent(object? sender, DragEventArgs e)
    {
        var paths = DroppedPaths(e);
        if (paths.Count == 0)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        var first = paths[0];
        var ext = Path.GetExtension(first).ToLowerInvariant();
        var supported = paths.All(DropSupported);
        e.DragEffects = supported ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        var title = this.FindControl<TextBlock>("DropTitle");
        var sub = this.FindControl<TextBlock>("DropSub");
        if (title is not null)
            title.Text = ext switch
            {
                ".jar" or ".litemod" => paths.Count > 1 ? $"松开把这 {paths.Count} 个模组都装进 mods" : "松开就把这个模组装进 mods",
                ".zip" or ".mrpack" or ".rar" or ".mcworld" =>
                    "松开先认一下：整合包 / 资源包 / 数据包 / 光影 / 世界 / 实例",
                _ => Directory.Exists(first) ? "松开就装这个文件夹" : "这个文件不认识",
            };
        if (sub is not null)
            sub.Text = supported
                ? (paths.Count > 1 ? $"{paths.Count} 个文件" : Path.GetFileName(first.TrimEnd(Path.DirectorySeparatorChar)))
                : $"只认识压缩包、.jar 模组和文件夹：{Path.GetFileName(first)}";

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

        var paths = DroppedPaths(e);
        if (paths.Count == 0) return;

        // 一次拖一堆模组：直接按顺序装进 mods，不弹卡片（PCL 同款：多文件只允许 jar）
        if (paths.Count > 1 && paths.All(p => Path.GetExtension(p).ToLowerInvariant() is ".jar" or ".litemod"))
        {
            await BatchInstallModsAsync(paths);
            return;
        }

        await HandleDroppedPathAsync(paths[0]);
    }

    private async Task BatchInstallModsAsync(IReadOnlyList<string> paths)
    {
        SetHeaderStatus($"正在装 {paths.Count} 个模组…");
        var ok = 0;
        string? error = null;
        foreach (var path in paths)
        {
            var info = await ModDrop.InspectAsync(path, ModServices.Shared.Config.GameRoot, ModServices.Shared.Config.SelectedVersion)
                .ConfigureAwait(true);
            var result = await ModDrop.InstallAsync(info, ModServices.Shared.Config.SelectedVersion, null, info.Name)
                .ConfigureAwait(true);
            if (result.Ok) ok++;
            else error = result.Message;
        }
        SetHeaderStatus(ok == paths.Count ? $"已装 {ok} 个模组" : "部分模组没装进去");
        if (ok == paths.Count) ModNotify.Success($"已装 {ok} 个模组", "都在当前版本的 mods 里了");
        else ModNotify.Warning($"{ok}/{paths.Count} 个模组装进去了", error ?? "");
    }

    /// <summary>识别 + 弹出确认卡片。拖拽、命令行走的都是这一条。</summary>
    public async Task HandleDroppedPathAsync(string path)
    {
        SetHeaderStatus("正在识别…");
        DropInfo info;
        try
        {
            var cfg = ModServices.Shared.Config;
            info = await ModDrop.InspectAsync(path, cfg.GameRoot, cfg.SelectedVersion).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            info = DropInfo.Fail(ex.Message, path);
        }

        SetHeaderStatus(info.Ok ? $"识别到{info.KindLabel}" : "没能识别这个文件");

        if (!info.Ok)
        {
            ModNotify.Error("没能识别这个文件", info.Message);
            ShowBuiltinModal(new PageDropInstall(info));
            return;
        }

        // 整合包 / 模组走原来那张卡（要填实例名、要下几百个文件）
        if ((info.Kind is DropKind.Modpack or DropKind.Mod) && info.Pack is not null)
        {
            var page = new PageModPackDrop(info.Pack);
            page.Finished += result =>
            {
                SetHeaderStatus(result.Ok ? "整合包装好了" : "安装失败");
                RefreshHome();
            };
            ShowBuiltinModal(page);
            return;
        }

        var card = new PageDropInstall(info);
        card.Finished += result =>
        {
            SetHeaderStatus(result.Ok ? $"{info.KindLabel}装好了" : "装入失败");
            if (result.Ok) RefreshHome();
        };
        ShowBuiltinModal(card);
    }

    /// <summary>装完东西后让主页重新拉一遍实例 / 存档列表。</summary>
    private void RefreshHome()
    {
        if (_nav.TryGetValue("home", out var home) && home.Page is IRefreshablePage refreshable)
            refreshable.OnShown();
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

        var item = new NavItem { Button = button, Underline = underline, Factory = factory, Label = text };
        _nav[key] = item;
        button.Click += (_, _) =>
        {
            // 窗口刚出现时 macOS 会把激活点击透传给指针下的控件，这里挡掉误触
            if ((DateTime.Now - _openedAt).TotalMilliseconds < 500) return;
            Navigate(key);
        };
        host.Children.Add(button);
    }

    /// <summary>
    /// 切页时淡入 + 轻微上浮。所有切页动画都在渲染帧上启动；序号可以让快速连续切页时，
    /// 旧动画的兜底回调不再把新页面突然拉回旧状态。
    /// </summary>
    private void AnimatePageIn(Control? page)
    {
        if (page is null) return;

        var animationSerial = ++_pageAnimationSerial;
        var shift = new TranslateTransform(0, 8)
        {
            Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = TranslateTransform.YProperty,
                    Duration = TimeSpan.FromMilliseconds(220),
                    Easing = new CubicEaseOut(),
                },
            },
        };

        // 缓存页面会再次进入这里，先清掉上一轮过渡，避免旧状态参与本轮动画。
        page.Transitions = null;
        page.Opacity = 0;
        page.RenderTransform = shift;
        page.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(180),
                Easing = new CubicEaseOut(),
            },
        };

        void Finish()
        {
            if (animationSerial != _pageAnimationSerial) return;
            page.Opacity = 1;
            shift.Y = 0;
        }

        Dispatcher.UIThread.Post(Finish, DispatcherPriority.Render);
        DispatcherTimer.RunOnce(Finish, TimeSpan.FromMilliseconds(300));
    }

    /// <summary>从别的页面（实例设置的模组右键）跳到「资源下载」并直接打开某个项目的详情。</summary>
    public void OpenDownloadProject(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return;

        // 实例设置 / 实例选择是「整页子页」，压在内容区上面但 Nav 位置没变。
        // 不先收掉，Navigate 会以为已经停在目标页什么都不做
        CloseFullPage();
        _current = "";

        // 社区资源在「游戏版本下载」页里（左栏的模组/整合包/…），不是独立的 Nav 项
        Navigate("versions");
        if (_nav.TryGetValue("versions", out var item) && item.Page is PageDownloadVersion versionPage)
        {
            // 等下载页完成挂载与布局后再打开项目，避免初始化流程把目标详情状态覆盖掉。
            Dispatcher.UIThread.Post(
                () => versionPage.OpenCommunityProject("mods", projectId),
                DispatcherPriority.Render);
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
        _tasksPage = null;
        item.Page ??= item.Factory();
        var host = this.FindControl<ContentControl>("PageHost")!;
        host.Content = item.Page;
        AnimatePageIn(item.Page);
        if (item.Page is IRefreshablePage refreshable) refreshable.OnShown();
        RefreshDownloadFab();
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

    // ---------- 内置外置登录对话框（第三方 / authlib-injector，同样压在窗口里，不另开窗口） ----------
    private PageLoginAuthlib? _externalLoginPage;

    public void ShowExternalLogin()
    {
        if (_externalLoginPage is not null) return;

        var page = new PageLoginAuthlib();
        _externalLoginPage = page;
        this.FindControl<ContentControl>("ModalHost")!.Content = page;
        this.FindControl<Border>("ModalLayer")!.Background = new SolidColorBrush(Color.Parse("#59000000"));
        this.FindControl<Border>("ModalLayer")!.IsVisible = true;

        page.Completed += (_, account) =>
        {
            _externalLoginPage = null;
            HideLoginLayer();

            if (_nav.TryGetValue("home", out var home) && home.Page is PageLaunchHome homePage)
                homePage.ReportExternalLogin(account, account is null);
            if (account is not null) SetHeaderStatus("第三方登录成功");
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

        // 入场动画：轻微放大 + 淡入，同样是 Transition 驱动，跟页面切换同一套节奏
        var scale = new ScaleTransform(0.965, 0.965)
        {
            Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = ScaleTransform.ScaleXProperty,
                    Duration = TimeSpan.FromMilliseconds(230),
                    Easing = new CubicEaseOut(),
                },
                new DoubleTransition
                {
                    Property = ScaleTransform.ScaleYProperty,
                    Duration = TimeSpan.FromMilliseconds(230),
                    Easing = new CubicEaseOut(),
                },
            },
        };
        page.Opacity = 0;
        page.RenderTransform = scale;
        page.RenderTransformOrigin = RelativePoint.Center;
        page.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(180),
                Easing = new CubicEaseOut(),
            },
        };

        Dispatcher.UIThread.Post(() =>
        {
            page.Opacity = 1;
            scale.ScaleX = scale.ScaleY = 1;
        }, DispatcherPriority.Render);
        DispatcherTimer.RunOnce(() =>
        {
            page.Opacity = 1;
            scale.ScaleX = scale.ScaleY = 1;
        }, TimeSpan.FromMilliseconds(420));
        Dispatcher.UIThread.Post(() => page.Focus(), DispatcherPriority.Input);
    }

    /// <summary>收起内置浮出层。</summary>
    public void CloseBuiltinModal()
    {
        var host = this.FindControl<ContentControl>("ModalHost");
        if (host is not null && (host.Content is PageLoginMs || host.Content is PageLoginAuthlib)) return; // 登录层自己管
        if (host is not null) host.Content = null;
        var layer = this.FindControl<Border>("ModalLayer");
        if (layer is not null) layer.IsVisible = false;
        _minimizedModal = null;
        ShowMinimizedChip(false);
    }

    /// <summary>被最小化的安装卡片（资源包 / 整合包），下载在后台继续跑，对象要留住。</summary>
    private Control? _minimizedModal;

    public bool HasMinimizedModal => _minimizedModal is not null;

    /// <summary>
    /// 最小化内置浮出层：只是从树上摘下来，控件本身和它的异步安装都还在跑，
    /// 因此「取消」「完成」这些状态不会丢，再展开就回到原样。
    /// </summary>
    public void MinimizeBuiltinModal(Control page)
    {
        var host = this.FindControl<ContentControl>("ModalHost");
        if (host?.Content is not Control current || !ReferenceEquals(current, page)) return;

        host.Content = null;
        var layer = this.FindControl<Border>("ModalLayer");
        if (layer is not null) layer.IsVisible = false;

        _minimizedModal = page;
        ShowMinimizedChip(true);
    }

    /// <summary>把最小化的卡片放回浮出层。</summary>
    public void RestoreBuiltinModal()
    {
        var page = _minimizedModal;
        if (page is null) return;
        _minimizedModal = null;
        ShowMinimizedChip(false);
        ShowBuiltinModal(page);
    }

    private void ShowMinimizedChip(bool visible)
    {
        var chip = this.FindControl<Button>("MinimizedChip");
        if (chip is null) return;
        chip.IsVisible = visible;
        if (visible) UpdateMinimizedChip();
    }

    private void UpdateMinimizedChip()
    {
        var text = this.FindControl<TextBlock>("MinimizedChipText");
        if (text is null) return;
        var running = ModDownloads.HasRunning;
        var pct = ModDownloads.AverageFraction;
        text.Text = running
            ? $"安装窗口已最小化　{Math.Clamp(pct, 0, 1) * 100:0}%"
            : "安装窗口已最小化";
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
    // ---------- 右下角：下载入口（有任务才出现）+ 任务管理整页 ----------

    private bool _refreshPending;
    private PageDownloadTasks? _tasksPage;

    private void SetupDownloadUi()
    {
        var fab = this.FindControl<Button>("DownloadFab");
        if (fab is not null) fab.Click += (_, _) => OpenTasksPage();

        var chip = this.FindControl<Button>("MinimizedChip");
        if (chip is not null) chip.Click += (_, _) => RestoreBuiltinModal();

        ModDownloads.Changed += ScheduleDownloadRefresh;
        ModNotify.Posted += item => Dispatcher.UIThread.Post(() => ShowToast(item));

        // 速度、剩余文件这些按时间算的数字，每秒兜一次底
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => RefreshDownloadFab();
        timer.Start();

        RefreshDownloadFab();
    }

    private void ScheduleDownloadRefresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshPending = false;
            RefreshDownloadFab();
        }, DispatcherPriority.Background);
    }

    /// <summary>圆按钮只在真有下载任务时出现；外圈那道弧是进行中任务的平均进度。</summary>
    private void RefreshDownloadFab()
    {
        var fab = this.FindControl<Button>("DownloadFab");
        if (fab is null) return;

        // 已经站在任务管理页里就不必再显示入口
        fab.IsVisible = ModDownloads.Any && _tasksPage is null;
        UpdateFabRing(ModDownloads.HasRunning, ModDownloads.AverageFraction);
        if (_minimizedModal is not null) UpdateMinimizedChip();
    }

    /// <summary>点圆按钮 → 整页切到「任务管理」（PCL 也是这样，不弹小面板、不另开窗口）。</summary>
    public void OpenTasksPage()
    {
        if (_tasksPage is not null) return;
        var page = new PageDownloadTasks();
        _tasksPage = page;
        page.BackRequested += CloseTasksPage;
        ShowFullPage(page);
        RefreshDownloadFab();
    }

    public void CloseTasksPage()
    {
        if (_tasksPage is null) return;
        var page = _tasksPage;
        _tasksPage = null;
        page.BackRequested -= CloseTasksPage;
        CloseFullPage();
        RefreshDownloadFab();
    }

    private void UpdateFabRing(bool visible, double fraction)
    {
        var track = this.FindControl<Avalonia.Controls.Shapes.Path>("DownloadRingTrack");
        var value = this.FindControl<Avalonia.Controls.Shapes.Path>("DownloadRingValue");
        if (track is null || value is null) return;
        track.IsVisible = visible;
        value.IsVisible = visible;
        if (!visible) return;

        const double cx = 25, cy = 25, r = 22.4;
        track.Data = ArcGeometry(cx, cy, r, 1);
        value.Data = ArcGeometry(cx, cy, r, Math.Clamp(fraction, 0, 1));
    }

    /// <summary>画一段从 12 点方向顺时针的圆弧（0..1）。</summary>
    private static Geometry ArcGeometry(double cx, double cy, double r, double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        if (fraction <= 0.0005) return Geometry.Parse("M0 0");
        if (fraction >= 0.9995)
            return Geometry.Parse(FormattableString.Invariant(
                $"M{cx},{cy - r} A{r},{r} 0 1 1 {cx},{cy + r} A{r},{r} 0 1 1 {cx},{cy - r}"));
        var angle = fraction * Math.PI * 2 - Math.PI / 2;
        var x = cx + r * Math.Cos(angle);
        var y = cy + r * Math.Sin(angle);
        var large = fraction > 0.5 ? 1 : 0;
        return Geometry.Parse(FormattableString.Invariant(
            $"M{cx},{cy - r} A{r},{r} 0 {large} 1 {x:0.###},{y:0.###}"));
    }

    // ---------- 右下角通知（PCL CE 的样式：白卡 + 勾 + 底部倒计时条） ----------

    private void ShowToast(NotifyItem item)
    {
        var host = this.FindControl<StackPanel>("ToastHost");
        if (host is null) return;

        var (color, glyph) = item.Kind switch
        {
            NotifyKind.Success => ("#22C55E", ModGlyph.CheckCircle),
            NotifyKind.Warning => ("#F59E0B", ModGlyph.AlertTriangle),
            NotifyKind.Error => ("#EF4444", ModGlyph.AlertTriangle),
            _ => ("#1668E3", ModGlyph.InfoCircle),
        };
        var accent = new SolidColorBrush(Color.Parse(color));
        var cardText = ModTheme.BrushResource("QaTextBrush", "#1F2328");
        var cardMuted = ModTheme.BrushResource("QaMutedBrush", "#7C848F");

        const double cardWidth = 322;
        var barFill = new Border
        {
            Height = 3.5,
            Width = cardWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = accent,
        };

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = item.Title,
            FontSize = 13,
            Foreground = cardText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        if (!string.IsNullOrWhiteSpace(item.Detail))
            texts.Children.Add(new TextBlock
            {
                Text = item.Detail,
                FontSize = 11,
                Foreground = cardMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });

        var closeButton = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Content = ModGlyph.Icon(ModGlyph.Close, 11, cardMuted, 2.4),
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 10,
            Height = string.IsNullOrWhiteSpace(item.Detail) ? 52 : 58,
            Margin = new Thickness(14, 0, 8, 0),
        };
        var iconView = ModGlyph.Icon(glyph, 21, accent, 2.1);
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(closeButton, 2);
        row.Children.Add(iconView);
        row.Children.Add(texts);
        row.Children.Add(closeButton);

        var body = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        body.Children.Add(row);
        Grid.SetRow(barFill, 1);
        body.Children.Add(barFill);

        var card = new Border
        {
            Width = cardWidth,
            CornerRadius = new CornerRadius(10),
            Background = ModTheme.BrushResource("QaSurfaceBrush", "#FFFFFF"),
            BorderBrush = ModTheme.BrushResource("QaLineBrush", "#E6E6E6"),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 10 26 0 #22000000"),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = body,
        };

        host.Children.Add(card);

        var closed = false;
        void Close()
        {
            if (closed) return;
            closed = true;
            FadeOutAndRemove(card, host);
        }

        closeButton.Click += (_, _) => Close();

        // 入场：从下方 8px 滑上来
        card.Opacity = 0;
        var shift = new TranslateTransform(0, 8);
        card.RenderTransform = shift;
        AnimateToastIn(card, shift);

        _ = CountDownAsync(cardWidth, barFill, Close);
    }

    private static void AnimateToastIn(Control card, TranslateTransform shift)
    {
        card.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(180),
                Easing = new CubicEaseOut(),
            },
        };
        shift.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = TranslateTransform.YProperty,
                Duration = TimeSpan.FromMilliseconds(220),
                Easing = new CubicEaseOut(),
            },
        };

        Dispatcher.UIThread.Post(() =>
        {
            card.Opacity = 1;
            shift.Y = 0;
        }, DispatcherPriority.Render);
    }

    private static async Task CountDownAsync(double width, Border bar, Action done)
    {
        const int totalMs = 3600;
        const int stepMs = 30;
        var steps = totalMs / stepMs;
        try
        {
            for (var i = steps; i >= 0; i--)
            {
                bar.Width = width * i / steps;
                await Task.Delay(stepMs);
            }
        }
        catch
        {
            // 窗口关了之类的，直接结束
        }
        done();
    }

    private static void FadeOutAndRemove(Control card, StackPanel host)
    {
        card.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(150),
                Easing = new CubicEaseOut(),
            },
        };
        card.Opacity = 0;
        DispatcherTimer.RunOnce(() => host.Children.Remove(card), TimeSpan.FromMilliseconds(170));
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
