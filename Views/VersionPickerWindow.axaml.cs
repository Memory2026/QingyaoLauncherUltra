using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Qingyao.Core;
using Qingyao.Minecraft;

namespace Qingyao.Views;

public partial class VersionPickerWindow : Window
{
    private readonly VersionRepository _repo;
    private readonly ConfigStore _config;
    private List<LocalVersion> _versions = new();

    public VersionPickerWindow()
    {
        AvaloniaXamlLoader.Load(this);
        _repo = AppServices.Shared.Repository;
        _config = AppServices.Shared.Config;
        Loaded += async (_, _) => await LoadAsync();
    }

    public VersionPickerWindow(VersionRepository repo, ConfigStore config) : this()
    {
        _repo = repo;
        _config = config;
    }

    private async System.Threading.Tasks.Task LoadAsync()
    {
        var list = this.FindControl<ListBox>("VersionList")!;
        var hint = this.FindControl<TextBlock>("HintText")!;
        var gameRoot = _config.GameRoot;

        _versions = (await System.Threading.Tasks.Task.Run(() => _repo.GetLocalVersions(gameRoot)))
            .Where(v => !v.Broken)
            .ToList();

        if (_versions.Count == 0)
        {
            hint.Text = $"没有已安装的版本（游戏目录：{gameRoot}）。";
            list.ItemsSource = Array.Empty<LocalVersion>();
            return;
        }

        list.ItemsSource = _versions;
        var current = _config.SelectedVersion;
        var index = _versions.FindIndex(v => v.Id == current);
        list.SelectedIndex = index >= 0 ? index : 0;
        hint.Text = $"共 {_versions.Count} 个版本，游戏目录：{gameRoot}";
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => Close(null);
        this.FindControl<Button>("OkButton")!.Click += (_, _) =>
        {
            var list = this.FindControl<ListBox>("VersionList")!;
            var selected = list.SelectedItem as LocalVersion;
            Close(selected?.Id);
        };
    }
}
