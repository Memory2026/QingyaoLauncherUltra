using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Qingyao.Core;
using Qingyao.Minecraft;

namespace Qingyao.Views;

public partial class HomePage : UserControl, IRefreshablePage
{
    private readonly AppServices _services = AppServices.Shared;
    private readonly StringBuilder _logBuffer = new();
    private bool _subscribed;

    public HomePage()
    {
        AvaloniaXamlLoader.Load(this);
        Wire();
        LoadAvatar();
        RefreshAccount();
        RefreshSummary();
        _ = RefreshStatusAsync();
        UpdateGameState();
    }

    // ---------- 控件快捷访问 ----------
    private T? C<T>(string name) where T : Control => this.FindControl<T>(name);

    private void Wire()
    {
        var offline = C<Button>("OfflineModeButton")!;
        var save = C<Button>("SaveOfflineButton")!;
        var launch = C<Button>("LaunchButton")!;
        var stop = C<Button>("StopButton")!;
        var pick = C<Button>("PickVersionButton")!;
        var versionSettings = C<Button>("VersionSettingsButton")!;
        var openDir = C<Button>("OpenGameDirButton")!;
        var logout = C<Button>("LogoutButton")!;
        var switchAccount = C<Button>("SwitchAccountButton")!;
        var clearLog = C<Button>("ClearLogButton")!;

        offline.Click += (_, _) => ShowOfflineForm();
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
        openDir.Click += (_, _) => OpenGameDir();
        logout.Click += (_, _) =>
        {
            _services.Config.ClearActiveAccount();
            RefreshAccount();
            RefreshSummary();
            SetStatus("已退出登录（账户仍保留在列表里）。");
        };
        switchAccount.Click += (_, _) => ToggleAccountList();
        clearLog.Click += (_, _) =>
        {
            _services.ClearLog();
            _logBuffer.Clear();
            C<TextBlock>("LogText")!.Text = "";
        };

        _services.Game.Exited += OnGameExited;
        if (!_subscribed)
        {
            _services.LogAppended += OnLogLine;
            _subscribed = true;
        }
    }

    private void LoadAvatar()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://Qingyao/Assets/face_placeholder.png"));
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
        var hint = C<TextBlock>("AccountHint")!;
        var loggedIn = C<StackPanel>("LoggedInPanel")!;
        var offlineForm = C<Grid>("OfflineForm")!;
        var statusAccount = C<TextBlock>("StatusAccount")!;

        if (account is not null && !string.IsNullOrWhiteSpace(account.Name))
        {
            title.Text = account.Name;
            sub.Text = "离线账户 · 已登录";
            hint.Text = $"UUID：{account.Uuid}";
            loggedIn.IsVisible = true;
            offlineForm.IsVisible = false;
            statusAccount.Text = account.Name;
            C<TextBox>("UsernameBox")!.Text = account.Name;
        }
        else
        {
            title.Text = "未登录";
            sub.Text = "先在下面选一种登录方式";
            hint.Text = "还没有账户，点下面的按钮创建第一个。";
            loggedIn.IsVisible = false;
            statusAccount.Text = "未登录";
        }

        C<StackPanel>("AccountListPanel")!.IsVisible = false;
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
        RefreshSummary();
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
            var button = new Button
            {
                Content = $"{account.Name}（{account.Mode}）",
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Theme = (ControlTheme?)Application.Current?.Resources["QaButton"],
            };
            button.Click += (_, _) =>
            {
                _services.Config.SetActiveAccount(account.Id);
                RefreshAccount();
                RefreshSummary();
                SetStatus($"已切换到 {account.Name}。");
            };
            panel.Children.Add(button);
        }

        panel.IsVisible = true;
    }

    // ---------- 启动摘要 / 状态 ----------
    private string SelectedVersion => _services.Config.SelectedVersion;

    private void RefreshSummary()
    {
        var version = SelectedVersion;
        var settings = LaunchSettingsResolver.Resolve(_services.Config, version);
        var loader = string.IsNullOrEmpty(version)
            ? "原版（Vanilla）"
            : version.Contains("forge", StringComparison.OrdinalIgnoreCase) ? "Forge"
            : version.Contains("fabric", StringComparison.OrdinalIgnoreCase) ? "Fabric"
            : "原版（Vanilla）";

        C<TextBlock>("LaunchSummary")!.Text =
            $"版本：{(string.IsNullOrWhiteSpace(version) ? "未选择" : version)}　加载器：{loader}　内存：{settings.MemoryMb} MB";
        C<TextBlock>("StatusVersion")!.Text = string.IsNullOrWhiteSpace(version) ? "—" : version;
        C<TextBlock>("StatusMemory")!.Text = $"{settings.MemoryMb} MB（{settings.MemorySource}）";
    }

    private async Task RefreshStatusAsync()
    {
      try
      {
        var gameRoot = _services.Config.GameRoot;
        var version = SelectedVersion;
        var required = 0;
        if (!string.IsNullOrWhiteSpace(version))
        {
            try
            {
                var detail = await _services.Repository.LoadDetailAsync(gameRoot, version);
                required = detail.JavaMajor;
            }
            catch
            {
                required = 0;
            }
        }

        var runtimes = await Task.Run(() => JavaDetector.Detect(gameRoot, _services.Config.JavaPath));
        var best = JavaDetector.PickBest(runtimes, required > 0 ? required : 21);
        var javaText = C<TextBlock>("StatusJava")!;
        if (best is null)
        {
            javaText.Text = "未检测到 Java（可在设置里指定）";
        }
        else
        {
            var need = required > 0 ? $"　需要 Java {required}" : "";
            javaText.Text = $"Java {best.Major} · {best.Source}{need}";
        }
      }
      catch (Exception ex)
      {
        _services.AppendLog($"状态刷新失败：{ex.Message}");
        C<TextBlock>("StatusJava")!.Text = "检测失败（可在设置里手动指定 Java）";
      }
    }

    private void UpdateGameState()
    {
        var running = _services.Game.IsRunning;
        C<Button>("LaunchButton")!.IsVisible = !running;
        C<Button>("StopButton")!.IsVisible = running;
        C<TextBlock>("StatusGame")!.Text = running ? "运行中" : "未启动";
    }

    private void OnGameExited(int code)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateGameState();
            SetStatus(code == 0 ? "游戏已正常退出。" : $"游戏已退出（退出码 {code}），可在日志里找原因。");
        });
    }

    private void OnLogLine(string line)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _logBuffer.AppendLine(line);
            var text = _logBuffer.ToString();
            if (text.Length > 20000) text = text[^20000..];
            C<TextBlock>("LogText")!.Text = text;
            C<ScrollViewer>("LogScroll")?.ScrollToEnd();
            if (_services.Game.IsRunning) UpdateGameState();
        });
    }

    private void SetStatus(string text)
    {
        C<TextBlock>("LaunchStatus")!.Text = text;
        MainWindow.Current?.SetHeaderStatus(text.Length > 24 ? text[..24] + "…" : text);
    }

    // ---------- 启动 ----------
    private async Task LaunchAsync()
    {
        var button = C<Button>("LaunchButton")!;
        button.IsEnabled = false;
        SetStatus("正在准备启动…");
        try
        {
            var error = await LaunchCoordinator.Shared.LaunchAsync(SelectedVersion);
            if (error is not null)
            {
                SetStatus(error);
                return;
            }

            UpdateGameState();
            RefreshSummary();
            SetStatus("已启动游戏，日志实时显示在右侧。");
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
        var dialog = new VersionPickerWindow(_services.Repository, _services.Config);
        var picked = await dialog.ShowDialog<string?>(owner);
        if (string.IsNullOrWhiteSpace(picked)) return;
        _services.Config.SelectedVersion = picked;
        _services.Config.Save();
        RefreshSummary();
        await RefreshStatusAsync();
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
        var dialog = new VersionSettingsWindow(version, _services.Config);
        var saved = await dialog.ShowDialog<bool>(owner);
        if (saved)
        {
            RefreshSummary();
            await RefreshStatusAsync();
            SetStatus($"{version} 的版本设置已保存。");
        }
    }

    private void OpenGameDir()
    {
        var path = _services.Config.GameRoot;
        try
        {
            Directory.CreateDirectory(path);
            if (OperatingSystem.IsMacOS()) Process.Start("open", path);
            else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer", path) { UseShellExecute = true });
            else Process.Start("xdg-open", path);
        }
        catch (Exception ex)
        {
            SetStatus($"打开目录失败：{ex.Message}");
        }
    }

    public void OnShown()
    {
        RefreshAccount();
        RefreshSummary();
        UpdateGameState();
        _ = RefreshStatusAsync();
    }
}
