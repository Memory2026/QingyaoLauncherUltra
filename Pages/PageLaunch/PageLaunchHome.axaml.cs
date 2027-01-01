using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
namespace Qingyao;

public partial class PageLaunchHome : UserControl, IRefreshablePage
{
    private readonly ModServices _services = ModServices.Shared;
    private bool _eventsSubscribed;
    private bool _launching;
    private bool _statusTouched;
    private MenuItem? _switchAccountItem;
    private MenuItem? _logoutItem;

    public PageLaunchHome()
    {
        AvaloniaXamlLoader.Load(this);
        Wire();
        LoadAvatar();
        RefreshAccount();
        RefreshInstanceInfo();
        UpdateGameState();
        UpdateHeroHeight();
        SizeChanged += (_, _) => UpdateHeroHeight();

        AttachedToVisualTree += (_, _) =>
        {
            SubscribeEvents();
            UpdateHeroHeight();
            RefreshAccount();
            RefreshInstanceInfo();
            UpdateGameState();
            ApplyBackground();
        };
        DetachedFromVisualTree += (_, _) => UnsubscribeEvents();
    }

    // ---------- 控件快捷访问 ----------
    private T? C<T>(string name) where T : Control => this.FindControl<T>(name);

    private void Wire()
    {
        var save = C<Button>("SaveOfflineButton")!;
        var launch = C<Button>("LaunchButton")!;
        var stop = C<Button>("StopButton")!;
        var pick = C<Button>("PickVersionButton")!;
        var versionSettings = C<Button>("VersionSettingsButton")!;
        var mods = C<Button>("ModsButton")!;
        var openDir = C<Button>("OpenDirButton")!;

        BuildAccountMenu();
        WireAccountCardClick();

        save.Click += (_, _) => SaveOffline();
        C<TextBox>("UsernameBox")!.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) SaveOffline();
        };

        launch.Click += async (_, _) => await LaunchAsync();
        stop.Click += (_, _) =>
        {
            _services.Game.Stop();
            SetStatus("已请求停止游戏。");
        };
        pick.Click += async (_, _) => await PickVersionAsync();
        versionSettings.Click += async (_, _) => await OpenVersionSettingsAsync();
        mods.Click += async (_, _) => await OpenVersionSettingsAsync("mods");
        openDir.Click += (_, _) => OpenGameDirectory();

        if (C<Button>("MsLoginButton") is { } msLogin) msLogin.Click += (_, _) => LoginMicrosoft();
        if (C<Button>("OfflineLoginButton") is { } offlineLogin) offlineLogin.Click += (_, _) => ShowOfflineForm();
        if (C<Button>("ExternalLoginButton") is { } externalLogin)
            externalLogin.Click += (_, _) => LoginExternalAsync();
        if (C<Button>("CancelOfflineButton") is { } cancelOffline) cancelOffline.Click += (_, _) => HideOfflineForm();
        if (C<Button>("AddAccountButton") is { } addAccount) addAccount.Flyout = BuildAddAccountMenu();

        SubscribeEvents();
    }

    // 切换账户列表下方的「+」按钮：选一种登录方式添加新账户
    private MenuFlyout BuildAddAccountMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };

        var ms = new MenuItem { Header = "正版登录" };
        ms.Click += (_, _) =>
        {
            CloseAccountPicker();
            LoginMicrosoft();
        };

        var offline = new MenuItem { Header = "离线登录" };
        offline.Click += (_, _) =>
        {
            CloseAccountPicker();
            ShowOfflineForm();
        };

        var external = new MenuItem { Header = "外置登录" };
        external.Click += (_, _) =>
        {
            CloseAccountPicker();
            LoginExternalAsync();
        };

        menu.Items.Add(ms);
        menu.Items.Add(offline);
        menu.Items.Add(external);
        return menu;
    }

    /// <summary>退出事件只在页面挂在树上时订阅，避免切页后旧页面还占着事件引用。</summary>
    private void SubscribeEvents()
    {
        if (_eventsSubscribed) return;
        _eventsSubscribed = true;
        _services.Game.Exited += OnGameExited;
    }

    private void UnsubscribeEvents()
    {
        if (!_eventsSubscribed) return;
        _eventsSubscribed = false;
        _services.Game.Exited -= OnGameExited;
    }

    // 账户卡片右上角那颗线条图标点开后的菜单：原来的五个按钮全收在这里
    private void BuildAccountMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };

        var offline = new MenuItem { Header = "离线登录" };
        offline.Click += (_, _) => ShowOfflineForm();

        var ms = new MenuItem { Header = "正版登录" };
        ms.Click += (_, _) => LoginMicrosoft();

        var external = new MenuItem { Header = "外置登录" };
        external.Click += (_, _) => LoginExternalAsync();

        _switchAccountItem = new MenuItem { Header = "切换账户" };
        _switchAccountItem.Click += (_, _) => ToggleAccountList();

        _logoutItem = new MenuItem { Header = "退出登录" };
        _logoutItem.Click += (_, _) =>
        {
            _services.Config.ClearActiveAccount();
            RefreshAccount();
            SetStatus("已退出登录（账户仍保留在列表里）。");
        };

        menu.Items.Add(offline);
        menu.Items.Add(ms);
        menu.Items.Add(external);
        menu.Items.Add(new Separator());
        menu.Items.Add(_switchAccountItem);
        menu.Items.Add(_logoutItem);

        C<Button>("AccountMenuButton")!.Flyout = menu;
    }

    // 账户选择列表：点账户卡的头像 / 名称区域也能展开（和菜单里的「切换账户」等价）
    private void WireAccountCardClick()
    {
        void Hook(Control? host)
        {
            if (host is null) return;
            host.Cursor = new Cursor(StandardCursorType.Hand);
            host.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(host).Properties.IsLeftButtonPressed) return;
                ToggleAccountList();
                e.Handled = true;
            };
        }

        Hook(C<Control>("AvatarHost"));
        Hook(C<Control>("AccountNameBlock"));
    }

    private Bitmap? _placeholder;

    /// <summary>占位头像（素材缺失时返回 null，界面就留空）。</summary>
    private Bitmap? Placeholder()
    {
        if (_placeholder is not null) return _placeholder;
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://Qingyao/Images/face_placeholder.png"));
            _placeholder = new Bitmap(stream);
        }
        catch
        {
            _placeholder = null;
        }
        return _placeholder;
    }

    private void LoadAvatar()
    {
        // 占位图兜底；真正的皮肤头像在 RefreshAvatarAsync 里换成玩家皮肤的头
        var image = C<Image>("AvatarImage");
        if (image is null) return;
        image.Source = Placeholder();
        image.Stretch = Stretch.UniformToFill;
        image.Width = 80;
        image.Height = 80;
        image.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        image.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
    }

    /// <summary>账户换了就换成这个账户皮肤的头像；拿不到皮肤时保留占位图。</summary>
    private async Task RefreshAvatarAsync()
    {
        var image = C<Image>("AvatarImage");
        if (image is null) return;

        var account = _services.Config.ActiveAccount;
        if (account is null || string.IsNullOrWhiteSpace(account.Name))
        {
            LoadAvatar();
            return;
        }

        try
        {
            // 正版走 Mojang 档案，外置走自己的认证服务器，离线按离线 UUID 去公共皮肤站找
            var head = await ModSkin.ResolveHeadAsync(_services.Http, _services.Config, account);
            if (head is null)
            {
                // 换到没有皮肤的账户（离线/外置）时不能留着上一个账户的头
                LoadAvatar();
                return;
            }
            // 8×8 的头按整数倍放大，像素边缘保持锐利
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            // 8×8 像素头按 10 倍放大到 80，铺满头像框
            image.Width = 80;
            image.Height = 80;
            image.Stretch = Stretch.Uniform;
            image.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            image.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            image.Source = head;
        }
        catch
        {
            // 网络不通就退回占位图
        }
    }

    // ---------- 账户 ----------
    private void RefreshAccount()
    {
        var cfg = _services.Config;
        var account = cfg.ActiveAccount;
        var title = C<TextBlock>("AccountTitle")!;
        var sub = C<TextBlock>("AccountSub")!;
        var offlineForm = C<Control>("OfflineForm")!;
        var loginOptions = C<StackPanel>("LoginOptionsPanel");

        if (account is not null && !string.IsNullOrWhiteSpace(account.Name))
        {
            title.Text = account.Name;
            sub.Text = VerifyLabel(account);
            offlineForm.IsVisible = false;
            if (loginOptions is not null) loginOptions.IsVisible = false;
            C<TextBox>("UsernameBox")!.Text = account.Name;
            if (_switchAccountItem is not null) _switchAccountItem.IsEnabled = true;
            if (_logoutItem is not null) _logoutItem.IsEnabled = true;
        }
        else
        {
            title.Text = "未登录";
            sub.Text = "选择一种登录方式，或直接使用离线账户";
            if (loginOptions is not null) loginOptions.IsVisible = !offlineForm.IsVisible;
            if (_switchAccountItem is not null) _switchAccountItem.IsEnabled = false;
            if (_logoutItem is not null) _logoutItem.IsEnabled = false;
        }

        CloseAccountPicker();
        _ = RefreshAvatarAsync();
        UpdateDefaultStatus();
    }

    // 正版登录不再另开窗口：交给主窗口把它作为内置页面显示（PCL 那种做法）。
    private void LoginMicrosoft()
    {
        WinMain.Current?.ShowLogin();
    }

    /// <summary>登录页结束后由 WinMain 回调，回来时刷新账户并显示结果。</summary>
    public void ReportLogin(AccountInfo? account, string? error, bool cancelled)
    {
        RefreshAccount();
        if (account is not null)
        {
            SetStatus(ModLang.F("正版账户 {0} 已登录。", account.Name));
            ModNotify.Success(ModLang.F("正版登录成功：{0}", account.Name), ModLang.T("账户已就绪"));
        }
        else if (!string.IsNullOrWhiteSpace(error))
        {
            SetStatus(error);
            ModNotify.Error("正版登录失败", error);
        }
        else if (cancelled) SetStatus("已取消正版登录。");
    }

    // 外置登录也改为内置对话框：交给主窗口的模态层显示（跟正版登录一致，不另开窗口）。
    private void LoginExternalAsync()
    {
        WinMain.Current?.ShowExternalLogin();
    }

    /// <summary>外置登录对话框结束后由 WinMain 回调。</summary>
    public void ReportExternalLogin(AccountInfo? account, bool cancelled)
    {
        RefreshAccount();
        if (account is not null)
        {
            SetStatus(ModLang.F("外置账户 {0} 已登录。", account.Name));
            ModNotify.Success(ModLang.F("第三方登录成功：{0}", account.Name), ModLang.T("账户已就绪"));
        }
        else if (cancelled)
        {
            SetStatus("已取消外置登录。");
        }
    }

    private void ShowOfflineForm()
    {
        CloseAccountPicker();
        C<Control>("OfflineForm")!.IsVisible = true;
        if (C<StackPanel>("LoginOptionsPanel") is { } options) options.IsVisible = false;
        var box = C<TextBox>("UsernameBox")!;
        if (string.IsNullOrWhiteSpace(box.Text))
        {
            var saved = _services.Config.Root["auth"]?["offline_username"]?.ToString();
            if (!string.IsNullOrWhiteSpace(saved)) box.Text = saved;
        }
        box.Focus();
    }

    private void HideOfflineForm()
    {
        C<Control>("OfflineForm")!.IsVisible = false;
        var account = _services.Config.ActiveAccount;
        var loggedIn = account is not null && !string.IsNullOrWhiteSpace(account.Name);
        if (C<StackPanel>("LoginOptionsPanel") is { } options) options.IsVisible = !loggedIn;
    }

    private void SaveOffline()
    {
        var name = C<TextBox>("UsernameBox")!.Text?.Trim() ?? "";
        if (name.Length == 0)
        {
            SetStatus("请先填一个用户名（离线账户名字即游戏内名字）。");
            return;
        }

        if (name.Length > 16)
        {
            SetStatus("用户名最多 16 个字符。");
            return;
        }

        _services.Config.SaveOfflineAccount(name);
        RefreshAccount();
        SetStatus(ModLang.F("已保存离线账户 {0}。", name));
    }

    private bool _accountPickerOpen;

    /// <summary>切换账户视图：头像/名字区域换成可滚动的账户列表 + 下方添加账户按钮；再点一次头像 / 名字返回。</summary>
    private void ToggleAccountList()
    {
        if (_accountPickerOpen) CloseAccountPicker();
        else OpenAccountPicker();
    }

    private void OpenAccountPicker()
    {
        var panel = C<StackPanel>("AccountListPanel");
        var header = C<Control>("AccountHeaderPanel");
        var picker = C<Control>("AccountPickerPanel");
        if (panel is null || header is null || picker is null) return;

        panel.Children.Clear();
        var accounts = _services.Config.Accounts.Where(a => !string.IsNullOrWhiteSpace(a.Name)).ToList();
        if (accounts.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "还没有保存过账户，点下面的按钮添加一个。",
                Classes = { "dim" },
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 0),
            });
        }

        Border? activeRow = null;
        foreach (var account in accounts)
        {
            var row = BuildAccountRow(account);
            if (account.Id == _services.Config.ActiveAccountId) activeRow = row;
            panel.Children.Add(row);
        }

        header.IsVisible = false;
        picker.IsVisible = true;
        _accountPickerOpen = true;

        // 打开时把当前选中的账户滚到可见位置
        if (activeRow is not null)
        {
            var target = activeRow;
            Dispatcher.UIThread.Post(() => target.BringIntoView(), DispatcherPriority.Background);
        }
    }

    private void CloseAccountPicker()
    {
        var header = C<Control>("AccountHeaderPanel");
        var picker = C<Control>("AccountPickerPanel");
        if (picker is not null) picker.IsVisible = false;
        if (header is not null) header.IsVisible = true;
        _accountPickerOpen = false;
    }

    /// <summary>一行账户：头像 + 名字 + 验证方式；当前选中的行高亮，并在右侧显示复制 / 删除按钮。</summary>
    private Border BuildAccountRow(AccountInfo account)
    {
        var active = account.Id == _services.Config.ActiveAccountId;

        var avatar = new Image
        {
            Width = 42,
            Height = 42,
            Stretch = Stretch.UniformToFill,
            Source = Placeholder(),
        };
        RenderOptions.SetBitmapInterpolationMode(avatar, BitmapInterpolationMode.None);

        var avatarBox = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(9),
            Background = Res("QaSurface2Brush"),
            BorderBrush = Res("QaLineBrush"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Child = avatar,
        };

        var name = new TextBlock
        {
            Text = account.Name,
            FontSize = 14.5,
            FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = Res("QaTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var sub = new TextBlock
        {
            Text = VerifyLabel(account),
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = Res("QaMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var texts = new StackPanel
        {
            Margin = new Thickness(11, 0, 6, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children = { name, sub },
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(texts, 1);
        grid.Children.Add(avatarBox);
        grid.Children.Add(texts);

        if (active)
        {
            var actions = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 2,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };

            var copy = IconActionButton(
                "M4 15.2 V5.8 A1.8 1.8 0 0 1 5.8 4 H15.2 M8.8 8.8 H18.2 A1.8 1.8 0 0 1 20 10.6 V18.2 A1.8 1.8 0 0 1 18.2 20 H8.8 A1.8 1.8 0 0 1 7 18.2 V10.6 A1.8 1.8 0 0 1 8.8 8.8 Z",
                "复制账户名");
            copy.Click += async (_, _) => await CopyAccountNameAsync(account);

            var remove = IconActionButton(
                "M4 7 H20 M9.5 7 V4.5 H14.5 V7 M6.5 7 L7.5 20 H16.5 L17.5 7 M10 11 V16.5 M14 11 V16.5",
                "删除账户");
            remove.Click += (_, _) => ConfirmDeleteAccount(account);

            actions.Children.Add(copy);
            actions.Children.Add(remove);
            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);
        }

        var row = new Border
        {
            Child = grid,
            Height = 58,
            Padding = new Thickness(8, 0, 6, 0),
            CornerRadius = new CornerRadius(10),
            Background = active ? Res("QaAccentDimBrush") : Brushes.Transparent,
            BorderBrush = active ? Res("QaAccentBrush") : Brushes.Transparent,
            BorderThickness = new Thickness(1.5),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            // 点到右侧的复制 / 删除按钮上时不切换账户
            if (e.Source is Visual source && source.FindAncestorOfType<Button>() is not null) return;
            if (active)
            {
                CloseAccountPicker();
                return;
            }
            _services.Config.SetActiveAccount(account.Id);
            RefreshAccount();
            SetStatus(ModLang.F("已切换到 {0}。", account.Name));
            e.Handled = true;
        };

        _ = FillAccountAvatarAsync(avatar, account);
        return row;
    }

    private static Button IconActionButton(string data, string tip)
    {
        var button = new Button
        {
            Theme = (Avalonia.Styling.ControlTheme?)Application.Current?.Resources["QaIconButton"],
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            Content = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Width = 17,
                Height = 17,
                Stretch = Stretch.Uniform,
                Stroke = Res("QaTextDimBrush"),
                StrokeThickness = 1.7,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
            },
        };
        ToolTip.SetTip(button, tip);
        return button;
    }

    private async Task CopyAccountNameAsync(AccountInfo account)
    {
        var ok = await ModClipboard.SetTextAsync(TopLevel.GetTopLevel(this), account.Name);
        if (ok) SetStatus(ModLang.F("已复制账户名 {0}。", account.Name));
        else ModNotify.Warning("复制失败", "剪贴板被占用，请稍后再试。");
    }

    private void ConfirmDeleteAccount(AccountInfo account)
    {
        QaMessageBox.Show(
            "删除账户",
            ModLang.F("确定删除账户 {0}？删除后需要重新登录才能恢复。", account.Name),
            QaMessageBox.AccentRed,
            "删除",
            () =>
            {
                _services.Config.RemoveAccount(account.Id);
                var name = account.Name;
                RefreshAccount();
                OpenAccountPicker();
                SetStatus(ModLang.F("已删除账户 {0}。", name));
            });
    }

    /// <summary>列表里的第二行小字：正版验证 / 第三方验证 + 服务器名 / 离线账户。</summary>
    private string VerifyLabel(AccountInfo account)
    {
        switch (account.Mode)
        {
            case "msa":
                return "正版验证";
            case "external":
            {
                var server = _services.Config.AccountServerName(account.Id);
                if (string.IsNullOrWhiteSpace(server))
                {
                    var root = _services.Config.AccountApiRoot(account.Id);
                    try { server = string.IsNullOrWhiteSpace(root) ? "" : new Uri(root).Host; }
                    catch { server = ""; }
                }
                return string.IsNullOrWhiteSpace(server) ? ModLang.T("第三方验证") : ModLang.F("第三方验证 / {0}", server);
            }
            default:
                return "离线账户";
        }
    }

    /// <summary>给列表里的小头像换成该账户皮肤的头；拿不到就保留占位图。</summary>
    private async Task FillAccountAvatarAsync(Image image, AccountInfo account)
    {
        try
        {
            var head = await ModSkin.ResolveHeadAsync(_services.Http, _services.Config, account);
            if (head is null) return;
            Dispatcher.UIThread.Post(() => image.Source = head);
        }
        catch
        {
            // 网络不通就保持占位图
        }
    }

    private static IBrush? Res(string key) => Application.Current?.Resources[key] as IBrush;

    // ---------- 实例摘要 / 启动状态 ----------
    private string SelectedVersion => _services.Config.SelectedVersion;

    private static string LoaderLabel(string kind) => kind switch
    {
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "optifine" => "OptiFine",
        _ => "原版",
    };

    private static string LoaderLongLabel(string kind) => kind switch
    {
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "optifine" => "OptiFine",
        _ => "原版（Vanilla）",
    };

    private static string ReadVersionType(ModConfig cfg, string version)
    {
        try
        {
            var json = Path.Combine(cfg.GameRoot, "versions", version, version + ".json");
            if (!File.Exists(json)) return "release";
            return JsonNode.Parse(File.ReadAllText(json))?["type"]?.ToString() ?? "release";
        }
        catch
        {
            return "release";
        }
    }

    private static string InstanceDisplayName(ModConfig cfg, string version)
    {
        try
        {
            var key = Path.GetFullPath(Path.Combine(cfg.GameRoot, "versions", version));
            var name = cfg.Root["version_profiles"]?[key]?["display_name"]?.ToString();
            if (!string.IsNullOrWhiteSpace(name)) return name!;
        }
        catch
        {
            // 读不到就用版本号
        }
        return version;
    }

    /// <summary>启动按钮下面那行小字：显示当前选中的实例名，完整信息放到悬停提示里。</summary>
    private void UpdateLaunchCaption()
    {
        var sub = C<TextBlock>("LaunchSubText");
        var launch = C<Button>("LaunchButton");
        var version = SelectedVersion;
        if (version.Length == 0)
        {
            if (sub is not null) sub.Text = "还没有选择版本，点这里挑一个实例";
            if (launch is not null) ToolTip.SetTip(launch, "点击选择实例并启动（快捷键 ⌘/Ctrl + Enter）");
            return;
        }
        var display = InstanceDisplayName(_services.Config, version);
        if (sub is not null) sub.Text = display;
        if (launch is not null)
        {
            var loader = ModInstance.LoaderKind(_services.Config, version);
            var memory = ModLaunchSettings.Resolve(_services.Config, version).MemoryMb;
            var key = OperatingSystem.IsMacOS() ? "⌘ + Enter" : "Ctrl + Enter";
            ToolTip.SetTip(launch, $"Minecraft {version} · {LoaderLabel(loader)} · {memory} MB（{key}）");
        }
    }

    /// <summary>把实例图标、标签和摘要卡刷成当前选中的版本。</summary>
    private void RefreshInstanceInfo()
    {
        var cfg = _services.Config;
        var version = cfg.SelectedVersion;
        var hasVersion = !string.IsNullOrWhiteSpace(version);
        var loaderKind = hasVersion ? ModInstance.LoaderKind(cfg, version) : "none";
        var type = hasVersion ? ReadVersionType(cfg, version) : "release";

        var icon = C<Image>("InstanceIcon");
        if (icon is not null)
        {
            icon.Source = ModIcons.Load(hasVersion ? ModIcons.InstanceHeroFor(loaderKind, type) : "block_grass_hero");
            RenderOptions.SetBitmapInterpolationMode(icon, BitmapInterpolationMode.None);
        }

        var name = C<TextBlock>("InstanceName");
        if (name is not null) name.Text = hasVersion ? InstanceDisplayName(cfg, version) : "尚未选择版本";

        var settings = hasVersion ? ModLaunchSettings.Resolve(cfg, version) : null;
        var memory = settings?.MemoryMb ?? cfg.MemoryMb;
        var count = hasVersion ? ModLaunchSettings.LaunchCount(cfg, version) : 0;

        if (C<TextBlock>("InstanceVersionChip") is { } versionChip) versionChip.Text = hasVersion ? version : "未选择";
        if (C<TextBlock>("LoaderChip") is { } loaderChip) loaderChip.Text = LoaderLabel(loaderKind);
        if (C<TextBlock>("MemoryChip") is { } memoryChip) memoryChip.Text = $"{memory} MB";

        if (C<TextBlock>("InfoLoader") is { } infoLoader) infoLoader.Text = LoaderLongLabel(loaderKind);
        if (C<TextBlock>("InfoMemory") is { } infoMemory)
            infoMemory.Text = settings is null ? "—" : $"{memory} MB（{settings.MemorySource}）";
        if (C<TextBlock>("InfoJava") is { } infoJava)
        {
            var java = settings?.JavaPath ?? "";
            infoJava.Text = java.Length > 0 ? Path.GetFileName(java) : "自动探测";
            ToolTip.SetTip(infoJava, java.Length > 0 ? java : "启动时按版本要求自动挑选本机 Java");
        }
        if (C<TextBlock>("InfoCount") is { } infoCount)
            infoCount.Text = hasVersion ? $"已启动 {count} 次" : "—";

        // 还没选版本时，「实例选择」按钮用主题色描边 + 主题色文字强调，其余依赖实例的入口先禁用
        if (C<Button>("PickVersionButton") is { } pick)
        {
            if (hasVersion)
            {
                UiKit.BindBrush(pick, TemplatedControl.BorderBrushProperty, "QaLineStrongBrush");
                UiKit.BindBrush(pick, TemplatedControl.ForegroundProperty, "QaTextBrush");
                pick.FontWeight = FontWeight.Normal;
            }
            else
            {
                pick.BorderBrush = Res("QaAccentBrush");
                pick.Foreground = Res("QaAccentBrush");
                pick.FontWeight = FontWeight.SemiBold;
            }
        }
        if (C<Button>("VersionSettingsButton") is { } settingsButton) settingsButton.IsEnabled = hasVersion;
        if (C<Button>("ModsButton") is { } modsButton) modsButton.IsEnabled = hasVersion;

        UpdateLaunchCaption();
        UpdateGameState();
        UpdateDefaultStatus();
    }

    private void UpdateGameState()
    {
        UpdateLaunchCaption();
        var running = _services.Game.IsRunning;
        C<Button>("LaunchButton")!.IsVisible = !running;
        C<Button>("StopButton")!.IsVisible = running;
        if (!_launching)
        {
            var text = C<TextBlock>("LaunchText");
            if (text is not null) text.Text = "启动游戏";
        }
    }

    private void OnGameExited(int code)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateGameState();
            var reason = code == 0 ? null : ExplainExit(code);
            SetStatus(reason ?? (code == 0 ? ModLang.T("游戏已正常退出。") : ModLang.F("游戏已退出（退出码 {0}）。", code)));
        });
    }

    /// <summary>
    /// 从实例的 logs/latest.log 尾巴上捞一句能看懂的原因：模组前置缺失、Java 版本不对、
    /// 显存/OpenGL 报错这类，免得用户只看到「退出码 1」。
    /// </summary>
    private string? ExplainExit(int code)
    {
        try
        {
            var version = SelectedVersion;
            if (version.Length == 0) return null;
            var log = System.IO.Path.Combine(_services.Config.GameRoot, "versions", version, "logs", "latest.log");
            if (!File.Exists(log)) return null;

            var tail = "";
            using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var read = (int)Math.Min(stream.Length, 400_000);
                stream.Seek(-read, SeekOrigin.End);
                using var reader = new StreamReader(stream);
                tail = reader.ReadToEnd();
            }

            foreach (var line in tail.Split('\n').Reverse())
            {
                var text = line.Trim();
                if (text.Length == 0) continue;
                // 「- 安装 mezz_config，从 0.7.0 …」这种 Fabric 给的建议就是最想知道的那句
                if (text.StartsWith("- 安装 ", StringComparison.Ordinal) ||
                    text.Contains("没有安装它", StringComparison.Ordinal))
                    return ModLang.F("游戏缺少模组前置：{0}", text.TrimStart('-', ' '));
                if (text.Contains("Incompatible mods found", StringComparison.Ordinal))
                    return "游戏没启动：模组之间有冲突或缺少前置，详情看实例日志。";
                if (text.Contains("UnsupportedClassVersionError", StringComparison.Ordinal) ||
                    text.Contains("class file version", StringComparison.Ordinal))
                    return "游戏没启动：Java 版本太低，请在设置里换更高的 Java。";
                if (text.Contains("Pixel format not accelerated", StringComparison.Ordinal) ||
                    text.Contains("GLFW error", StringComparison.Ordinal))
                    return "游戏没启动：图形驱动/窗口初始化失败，详情看实例日志。";
            }

            return code == 0 ? null : ModLang.F("游戏已退出（退出码 {0}），详情看实例日志。", code);
        }
        catch
        {
            return null;
        }
    }

    private void SetStatus(string text)
    {
        _statusTouched = true;
        var status = C<TextBlock>("LaunchStatus");
        if (status is not null)
        {
            status.Text = text;
            status.IsVisible = true;
        }
        WinMain.Current?.SetHeaderStatus(text.Length > 24 ? text[..24] + "…" : text);
    }

    /// <summary>启动区下面那行小字：没有手动操作过时按「缺什么」给出下一步提示；默认状态不占位，保持侧栏比例。</summary>
    private void UpdateDefaultStatus()
    {
        if (_statusTouched || _launching || _services.Game.IsRunning) return;
        var status = C<TextBlock>("LaunchStatus");
        if (status is null) return;
        var hasVersion = !string.IsNullOrWhiteSpace(SelectedVersion);
        var account = _services.Config.ActiveAccount;
        var hasAccount = account is not null && !string.IsNullOrWhiteSpace(account.Name);
        status.Text = !hasVersion
            ? ModLang.T("home.hint.noVersion")
            : !hasAccount
                ? ModLang.T("home.hint.noAccount")
                : ModLang.T("home.hint.ready");
        status.IsVisible = false;
    }

    /// <summary>左侧主卡高度跟随内容区，铺满整列，比例与参考图一致。</summary>
    private void UpdateHeroHeight()
    {
        var card = C<Border>("HeroCard");
        if (card is null) return;
        // 页面上下各留 14 的边距
        var available = Bounds.Height - 28;
        card.MinHeight = available > 520 ? available : 520;
    }

    // ---------- 首页自定义背景图 ----------

    private void ApplyBackground()
    {
        var image = C<Image>("BackgroundImage");
        var veil = C<Border>("BackgroundVeil");
        if (image is null || veil is null) return;

        var cfg = _services.Config;
        var path = cfg.Text("", "appearance", "background_image").Trim();
        try
        {
            if (path.Length == 0 || !File.Exists(path))
            {
                image.IsVisible = false;
                veil.IsVisible = false;
                ApplyGlow(true);
                return;
            }

            var bitmap = new Bitmap(path);
            var opacity = Math.Clamp(cfg.Number(40, "appearance", "background_opacity"), 0, 100) / 100.0;
            var blur = Math.Clamp(cfg.Number(0, "appearance", "background_blur"), 0, 40);

            image.Source = bitmap;
            image.Opacity = opacity;
            image.Effect = blur > 0 ? new BlurEffect { Radius = blur } : null;
            image.IsVisible = true;
            veil.IsVisible = true;
            ApplyGlow(false);
        }
        catch
        {
            image.IsVisible = false;
            veil.IsVisible = false;
            ApplyGlow(true);
        }
    }

    /// <summary>首页顶部很淡的主题色渐变光晕：有自定义背景图时让位，没有时给页面一点层次。</summary>
    private void ApplyGlow(bool visible)
    {
        var glow = C<Border>("HomeGlow");
        if (glow is null) return;
        if (!visible)
        {
            glow.IsVisible = false;
            return;
        }
        var accent = ModTheme.ColorResource("QaAccentBrush", "#2B2F33");
        glow.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(Color.FromArgb(30, accent.R, accent.G, accent.B), 0),
                new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1),
            },
        };
        glow.IsVisible = true;
    }

    // ---------- 启动 ----------

    /// <summary>主窗口按 Cmd/Ctrl+Enter 时调到这里。</summary>
    public Task LaunchFromShortcutAsync() => LaunchAsync();

    private async Task LaunchAsync()
    {
        if (_launching || _services.Game.IsRunning) return;

        if (string.IsNullOrWhiteSpace(SelectedVersion))
        {
            // 还没选版本：直接点启动按钮就顺势弹出实例选择，选完继续启动
            SetStatus("还没选择版本：先选一个已安装的实例。");
            await PickVersionAsync();
            if (string.IsNullOrWhiteSpace(SelectedVersion)) return;
        }

        _launching = true;
        var button = C<Button>("LaunchButton")!;
        var launchText = C<TextBlock>("LaunchText")!;
        var progress = C<ProgressBar>("LaunchProgress");
        button.IsEnabled = false;
        if (progress is not null) progress.IsVisible = true;
        launchText.Text = "正在启动…";
        SetStatus("正在准备启动…");
        try
        {
            var error = await ModLaunch.Shared.LaunchAsync(SelectedVersion);
            if (error is not null)
            {
                SetStatus(error);
                ModNotify.Error("启动失败", error);
                return;
            }

            UpdateGameState();
            SetStatus("已启动游戏。");
            ModNotify.Info(ModLang.F("已启动 {0}", SelectedVersion), ModLang.T("游戏窗口马上出来"));
        }
        finally
        {
            _launching = false;
            button.IsEnabled = true;
            if (progress is not null) progress.IsVisible = false;
            UpdateGameState();
        }
    }

    private async Task PickVersionAsync()
    {
        var shell = WinMain.Current;
        if (shell is null) return;

        // 整页显示：换掉主窗口内容区，不另开窗口
        var tcs = new TaskCompletionSource<string?>();
        var dialog = new PageDownloadVersionPicker(_services.Repository, _services.Config);
        dialog.Completed += result =>
        {
            tcs.TrySetResult(result);
            shell.CloseFullPage();
        };
        shell.ShowFullPage(dialog);

        var picked = await tcs.Task;
        if (string.IsNullOrWhiteSpace(picked)) return;
        _services.Config.SelectedVersion = picked;
        _services.Config.Save();
        ModInstance.EnsureCurrent(_services.Config);
        RefreshInstanceInfo();
        SetStatus(ModLang.F("已选择版本 {0}。", picked));
    }

    private async Task OpenVersionSettingsAsync(string initialPage = "overview")
    {
        var version = SelectedVersion;
        if (string.IsNullOrWhiteSpace(version))
        {
            SetStatus("先选择版本，再打开版本设置。");
            return;
        }

        var shell = WinMain.Current;
        if (shell is null) return;

        // 整页显示：换掉主窗口内容区，不另开窗口
        var tcs = new TaskCompletionSource<bool>();
        var dialog = new PageInstanceSetup(version, _services.Config, initialPage);
        dialog.Completed += saved =>
        {
            tcs.TrySetResult(saved);
            shell.CloseFullPage();
        };
        shell.ShowFullPage(dialog);

        var saved = await tcs.Task;
        if (saved)
        {
            SetStatus(ModLang.F("{0} 的版本设置已保存。", version));
        }
        RefreshInstanceInfo();
    }

    private void OpenGameDirectory()
    {
        var cfg = _services.Config;
        var dir = string.IsNullOrWhiteSpace(SelectedVersion)
            ? cfg.GameRoot
            : ModInstance.Current(cfg);
        PageSetupActions.OpenPath(dir);
        SetStatus("已打开游戏目录。");
    }

    public void OnShown()
    {
        _statusTouched = false;
        RefreshAccount();
        RefreshInstanceInfo();
        UpdateGameState();
        UpdateDefaultStatus();
        ApplyBackground();
    }
}
