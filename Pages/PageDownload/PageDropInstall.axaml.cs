using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 拖入资源包 / 数据包 / 光影包 / 世界 / 实例后的确认卡片：
/// 告诉你它会落到哪，确认后复制或解压进对应目录。
/// </summary>
public partial class PageDropInstall : UserControl, IBuiltinModal
{
    private readonly DropInfo _info;
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _done;
    private bool _noSaves;

    public event Action<DropResult>? Finished;

    public PageDropInstall() : this(DropInfo.Fail("")) { }

    public PageDropInstall(DropInfo info)
    {
        AvaloniaXamlLoader.Load(this);
        _info = info;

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
        var cfg = ModServices.Shared.Config;
        var versionId = cfg.SelectedVersion ?? "";
        var instDir = ModInstance.Dir(cfg, versionId);
        var mode = ModInstance.Mode(cfg);
        var instRel = mode == ModInstance.IsolationMode.None || string.IsNullOrWhiteSpace(versionId)
            ? "（启动器目录）"
            : $"versions/{versionId}";

        var kicker = this.FindControl<TextBlock>("Kicker")!;
        var icon = this.FindControl<Image>("KindIcon")!;
        var itemName = this.FindControl<TextBlock>("ItemName")!;
        var meta = this.FindControl<TextBlock>("ItemMeta")!;
        var instance = this.FindControl<TextBlock>("InstanceText")!;
        var target = this.FindControl<TextBlock>("TargetText")!;
        var size = this.FindControl<TextBlock>("SizeText")!;
        var note = this.FindControl<TextBlock>("NoteText")!;
        var status = this.FindControl<TextBlock>("StatusText")!;
        var nameGroup = this.FindControl<StackPanel>("NameGroup")!;
        var saveGroup = this.FindControl<StackPanel>("SaveGroup")!;
        var nameBox = this.FindControl<TextBox>("NameBox")!;
        var install = this.FindControl<Button>("InstallButton")!;

        icon.Source = ModIcons.Load("block_grass_hero");

        if (!_info.Ok)
        {
            kicker.Text = "没能识别";
            itemName.Text = "这个文件装不了";
            meta.Text = _info.Message;
            instance.Text = "—";
            target.Text = "—";
            size.Text = "—";
            note.Text = _info.Message;
            note.Foreground = (IBrush?)Application.Current?.Resources["QaErrorBrush"] ?? Brushes.IndianRed;
            status.IsVisible = false;
            nameGroup.IsVisible = false;
            saveGroup.IsVisible = false;
            install.IsVisible = false;
            this.FindControl<Button>("CancelButton")!.Content = "知道了";
            return;
        }

        kicker.Text = $"识别到{_info.KindLabel}";
        itemName.Text = _info.Name;
        meta.Text = _info.Meta;
        size.Text = _info.Bytes > 0 ? ModCommunity.Size(_info.Bytes) : "—";
        if (string.IsNullOrWhiteSpace(versionId))
            instance.Text = "未选择版本（会装到启动器目录）";
        else if (mode == ModInstance.IsolationMode.None)
            instance.Text = $"{versionId}（不隔离：所有版本共用）";
        else if (mode == ModInstance.IsolationMode.Mods)
            instance.Text = $"{versionId}（仅隔离模组与配置）";
        else
            instance.Text = $"{versionId}（版本隔离）";

        switch (_info.Kind)
        {
            case DropKind.Mod:
                target.Text = $"{instRel}/mods";
                note.Text = mode == ModInstance.IsolationMode.None
                    ? "放进启动器文件夹的 mods（不隔离），所有版本都会加载它。"
                    : "放进当前版本的 mods 目录（版本隔离），换个版本不会互相影响。";
                break;
            case DropKind.ResourcePack:
                target.Text = $"{instRel}/resourcepacks";
                note.Text = "压缩包原样放进去，进游戏后在「选项 → 资源包」里就能看到并启用。";
                break;
            case DropKind.ShaderPack:
                target.Text = $"{instRel}/shaderpacks";
                note.Text = "放进光影目录，进游戏后由光影加载器（Iris / OptiFine）读取。";
                break;
            case DropKind.DataPack:
            {
                target.Text = $"{instRel}/saves/<存档>/datapacks";
                var saves = ModDrop.SavesOf(cfg, versionId);
                var box = this.FindControl<ComboBox>("SaveBox")!;
                var options = saves.ToList();
                options.Add("所有存档");
                box.ItemsSource = options;
                box.SelectedIndex = 0;
                saveGroup.IsVisible = true;
                note.Text = saves.Count == 0
                    ? "这个实例还没有存档，数据包没有地方放，先在游戏里建一个世界。"
                    : "数据包要进某个存档才生效，选一个存档放进去。";
                if (saves.Count == 0) _noSaves = true;
                break;
            }
            case DropKind.World:
                target.Text = $"{instRel}/saves/<世界名>";
                nameGroup.IsVisible = true;
                nameBox.Text = _info.Name;
                note.Text = "解压成一整个存档目录，进游戏后「单人游戏」列表里就能看到，可以直接开。";
                break;
            case DropKind.Instance:
                target.Text = $"versions/<实例名>";
                nameGroup.IsVisible = true;
                // 默认名撞上已有实例就自动加序号，省得用户自己改
                var candidate = _info.Name;
                for (var i = 2; i < 99 && Directory.Exists(Path.Combine(cfg.GameRoot, "versions", candidate)); i++)
                    candidate = $"{_info.Name} ({i})";
                nameBox.Text = candidate;
                note.Text = "整包解压成一个新实例（版本 json 会跟着改名），装好后在「选择版本」里直接选它启动。";
                break;
        }

        status.Text = "确认后开始。";
        ValidateName();
    }

    private bool ValidateName()
    {
        var install = this.FindControl<Button>("InstallButton")!;
        var hint = this.FindControl<TextBlock>("NameHint")!;
        if (_noSaves)
        {
            hint.IsVisible = false;
            install.IsEnabled = false;
            return false;
        }
        if (!_info.Renamable)
        {
            hint.IsVisible = false;
            install.IsEnabled = !_busy;
            return true;
        }

        var box = this.FindControl<TextBox>("NameBox")!;
        var name = ModPack.SafeName(box.Text ?? "");
        string? error = null;
        if (name.Length == 0) error = "名称不能为空。";
        else if (_info.Kind == DropKind.Instance &&
                 Directory.Exists(Path.Combine(ModServices.Shared.Config.GameRoot, "versions", name)))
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

        var install = this.FindControl<Button>("InstallButton")!;
        if (_done)
        {
            Close();
            return;
        }
        if (!(_info.Ok && ValidateName())) return;

        _busy = true;
        install.IsEnabled = false;
        this.FindControl<TextBox>("NameBox")!.IsEnabled = false;
        this.FindControl<ComboBox>("SaveBox")!.IsEnabled = false;
        var bar = this.FindControl<ProgressBar>("Bar")!;
        var status = this.FindControl<TextBlock>("StatusText")!;
        bar.IsVisible = true;
        bar.Value = 0;
        status.Text = "正在安装…";
        status.Foreground = (IBrush?)Application.Current?.Resources["QaTextBrush"] ?? Brushes.Black;

        var cfg = ModServices.Shared.Config;
        var save = _info.NeedsSave ? this.FindControl<ComboBox>("SaveBox")!.SelectedItem as string : null;
        if (_info.NeedsSave && string.IsNullOrWhiteSpace(save))
        {
            _busy = false;
            bar.IsVisible = false;
            install.IsEnabled = true;
            status.Text = "先选一个存档。";
            status.Foreground = (IBrush?)Application.Current?.Resources["QaErrorBrush"] ?? Brushes.IndianRed;
            return;
        }
        if (save == "所有存档") save = "*";

        var name = _info.Renamable
            ? ModPack.SafeName(this.FindControl<TextBox>("NameBox")!.Text ?? "")
            : _info.Name;

        var progress = new Progress<double>(p => bar.Value = Math.Clamp(p, 0, 1));
        _cts = new CancellationTokenSource();
        DropResult result;
        try
        {
            result = await ModDrop.InstallAsync(_info, cfg.SelectedVersion, save, name, progress, _cts.Token)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            result = new DropResult(false, "已取消。", null);
        }
        catch (Exception ex)
        {
            result = new DropResult(false, ex.Message, null);
        }

        bar.IsVisible = false;
        _busy = false;
        if (result.Ok) ModNotify.Success($"{_info.KindLabel}装好了", result.Message);
        else ModNotify.Error($"{_info.KindLabel}没装进去", result.Message);

        status.Text = result.Message;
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
            this.FindControl<TextBox>("NameBox")!.IsEnabled = true;
            this.FindControl<ComboBox>("SaveBox")!.IsEnabled = true;
        }

        Finished?.Invoke(result);
    }

    /// <summary>最小化：卡片收起，拷贝 / 解压继续在后台跑，点右下角可再展开。</summary>
    private void Minimize()
    {
        WinMain.Current?.MinimizeBuiltinModal(this);
        ModNotify.Info(_busy ? "安装已最小化" : "已收起安装窗口",
            _busy ? "安装继续在后台进行，点右下角可再展开。" : "点右下角可以再展开。");
    }

    public void Cancel()
    {
        if (_busy)
        {
            _cts?.Cancel();
            this.FindControl<TextBlock>("StatusText")!.Text = "正在取消…";
            return;
        }
        Close();
    }

    private void Close() => WinMain.Current?.CloseBuiltinModal();
}
