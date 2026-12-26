using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Qingyao.Core;

namespace Qingyao.Views;

public partial class VersionSettingsWindow : Window
{
    private readonly string _versionId;
    private readonly ConfigStore _config;

    public VersionSettingsWindow()
    {
        AvaloniaXamlLoader.Load(this);
        _versionId = "";
        _config = AppServices.Shared.Config;
    }

    public VersionSettingsWindow(string versionId, ConfigStore config) : this()
    {
        _versionId = versionId;
        _config = config;
        this.FindControl<TextBlock>("TitleText")!.Text = $"{versionId} · 版本设置";
        Init();
    }

    private void Init()
    {
        var settings = LaunchSettingsResolver.Resolve(_config, _versionId);
        this.FindControl<NumericUpDown>("MemoryBox")!.Value = settings.MemoryMb;
        this.FindControl<TextBox>("JavaBox")!.Text = settings.JavaPath;
        this.FindControl<TextBox>("JvmBox")!.Text = settings.JvmArguments;
        this.FindControl<TextBlock>("HintText")!.Text =
            $"当前内存来源：{settings.MemorySource}；Java 来源：{settings.JavaSource}；配置键：{settings.ProfileKey}";
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        this.FindControl<Button>("CancelButton")!.Click += (_, _) => Close(false);

        this.FindControl<NumericUpDown>("MemoryBox")!.ValueChanged += (_, _) => { };

        var browse = this.FindControl<Button>("BrowseJavaButton")!;
        browse.Click += async (_, _) =>
        {
            var files = await (TopLevel.GetTopLevel(this)?.StorageProvider ?? throw new InvalidOperationException()).OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 java 可执行文件",
                AllowMultiple = false,
            });
            var file = files.FirstOrDefault();
            if (file?.TryGetLocalPath() is { Length: > 0 } path)
                this.FindControl<TextBox>("JavaBox")!.Text = path;
        };

        this.FindControl<Button>("SaveButton")!.Click += (_, _) =>
        {
            var memory = (int)(this.FindControl<NumericUpDown>("MemoryBox")!.Value ?? 2048);
            var java = this.FindControl<TextBox>("JavaBox")!.Text?.Trim() ?? "";
            var jvm = this.FindControl<TextBox>("JvmBox")!.Text?.Trim() ?? "";

            if (java.Length > 0 && !File.Exists(java))
            {
                this.FindControl<TextBlock>("HintText")!.Text = $"提示：这个 Java 路径当前不存在（{java}），保存后启动会失败。";
            }

            LaunchSettingsResolver.SaveProfile(_config, _versionId, memory, java, jvm);
            Close(true);
        };
    }
}
