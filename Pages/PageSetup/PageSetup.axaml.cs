using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
namespace Qingyao;

public partial class PageSetup : UserControl, IRefreshablePage
{
    private readonly ModServices _services = ModServices.Shared;

    public PageSetup()
    {
        AvaloniaXamlLoader.Load(this);
        Load();

        this.FindControl<Button>("BrowseGameDirButton")!.Click += async (_, _) => await PickFolderAsync();
        this.FindControl<Button>("BrowseJavaButton")!.Click += async (_, _) => await PickJavaAsync();
        this.FindControl<Button>("DetectJavaButton")!.Click += async (_, _) => await DetectJavaAsync();
        this.FindControl<Button>("OpenDataButton")!.Click += (_, _) => OpenPath(ModBase.DataDir);
        this.FindControl<Button>("OpenLogsButton")!.Click += (_, _) => OpenPath(ModBase.LogsDir);
        this.FindControl<Button>("SaveButton")!.Click += (_, _) => Save();

        this.FindControl<TextBlock>("AboutText")!.Text =
            $"Qingyao {ModBase.AppVersion}（Avalonia 迁移版）。\n" +
            $"启动器文件夹：{ModBase.HomeDir}\n" +
            $"数据目录：{ModBase.DataDir}\n" +
            $"配置文件：{ModBase.ConfigPath}\n" +
            "这一版已完成：账户（离线 / 微软正版 / 外置登录）、版本安装、启动、设置；\n" +
            "主题仍按 config.json 的 appearance.theme 生效（切换界面已移除）；\n" +
            "仍在 Python 版里的：资源与模组下载、联机、音乐。";
    }

    private void Load()
    {
        var cfg = _services.Config;
        this.FindControl<TextBox>("GameDirBox")!.Text = cfg.GameRoot;
        this.FindControl<TextBox>("JavaBox")!.Text = cfg.JavaPath;
        this.FindControl<NumericUpDown>("MemoryBox")!.Value = cfg.MemoryMb;
        this.FindControl<TextBox>("JvmBox")!.Text = cfg.JvmArguments;
    }

    private async Task PickFolderAsync()
    {
        var top = TopLevel.GetTopLevel(this)!;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择游戏目录",
            AllowMultiple = false,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } path)
            this.FindControl<TextBox>("GameDirBox")!.Text = path;
    }

    private async Task PickJavaAsync()
    {
        var top = TopLevel.GetTopLevel(this)!;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择 java 可执行文件",
            AllowMultiple = false,
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } path)
            this.FindControl<TextBox>("JavaBox")!.Text = path;
    }

    private async Task DetectJavaAsync()
    {
        var result = this.FindControl<TextBlock>("JavaResult")!;
        result.Text = "正在探测…";
        var gameRoot = this.FindControl<TextBox>("GameDirBox")!.Text?.Trim() ?? ModBase.DefaultGameRoot;
        var runtimes = await Task.Run(() => ModJava.Detect(gameRoot, null));
        if (runtimes.Count == 0)
        {
            result.Text = "没有探测到 Java。可以点「浏览…」手动指定 java 可执行文件。";
            return;
        }

        result.Text = string.Join("\n", runtimes.Select(r => $"Java {r.Major} · {r.VersionText} · {r.Source}\n    {r.ExePath}"));
    }

    private void Save()
    {
        var cfg = _services.Config;
        var gameDir = this.FindControl<TextBox>("GameDirBox")!.Text?.Trim() ?? "";
        if (gameDir.Length > 0 && !Path.IsPathRooted(gameDir))
        {
            this.FindControl<TextBlock>("SaveHint")!.Text = "游戏目录必须是绝对路径，没有保存。";
            return;
        }

        cfg.GameRoot = gameDir;
        cfg.JavaPath = this.FindControl<TextBox>("JavaBox")!.Text?.Trim() ?? "";
        cfg.MemoryMb = (int)(this.FindControl<NumericUpDown>("MemoryBox")!.Value ?? 2048);
        cfg.JvmArguments = this.FindControl<TextBox>("JvmBox")!.Text ?? "";
        cfg.Save();
        this.FindControl<TextBlock>("SaveHint")!.Text = $"已保存：{DateTime.Now:HH:mm:ss}。内存 {cfg.MemoryMb} MB。";
    }

    private void OpenPath(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            if (OperatingSystem.IsMacOS()) Process.Start("open", path);
            else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer", path) { UseShellExecute = true });
            else Process.Start("xdg-open", path);
        }
        catch
        {
            // 打不开目录不算致命错误
        }
    }

    public void OnShown()
    {
        Load();
    }
}
