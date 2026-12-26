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

    private void LoadAvatar()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://Qingyao/Images/face_placeholder.png"));
            var bitmap = new Bitmap(stream);
            C<Image>("AvatarImage")!.Source = bitmap;
        }
        catch
        {
            // 素材缺失不影响功能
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
            var modeLabel = account.Mode switch
            {
                "msa" => "微软正版",
                "external" => "外置登录",
                _ => "离线",
            };
            var button = new Button
            {
                Content = $"{account.Name}（{modeLabel}）",
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Theme = (ControlTheme?)Application.Current?.Resources["QaButton"],
            };
            button.Click += (_, _) =>
            {
                _services.Config.SetActiveAccount(account.Id);
                RefreshAccount();
                SetStatus($"已切换到 {account.Name}。");
            };
            panel.Children.Add(button);
        }

        panel.IsVisible = true;
    }

    // ---------- 启动摘要 / 状态 ----------
    private string SelectedVersion => _services.Config.SelectedVersion;

    private void UpdateGameState()
    {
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
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;
        var dialog = new PageDownloadVersionPicker(_services.Repository, _services.Config);
        var picked = await dialog.ShowDialog<string?>(owner);
        if (string.IsNullOrWhiteSpace(picked)) return;
        _services.Config.SelectedVersion = picked;
        _services.Config.Save();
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

        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;
        var dialog = new PageInstanceSetup(version, _services.Config);
        var saved = await dialog.ShowDialog<bool>(owner);
        if (saved)
        {
            SetStatus($"{version} 的版本设置已保存。");
        }
    }

    public void OnShown()
    {
        RefreshAccount();
        UpdateGameState();
    }
}
