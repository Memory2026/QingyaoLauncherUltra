using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;

namespace Qingyao;

/// <summary>
/// 「选择保存位置」卡片：照 PCL 点版本行时的保存框（保存为 / 位置 / 取消 / 保存）。
/// 不用 macOS 的 NSSavePanel / NSOpenPanel —— 未签名的 app 上那两块面板会把主窗卡成灰屏却画不出来，
/// 所以「选择文件夹…」用卡片里自己的目录浏览层：从主目录一层层点进去。
/// </summary>
public partial class PageSaveAs : UserControl
{
    /// <summary>确认后回调完整路径；取消时给 null。</summary>
    public event Action<string?>? Completed;

    private readonly List<(string Label, string Dir)> _options = new();
    private bool _closed;
    private bool _picking;
    private string _browseDir = "";

    public PageSaveAs()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public void Setup(string defaultDir, string fileName)
    {
        this.FindControl<TextBox>("NameBox")!.Text = fileName;

        var home = HomeDir;
        _options.Clear();
        _options.Add(("当前实例目录（" + ShortName(defaultDir) + "）", defaultDir));
        _options.Add(("桌面", Path.Combine(home, "Desktop")));
        _options.Add(("下载", Path.Combine(home, "Downloads")));
        _options.Add(("自定义目录…", ""));

        var box = this.FindControl<ComboBox>("DirBox")!;
        box.ItemsSource = _options.Select(o => o.Label).ToList();
        box.SelectedIndex = 0;
        box.SelectionChanged += (_, _) => SyncCustom();
        SyncCustom();

        this.FindControl<TextBlock>("HintText")!.Text =
            "同名文件已存在时会自动加 (2)(3)，不会覆盖已有的文件。";

        this.FindControl<Button>("OkButton")!.Click += (_, _) => Finish(BuildPath());
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => Finish(null);

        // 「选择文件夹…」：卡片里换成目录浏览层（系统面板在未签名 app 上画不出来）
        this.FindControl<Button>("PickDirButton")!.Click += (_, _) => OpenBrowse();

        this.FindControl<Button>("UpButton")!.Click += (_, _) => GoUp();
        this.FindControl<Button>("BrowseCancelButton")!.Click += (_, _) => CloseBrowse();
        this.FindControl<Button>("BrowseOkButton")!.Click += (_, _) => TakeBrowseDir();
    }

    private static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ── 目录浏览层 ──────────────────────────────────────────────

    /// <summary>打开浏览层；起始目录取手填框里的（有效时），否则主目录。</summary>
    private void OpenBrowse()
    {
        var typed = this.FindControl<TextBox>("CustomBox")!.Text?.Trim() ?? "";
        var start = ExpandTilde(typed);
        if (start.Length == 0 || !Directory.Exists(start)) start = HomeDir;

        _browseDir = start;
        this.FindControl<StackPanel>("MainPanel")!.IsVisible = false;
        this.FindControl<StackPanel>("BrowsePanel")!.IsVisible = true;
        this.FindControl<TextBlock>("BrowseHint")!.Text = "点文件夹进去，到哪一层就点「选这个文件夹」。";
        RefreshFolders();
    }

    private void CloseBrowse()
    {
        this.FindControl<StackPanel>("BrowsePanel")!.IsVisible = false;
        this.FindControl<StackPanel>("MainPanel")!.IsVisible = true;
        this.FindControl<TextBox>("CustomBox")!.Focus();
    }

    private void TakeBrowseDir()
    {
        this.FindControl<TextBox>("CustomBox")!.Text = _browseDir;
        this.FindControl<TextBlock>("HintText")!.Text = "已选保存目录：" + ShortName(_browseDir);
        CloseBrowse();
    }

    private void GoUp()
    {
        try
        {
            var parent = Directory.GetParent(_browseDir)?.FullName;
            if (string.IsNullOrEmpty(parent)) return;
            _browseDir = parent;
            RefreshFolders();
        }
        catch { /* 到顶了就停住 */ }
    }

    private void RefreshFolders()
    {
        this.FindControl<TextBlock>("PathText")!.Text = ShortName(_browseDir);
        var list = this.FindControl<StackPanel>("FolderList")!;
        list.Children.Clear();

        List<string> dirs;
        try
        {
            dirs = Directory.GetDirectories(_browseDir)
                .Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal))
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            this.FindControl<TextBlock>("BrowseHint")!.Text = "读不了这个目录：" + ex.Message;
            return;
        }

        // .app 之类是包，不给当保存目录进
        dirs = dirs.Where(d => !d.EndsWith(".app", StringComparison.OrdinalIgnoreCase)).ToList();

        if (dirs.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "（这一层没有子文件夹，可以直接点「选这个文件夹」）",
                FontSize = 12,
                Margin = new Thickness(8, 8, 8, 8),
            };
            empty.Classes.Add("dim");
            list.Children.Add(empty);
            return;
        }

        var brush = new SolidColorBrush(Color.Parse("#6B7280"));
        foreach (var dir in dirs)
        {
            var name = Path.GetFileName(dir);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(QaIcon.Make("folder", 16, brush));
            row.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var btn = new Button
            {
                Content = row,
                Theme = (Avalonia.Styling.ControlTheme?)this.FindResource("QaGhostButton"),
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
            };
            var target = dir;
            btn.Click += (_, _) =>
            {
                _browseDir = target;
                RefreshFolders();
            };
            list.Children.Add(btn);
        }
    }

    // ── 位置下拉 ────────────────────────────────────────────────

    private void SyncCustom()
    {
        var box = this.FindControl<ComboBox>("DirBox")!;
        var row = this.FindControl<Grid>("CustomRow")!;
        var custom = this.FindControl<TextBox>("CustomBox")!;
        var isCustom = box.SelectedIndex >= 0 && box.SelectedIndex < _options.Count && _options[box.SelectedIndex].Dir.Length == 0;
        row.IsVisible = isCustom;
        if (!isCustom) return;

        // 选到「自定义目录…」就顺手把浏览层打开，省得再点一次按钮
        if (!_picking)
        {
            _picking = true;
            Dispatcher.UIThread.Post(() =>
            {
                try { OpenBrowse(); }
                finally { _picking = false; }
            });
        }
        custom.Focus();
    }

    // ── 出结果 ──────────────────────────────────────────────────

    private string BuildPath()
    {
        var box = this.FindControl<ComboBox>("DirBox")!;
        var idx = box.SelectedIndex;
        var dir = idx >= 0 && idx < _options.Count ? _options[idx].Dir : "";

        if (dir.Length == 0)
            dir = this.FindControl<TextBox>("CustomBox")!.Text?.Trim() ?? "";

        dir = ExpandTilde(dir);

        var name = this.FindControl<TextBox>("NameBox")!.Text?.Trim() ?? "";
        if (name.Length == 0) name = "download.jar";
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        name = name.Replace('/', '_').Replace('\\', '_');

        return dir.Length == 0 ? name : Path.Combine(dir, name);
    }

    private static string ExpandTilde(string dir)
    {
        try
        {
            dir = Environment.ExpandEnvironmentVariables(dir);
            if (dir.StartsWith("~", StringComparison.Ordinal))
                dir = HomeDir + dir[1..];
        }
        catch
        {
            // 路径里有奇怪字符就用原样
        }
        return dir;
    }

    private static string ShortName(string dir)
    {
        try
        {
            var home = HomeDir;
            return dir.StartsWith(home, StringComparison.Ordinal) ? "~" + dir[home.Length..] : dir;
        }
        catch { return dir; }
    }

    private void Finish(string? path)
    {
        if (_closed) return;
        _closed = true;
        Completed?.Invoke(path);
    }
}
