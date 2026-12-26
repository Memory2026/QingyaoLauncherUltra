using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Qingyao.Core;
using Qingyao.Minecraft;

namespace Qingyao.Views;

public partial class VersionsPage : UserControl, IRefreshablePage
{
    private readonly AppServices _services = AppServices.Shared;
    private List<ManifestVersion> _all = new();
    private List<ManifestVersion> _filtered = new();
    private readonly List<LocalVersion> _installed = new();
    private CancellationTokenSource? _installCts;
    private bool _busy;

    public VersionsPage()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Button>("RefreshButton")!.Click += async (_, _) => await LoadManifestAsync(force: true);
        this.FindControl<Button>("InstallButton")!.Click += async (_, _) => await InstallSelectedAsync();
        this.FindControl<Button>("SelectButton")!.Click += (_, _) => SelectInstalled();
        this.FindControl<Button>("LaunchButton")!.Click += async (_, _) => await LaunchInstalledAsync();
        this.FindControl<TextBox>("SearchBox")!.TextChanged += (_, _) => ApplyFilter();
        this.FindControl<ComboBox>("TypeFilter")!.SelectionChanged += (_, _) => ApplyFilter();
        this.FindControl<TextBlock>("GameRootText")!.Text = $"游戏目录 {_services.Config.GameRoot}";
        this.FindControl<Button>("VersionTabButton")!.Click += (_, _) => ShowTab(versions: true);
        this.FindControl<Button>("ModsTabButton")!.Click += (_, _) => ShowTab(versions: false);

        _ = LoadManifestAsync();
        RefreshInstalled();
    }

    public void OnShown()
    {
        this.FindControl<TextBlock>("GameRootText")!.Text = $"游戏目录 {_services.Config.GameRoot}";
        if (_modsTab)
            this.FindControl<ModsPane>("ModsHost")?.Refresh();
        else
            RefreshInstalled();
    }

    private bool _modsTab;

    /// <summary>「游戏版本 / 模组」两个页签；模组页自己管理刷新，切回来时重扫一次目录。</summary>
    private void ShowTab(bool versions)
    {
        _modsTab = !versions;
        this.FindControl<Grid>("VersionPane")!.IsVisible = versions;
        this.FindControl<StackPanel>("VersionStatusPanel")!.IsVisible = versions;
        this.FindControl<ModsPane>("ModsHost")!.IsVisible = !versions;
        this.FindControl<Button>("VersionTabButton")!.Theme =
            (Avalonia.Styling.ControlTheme?)Application.Current?.Resources[versions ? "QaPrimaryButton" : "QaButton"];
        this.FindControl<Button>("ModsTabButton")!.Theme =
            (Avalonia.Styling.ControlTheme?)Application.Current?.Resources[versions ? "QaButton" : "QaPrimaryButton"];
        this.FindControl<TextBlock>("PageSubtitle")!.Text = versions
            ? "从 Mojang 官方清单下载原版：版本 json、客户端 jar、依赖库与资源文件都会校验后落盘。"
            : "本机 mods 目录里的模组：安装、启用 / 禁用、删除，不联网下载。";

        if (!versions) this.FindControl<ModsPane>("ModsHost")?.Refresh();
    }

    private async Task LoadManifestAsync(bool force = false)
    {
        if (_busy) return;
        _busy = true;
        SetStatus("正在获取官方版本清单…");
        try
        {
            var (versions, latestRelease, _) = await _services.Repository.GetManifestAsync(force);
            _all = versions;
            ApplyFilter();
            var index = _filtered.FindIndex(v => v.Id == latestRelease);
            if (index >= 0)
            {
                this.FindControl<ListBox>("OfficialList")!.SelectedIndex = index;
            }
            SetStatus($"清单已更新：共 {_all.Count} 个版本，最新正式版 {latestRelease}。");
        }
        catch (Exception ex)
        {
            SetStatus($"获取版本清单失败：{ex.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    private void ApplyFilter()
    {
        var filter = this.FindControl<ComboBox>("TypeFilter")!.SelectedIndex;
        var search = this.FindControl<TextBox>("SearchBox")!.Text?.Trim() ?? "";
        IEnumerable<ManifestVersion> query = _all;

        query = filter switch
        {
            0 => query.Where(v => v.Type == "release"),
            1 => query.Where(v => v.Type == "snapshot"),
            _ => query,
        };

        if (search.Length > 0)
            query = query.Where(v => v.Id.Contains(search, StringComparison.OrdinalIgnoreCase));

        _filtered = query.ToList();
        this.FindControl<ListBox>("OfficialList")!.ItemsSource = _filtered;
    }

    private void RefreshInstalled()
    {
        _installed.Clear();
        _installed.AddRange(_services.Repository.GetLocalVersions(_services.Config.GameRoot));
        var list = this.FindControl<ListBox>("InstalledList")!;
        list.ItemsSource = null;
        list.ItemsSource = _installed;

        var current = _services.Config.SelectedVersion;
        var index = _installed.FindIndex(v => v.Id == current);
        if (index >= 0) list.SelectedIndex = index;
    }

    private void SelectInstalled()
    {
        if (this.FindControl<ListBox>("InstalledList")!.SelectedItem is not LocalVersion version) return;
        _services.Config.SelectedVersion = version.Id;
        _services.Config.Save();
        SetStatus($"当前版本已设为 {version.Id}。");
    }

    private async Task LaunchInstalledAsync()
    {
        if (this.FindControl<ListBox>("InstalledList")!.SelectedItem is not LocalVersion version) return;
        _services.Config.SelectedVersion = version.Id;
        _services.Config.Save();
        SetStatus($"正在启动 {version.Id}…");
        var error = await LaunchCoordinator.Shared.LaunchAsync(version.Id);
        SetStatus(error ?? $"{version.Id} 已启动。");
    }

    private async Task InstallSelectedAsync()
    {
        if (_busy) return;
        if (this.FindControl<ListBox>("OfficialList")!.SelectedItem is not ManifestVersion target)
        {
            SetStatus("先在左侧选中一个版本。");
            return;
        }

        _busy = true;
        _installCts = new CancellationTokenSource();
        var progressBar = this.FindControl<ProgressBar>("InstallProgress")!;
        var installButton = this.FindControl<Button>("InstallButton")!;
        progressBar.IsVisible = true;
        progressBar.Value = 0;
        installButton.IsEnabled = false;

        var progress = new Progress<InstallProgress>(p =>
        {
            progressBar.Value = p.Fraction;
            if (p.Total > 0)
            {
                var mb = p.BytesTotal > 0 ? $"　{FormatBytes(p.BytesDone)} / {FormatBytes(p.BytesTotal)}" : "";
                SetStatus($"{p.Stage}：{p.Done}/{p.Total}{mb}　{p.Current}");
            }
            else
            {
                SetStatus($"{p.Stage}：{p.Message}");
            }
        });

        try
        {
            await _services.Installer.InstallAsync(target.Id, _services.Config.GameRoot, progress, _installCts.Token);
            progressBar.Value = 1;
            SetStatus($"{target.Id} 安装完成，可以在右侧「本机已安装」里选中后启动。");
            RefreshInstalled();
        }
        catch (OperationCanceledException)
        {
            SetStatus("安装已取消。");
        }
        catch (Exception ex)
        {
            SetStatus($"安装失败：{ex.Message}");
        }
        finally
        {
            installButton.IsEnabled = true;
            _busy = false;
            _installCts?.Dispose();
            _installCts = null;
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.#} {units[unit]}";
    }

    private void SetStatus(string text)
    {
        Dispatcher.UIThread.Post(() => this.FindControl<TextBlock>("StatusText")!.Text = text);
    }
}
