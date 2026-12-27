using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
namespace Qingyao;

public partial class PageLaunchHome : UserControl, IRefreshablePage
{
    private readonly ModServices _services = ModServices.Shared;
    private readonly StringBuilder _logBuffer = new();
    private bool _subscribed;
    private MenuItem? _switchAccountItem;
    private MenuItem? _logoutItem;

    public PageLaunchHome()
    {
        AvaloniaXamlLoader.Load(this);
        Wire();
        LoadAvatar();
        RefreshAccount();
        UpdateGameState();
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

        _services.Game.Exited += OnGameExited;
        if (!_subscribed)
        {
            _services.LogAppended += OnLogLine;
            _subscribed = true;
        }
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
        external.Click += async (_, _) => await LoginExternalAsync();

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
            host.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(host).Properties.IsLeftButtonPressed) return;
                ToggleAccountList();
                e.Handled = true;
            };
        }

        Hook(C<Image>("AvatarImage")?.Parent as Control);
        Hook(C<TextBlock>("AccountTitle")?.Parent as Control);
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
        image.Width = 76;
        image.Height = 76;
    }

    /// <summary>账户换了就换成这个账户皮肤的头像；拿不到皮肤时保留占位图。</summary>
    private async System.Threading.Tasks.Task RefreshAvatarAsync()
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
            image.Width = 72;
            image.Height = 72;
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
        var offlineForm = C<Grid>("OfflineForm")!;

        if (account is not null && !string.IsNullOrWhiteSpace(account.Name))
        {
            title.Text = account.Name;
            sub.Text = account.Mode switch
            {
                "msa" => "微软正版 · 已登录",
                "external" => ExternalAccountLabel(cfg),
                _ => "离线账户 · 已登录",
            };
            offlineForm.IsVisible = false;
            C<TextBox>("UsernameBox")!.Text = account.Name;
            if (_switchAccountItem is not null) _switchAccountItem.IsEnabled = true;
            if (_logoutItem is not null) _logoutItem.IsEnabled = true;
        }
        else
        {
            title.Text = "未登录";
            sub.Text = "点右上角图标选择登录方式";
            if (_switchAccountItem is not null) _switchAccountItem.IsEnabled = false;
            if (_logoutItem is not null) _logoutItem.IsEnabled = false;
        }

        C<StackPanel>("AccountListPanel")!.IsVisible = false;
        _ = RefreshAvatarAsync();
    }

    private string ExternalAccountLabel(ModConfig cfg)
    {
        var apiRoot = cfg.Root["auth"]?["external_api_root"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(apiRoot)) return "外置登录 · 已登录";
        try
        {
            return $"外置登录 · {new Uri(apiRoot).Host}";
        }
        catch
        {
            return "外置登录 · 已登录";
        }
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
        if (account is not null) SetStatus($"正版账户 {account.Name} 已登录。");
        else if (!string.IsNullOrWhiteSpace(error)) SetStatus(error);
        else if (cancelled) SetStatus("已取消正版登录。");
    }

    private async System.Threading.Tasks.Task LoginExternalAsync()
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;
        try
        {
            var dialog = new PageLoginAuthlib();
            var result = await dialog.ShowDialog<AccountInfo?>(owner);
            if (result is not null)
            {
                RefreshAccount();
                SetStatus($"外置账户 {result.Name} 已登录。");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[login:external] " + ex);
            SetStatus("外置登录窗口打不开：" + ex.Message);
        }
    }

    private void ShowOfflineForm()
    {
        C<Grid>("OfflineForm")!.IsVisible = true;
        var box = C<TextBox>("UsernameBox")!;
        if (string.IsNullOrWhiteSpace(box.Text))
        {
            var saved = _services.Config.Root["auth"]?["offline_username"]?.ToString();
            if (!string.IsNullOrWhiteSpace(saved)) box.Text = saved;
        }
        box.Focus();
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
        SetStatus($"已保存离线账户 {name}。");
    }

    /// <summary>账户列表：头像 + 名字 + 「正版验证 / 第三方验证 / 离线账户」一行小字，整行可点切换。</summary>
    private void ToggleAccountList()
    {
        var panel = C<StackPanel>("AccountListPanel")!;
        if (panel.IsVisible)
        {
            panel.IsVisible = false;
            return;
        }

        panel.Children.Clear();
        var accounts = _services.Config.Accounts.Where(a => !string.IsNullOrWhiteSpace(a.Name)).ToList();
        if (accounts.Count == 0)
        {
            var empty = new TextBlock { Text = "还没有保存过账户。", Classes = { "dim" } };
            panel.Children.Add(empty);
        }

        foreach (var account in accounts)
        {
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
                CornerRadius = new CornerRadius(8),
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
                Margin = new Thickness(11, 0, 8, 0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Children = { name, sub },
            };

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            Grid.SetColumn(texts, 1);
            grid.Children.Add(avatarBox);
            grid.Children.Add(texts);

            var active = account.Id == _services.Config.ActiveAccountId;
            var button = new Button
            {
                Content = grid,
                Height = 58,
                Padding = new Thickness(7, 0),
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                Theme = (ControlTheme?)Application.Current?.Resources["QaGhostButton"],
                Background = active ? Res("QaSurface2Brush") : Brushes.Transparent,
            };
            button.Click += (_, _) =>
            {
                _services.Config.SetActiveAccount(account.Id);
                RefreshAccount();
                SetStatus($"已切换到 {account.Name}。");
            };
            panel.Children.Add(button);

            _ = FillAccountAvatarAsync(avatar, account);
        }

        panel.IsVisible = true;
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
                return string.IsNullOrWhiteSpace(server) ? "第三方验证" : $"第三方验证 / {server}";
            }
            default:
                return "离线账户";
        }
    }

    /// <summary>给列表里的小头像换成该账户皮肤的头；拿不到就保留占位图。</summary>
    private async System.Threading.Tasks.Task FillAccountAvatarAsync(Image image, AccountInfo account)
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

    // ---------- 启动摘要 / 状态 ----------
    private string SelectedVersion => _services.Config.SelectedVersion;

    /// <summary>启动按钮下面那行小字：显示当前选中的实例名。</summary>
    private void UpdateLaunchCaption()
    {
        var sub = C<TextBlock>("LaunchSubText");
        if (sub is null) return;
        sub.Text = SelectedVersion.Length > 0 ? SelectedVersion : "尚未选择版本";
    }

    private void UpdateGameState()
    {
        UpdateLaunchCaption();
        var running = _services.Game.IsRunning;
        C<Button>("LaunchButton")!.IsVisible = !running;
        C<Button>("StopButton")!.IsVisible = running;
    }

    private void OnGameExited(int code)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateGameState();
            SetStatus(code == 0 ? "游戏已正常退出。" : $"游戏已退出（退出码 {code}）。");
        });
    }

    private void OnLogLine(string line)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _logBuffer.AppendLine(line);
            var text = _logBuffer.ToString();
            if (text.Length > 20000) text = text[^20000..];
            if (_services.Game.IsRunning) UpdateGameState();
        });
    }

    private void SetStatus(string text)
    {
        C<TextBlock>("LaunchStatus")!.Text = text;
        WinMain.Current?.SetHeaderStatus(text.Length > 24 ? text[..24] + "…" : text);
    }

    // ---------- 启动 ----------
    private async Task LaunchAsync()
    {
        var button = C<Button>("LaunchButton")!;
        button.IsEnabled = false;
        SetStatus("正在准备启动…");
        try
        {
            var error = await ModLaunch.Shared.LaunchAsync(SelectedVersion);
            if (error is not null)
            {
                SetStatus(error);
                return;
            }

            UpdateGameState();
            SetStatus("已启动游戏。");
        }
        finally
        {
            button.IsEnabled = true;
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
        UpdateLaunchCaption();
        SetStatus($"已选择版本 {picked}。");
    }

    private async Task OpenVersionSettingsAsync()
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
        var dialog = new PageInstanceSetup(version, _services.Config);
        dialog.Completed += saved =>
        {
            tcs.TrySetResult(saved);
            shell.CloseFullPage();
        };
        shell.ShowFullPage(dialog);

        var saved = await tcs.Task;
        if (saved)
        {
            SetStatus($"{version} 的版本设置已保存。");
        }
    }

    public void OnShown()
    {
        RefreshAccount();
        UpdateLaunchCaption();
        UpdateGameState();
    }
}
