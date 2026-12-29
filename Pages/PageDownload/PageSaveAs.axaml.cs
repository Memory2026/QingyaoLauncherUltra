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
/// 「选择保存位置」卡片：照 PCL 的保存对话框（保存为 / 标签 / 位置 / File format / 取消·保存）。
/// 不用 macOS 的 NSSavePanel / NSOpenPanel —— 未签名的 app 上那两块面板会把主窗卡成灰屏却画不出来，
/// 所以挑目录用卡片里自己的目录浏览层：从主目录一层层点进去。
/// </summary>
public partial class PageSaveAs : UserControl
{
    /// <summary>确认后回调完整路径；取消时给 null。</summary>
    public event Action<string?>? Completed;

    private const int CustomIndex = 3;

    private readonly List<(string Label, string Dir)> _options = new();
    private bool _closed;
    private bool _picking;
    private bool _suppressAutoBrowse;
    private string _browseDir = "";
    private string _customDir = "";

    public PageSaveAs()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public void Setup(string defaultDir, string fileName)
    {
        var nameBox = this.FindControl<TextBox>("NameBox")!;
        nameBox.Text = fileName;
        // 打开就全选文件名（像 PCL 那个框一进去文字是选中态）
        Dispatcher.UIThread.Post(() =>
        {
            nameBox.Focus();
        }, DispatcherPriority.Loaded);
        Dispatcher.UIThread.Post(() =>
        {
            nameBox.Focus();
            nameBox.SelectionStart = 0;
            nameBox.SelectionEnd = (nameBox.Text ?? "").Length;
        }, DispatcherPriority.Background);

        var home = HomeDir;
        _options.Clear();
        _options.Add((DirName(defaultDir), defaultDir));
        _options.Add(("桌面", Path.Combine(home, "Desktop")));
        _options.Add(("下载", Path.Combine(home, "Downloads")));
        _options.Add(("自定义目录…", ""));

        var box = this.FindControl<ComboBox>("DirBox")!;
        box.ItemsSource = _options.Select(o => o.Label).ToList();
        box.SelectedIndex = 0;
        box.SelectionChanged += (_, _) => SyncCustom();

        // File format：模组文件会把扩展名固定成 .jar，所有文件则按你填的原样
        var format = this.FindControl<ComboBox>("FormatBox")!;
        format.ItemsSource = new List<string> { "模组文件", "所有文件" };
        format.SelectedIndex = string.Equals(Path.GetExtension(fileName), ".jar", StringComparison.OrdinalIgnoreCase) ? 0 : 1;

        this.FindControl<TextBlock>("HintText")!.Text =
            "同名文件已存在时会自动加 (2)(3)，不会覆盖已有的文件。标签只是给你自己记的，不写进文件。";

        this.FindControl<Button>("OkButton")!.Click += (_, _) => Finish(BuildPath());
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => Finish(null);

        // 「位置」右边的小文件夹按钮：卡片里换成目录浏览层（系统面板在未签名 app 上画不出来）
        this.FindControl<Button>("PickDirButton")!.Click += (_, _) => PickFolderWithSystem();

        this.FindControl<Button>("UpButton")!.Click += (_, _) => GoUp();
        this.FindControl<Button>("BrowseCancelButton")!.Click += (_, _) => CloseBrowse();
        this.FindControl<Button>("BrowseOkButton")!.Click += (_, _) => TakeBrowseDir();

        UpdateDirPath();
    }

    private static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// 走系统原生「选择文件夹」面板（macOS 的 NSOpenPanel / Windows 的 IFileOpenDialog）；
    /// 取消就保持原样。原生实现不可用时退回卡片里的目录浏览层。
    /// </summary>
    private void PickFolderWithSystem()
    {
        var start = ExpandTilde(CurrentDir());
        var (available, picked) = NativeDialogs.PickFolder("选择保存到哪个文件夹", start);
        if (available)
        {
            if (!string.IsNullOrEmpty(picked)) ApplyCustomDir(picked!);   // null = 用户取消
            return;
        }

        OpenBrowse(start);
    }

    /// <summary>把挑好的目录写进「位置」，并让下拉切到「自定义目录…」。</summary>
    private void ApplyCustomDir(string dir)
    {
        _customDir = dir;
        var box = this.FindControl<ComboBox>("DirBox")!;
        if (box.SelectedIndex != CustomIndex)
        {
            _suppressAutoBrowse = true;
            box.SelectedIndex = CustomIndex;
            _suppressAutoBrowse = false;
        }
        UpdateDirPath();
    }

    /// <summary>位置框里只显示目录名（像 PCL 里那个 mods），完整路径放在下面小字里。</summary>
    private static string DirName(string dir)
    {
        try
        {
            var n = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, '/'));
            return n.Length > 0 ? n : dir;
        }
        catch { return dir; }
    }

    private string CurrentDir()
    {
        var box = this.FindControl<ComboBox>("DirBox")!;
        var i = box.SelectedIndex;
        if (i >= 0 && i < _options.Count && _options[i].Dir.Length > 0) return _options[i].Dir;
        return _customDir;
    }

    private void UpdateDirPath()
    {
        var dir = CurrentDir();
        this.FindControl<TextBlock>("DirPathText")!.Text = dir.Length == 0
            ? "还没选目录，点右边的文件夹按钮挑一个"
            : ShortName(dir);
    }

    // ── 目录浏览层 ──────────────────────────────────────────────

    private void OpenBrowse(string start)
    {
        start = ExpandTilde(start ?? "");
        if (start.Length == 0 || !Directory.Exists(start)) start = _customDir;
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
    }

    private void TakeBrowseDir()
    {
        ApplyCustomDir(_browseDir);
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
                .Where(d => !d.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            this.FindControl<TextBlock>("BrowseHint")!.Text = "读不了这个目录：" + ex.Message;
            return;
        }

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
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(QaIcon.Make("folder", 16, brush));
            row.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(dir),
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
        var isCustom = box.SelectedIndex == CustomIndex;
        UpdateDirPath();
        if (!isCustom || _suppressAutoBrowse) return;

        // 选到「自定义目录…」就顺手把浏览层打开，省得再点一次按钮
        if (_customDir.Length == 0 && !_picking)
        {
            _picking = true;
            Dispatcher.UIThread.Post(() =>
            {
                try { OpenBrowse(""); }
                finally { _picking = false; }
            });
        }
    }

    // ── 出结果 ──────────────────────────────────────────────────

    private string BuildPath()
    {
        var dir = ExpandTilde(CurrentDir());

        var name = this.FindControl<TextBox>("NameBox")!.Text?.Trim() ?? "";
        if (name.Length == 0) name = "download.jar";
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        name = name.Replace('/', '_').Replace('\\', '_');

        var format = this.FindControl<ComboBox>("FormatBox")!;
        if (format.SelectedIndex == 0 && !name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            name = Path.HasExtension(name)
                ? Path.GetFileNameWithoutExtension(name) + ".jar"
                : name + ".jar";
        }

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
