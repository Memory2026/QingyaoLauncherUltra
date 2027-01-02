using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

namespace Qingyao;

/// <summary>拖入整合包后的确认卡片：确认 → 装原版 / 加载器 / 把整合包内容下完。</summary>
public partial class PageModPackDrop : UserControl, IBuiltinModal
{
    private readonly ModPackInfo _pack;
    private readonly bool _errorOnly;
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _done;

    public event Action<ModPackResult>? Finished;

    public PageModPackDrop() : this(ModPackInfo.Fail(""), false) { }

    public PageModPackDrop(ModPackInfo pack) : this(pack, false) { }

    public PageModPackDrop(ModPackInfo pack, bool errorOnly)
    {
        AvaloniaXamlLoader.Load(this);
        _pack = pack;
        _errorOnly = errorOnly;

        var install = this.FindControl<Button>("InstallButton")!;
        var cancel = this.FindControl<Button>("CancelButton")!;
        var nameBox = this.FindControl<TextBox>("NameBox")!;

        cancel.Click += (_, _) => Close();
        install.Click += async (_, _) => await OnInstallAsync().ConfigureAwait(true);
        nameBox.TextChanged += (_, _) => ValidateName();
        this.FindControl<Button>("MinimizeButton")!.Click += (_, _) => Minimize();

        Fill();
    }

    private void Fill()
    {
        var kicker = this.FindControl<TextBlock>("Kicker")!;
        var icon = this.FindControl<Image>("PackIcon")!;
        var name = this.FindControl<TextBlock>("PackName")!;
        var meta = this.FindControl<TextBlock>("PackMeta")!;
        var mc = this.FindControl<TextBlock>("McText")!;
        var loader = this.FindControl<TextBlock>("LoaderText")!;
        var files = this.FindControl<TextBlock>("FilesText")!;
        var note = this.FindControl<TextBlock>("NoteText")!;
        var status = this.FindControl<TextBlock>("StatusText")!;
        var nameBox = this.FindControl<TextBox>("NameBox")!;
        var install = this.FindControl<Button>("InstallButton")!;
        var nameGroup = this.FindControl<StackPanel>("NameGroup");

        icon.Source = ModIcons.Load("block_grass_hero");

        if (!_pack.Ok)
        {
            kicker.Text = "没能识别";
            name.Text = "这个文件装不了";
            meta.Text = Path.GetFileName(_pack.Message);
            mc.Text = "—";
            loader.Text = "—";
            files.Text = "—";
            note.Text = _pack.Message;
            note.Foreground = (IBrush?)Application.Current?.Resources["QaErrorBrush"] ?? Brushes.IndianRed;
            status.IsVisible = false;
            if (nameGroup is not null) nameGroup.IsVisible = false;
            install.IsVisible = false;
            this.FindControl<Button>("CancelButton")!.Content = "知道了";
            return;
        }

        kicker.Text = $"识别到{_pack.SourceLabel}";
        name.Text = _pack.Kind == "jar" ? _pack.Name : $"{_pack.Name} {_pack.Version}".Trim();
        meta.Text = _pack.Kind switch
        {
            "curseforge" => string.IsNullOrWhiteSpace(_pack.Author) ? "CurseForge" : $"CurseForge · {_pack.Author}",
            "modrinth" => "Modrinth",
            "twitch" => "CurseForge · 旧版导出",
            "raw" => "压缩包里没有清单，按普通整合包解压安装",
            "jar" => "单个模组，直接放进 mods",
            _ => "",
        };

        if (_pack.Kind == "jar")
        {
            mc.Text = "跟当前实例走";
            loader.Text = "—";
            files.Text = "1 个模组";
            note.Text = "放进当前选中版本的 mods 目录（版本隔离），换个版本不会互相影响。";
            if (nameGroup is not null) nameGroup.IsVisible = false;
        }
        else
        {
            mc.Text = string.IsNullOrWhiteSpace(_pack.Minecraft) ? "未标注" : _pack.Minecraft;
            loader.Text = _pack.LoaderLabel;
            var manual = _pack.ManualCount;
            files.Text = _pack.Kind == "raw"
                ? "整包解压"
                : $"{_pack.Files.Count} 个" + (manual > 0 ? $"（其中 {manual} 个需手动下载）" : "");
            note.Text = "版本隔离：整合包自带的 config、资源包、mods 全部铺进这个版本自己的目录（versions/<实例名>）。";
        }

        var defaultName = ModPack.SafeName(_pack.Name);
        if (defaultName.Length == 0) defaultName = "整合包";
        var versions = Path.Combine(ModServices.Shared.Config.GameRoot, "versions");
        if (Directory.Exists(Path.Combine(versions, defaultName)) && !string.IsNullOrWhiteSpace(_pack.Version))
            defaultName = $"{defaultName} {_pack.Version}".Trim();
        nameBox.Text = defaultName;

        status.Text = "确认后开始安装。";
        ValidateName();
    }

    private bool ValidateName()
    {
        var install = this.FindControl<Button>("InstallButton")!;
        var hint = this.FindControl<TextBlock>("NameHint")!;
        var box = this.FindControl<TextBox>("NameBox")!;
        if (_pack.Kind == "jar")
        {
            hint.IsVisible = false;
            install.IsEnabled = true;
            return true;
        }

        var name = ModPack.SafeName(box.Text ?? "");
        string? error = null;
        if (name.Length == 0) error = "实例名不能为空。";
        else if (Directory.Exists(Path.Combine(ModServices.Shared.Config.GameRoot, "versions", name)))
            error = $"已经有叫「{name}」的实例了，换一个名字。";

        if (error is null)
        {
            hint.IsVisible = false;
            install.IsEnabled = !_busy;
            return true;
        }

        hint.Text = error;
        hint.Foreground = (IBrush?)Application.Current?.Resources["QaErrorBrush"] ?? Brushes.IndianRed;
        hint.IsVisible = true;
        install.IsEnabled = false;
        return false;
    }

    private async Task OnInstallAsync()
    {
        if (_busy) return;

        // 已经装完了：这个按钮就变成“完成”
        var install = this.FindControl<Button>("InstallButton")!;
        if (_done)
        {
            Close();
            return;
        }

        if (!_errorOnly && !ValidateName()) return;

        _busy = true;
        install.IsEnabled = false;
        this.FindControl<TextBox>("NameBox")!.IsEnabled = false;
        var bar = this.FindControl<ProgressBar>("Bar")!;
        var status = this.FindControl<TextBlock>("StatusText")!;
        bar.IsVisible = true;
        bar.Value = 0;

        var job = ModDownloads.Begin(_pack.Name.Length > 0 ? _pack.Name : "整合包", "整合包安装");
        var progress = new Progress<InstallProgress>(p =>
        {
            if (p.Total > 0) bar.Value = Math.Clamp((double)p.Done / p.Total, 0, 1);
            ModDownloads.Report(job, p);
            status.Text = p.Message.Length > 0 ? p.Message : $"{p.Stage}：{p.Done}/{p.Total}";
        });

        _cts = new CancellationTokenSource();
        var name = ModPack.SafeName(this.FindControl<TextBox>("NameBox")!.Text ?? "");
        var result = await ModPack.InstallAsync(_pack, name, ModServices.Shared.Config.GameRoot, progress, _cts.Token,
                ModServices.Shared.Config.SelectedVersion)
            .ConfigureAwait(true);

        bar.IsVisible = false;
        _busy = false;
        ModPack.Cleanup(_pack);
        ModDownloads.Finish(job, result.Ok, result.Message);
        if (result.Ok) ModNotify.Success($"{name} 安装成功！", "整合包已就绪");
        else ModNotify.Error($"{name} 安装失败", result.Message);

        status.Text = result.Notes.Count > 0
            ? result.Message + "\n" + string.Join("\n", result.Notes)
            : result.Message;
        status.Foreground = (IBrush?)Application.Current?.Resources[
            result.Ok ? "QaTextBrush" : "QaErrorBrush"] ?? Brushes.Black;

        if (result.Ok)
        {
            _done = true;
            install.Content = "完成";
            install.IsEnabled = true;
            this.FindControl<Button>("CancelButton")!.IsVisible = false;
        }
        else
        {
            install.Content = "重试";
            install.IsEnabled = true;
        }

        Finished?.Invoke(result);
    }

    /// <summary>
    /// 最小化：把这张卡片从浮出层摘下来，安装 / 下载在后台继续跑；
    /// 主界面右下角的进度圆钮和左下角的「展开」胶囊都能把它叫回来。
    /// </summary>
    private void Minimize()
    {
        WinMain.Current?.MinimizeBuiltinModal(this);
        ModNotify.Info(_busy ? "安装已最小化" : "已收起安装窗口",
            _busy ? "下载在后台继续，右下角可以看到进度，点右下角可再展开。" : "点右下角可以再展开。");
    }

    // 安装途中按 Esc 不该直接关掉窗口内容，先取消下载
    public void Cancel()    {
        if (_busy)
        {
            _cts?.Cancel();
            this.FindControl<TextBlock>("StatusText")!.Text = "已取消。";
            _busy = false;
            this.FindControl<Button>("InstallButton")!.IsEnabled = true;
            return;
        }
        Close();
    }

    private void Close()
    {
        if (!_busy) ModPack.Cleanup(_pack);
        WinMain.Current?.CloseBuiltinModal();
    }
}
