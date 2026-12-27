using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Qingyao;

/// <summary>
/// PCL 风格的「实例选择」窗口：左边是文件夹列表，右边是搜索 + 排序 + 分组后的实例行。
/// 单击选中，双击（或行尾的「使用」）确认并返回该版本 id。
/// </summary>
public partial class PageDownloadVersionPicker : UserControl, IBuiltinModal
{
    private sealed class FolderEntry
    {
        public required string Name { get; init; }
        public required string Path { get; init; }
        public bool Official { get; init; }
    }

    private static readonly Color BlueColor = Color.Parse("#2B2F33");
    private static readonly Color BlueSoft = Color.Parse("#F4F4F6");
    private static readonly Color RowSelected = Color.Parse("#EFEFF2");
    private static readonly Color RowHover = Color.Parse("#F6F6F7");
    private static readonly Color TextDark = Color.Parse("#1F2326");
    private static readonly Color TextGray = Color.Parse("#8A8A8E");
    private static readonly Color LineSoft = Color.Parse("#E6E6E9");

    private readonly ModVersion _repo;
    private readonly ModConfig _config;

    private readonly List<FolderEntry> _folders = new();
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private FolderEntry? _current;
    private List<LocalVersion> _versions = new();
    private List<string> _packs = new();
    private string _selectedId = "";
    private bool _loading;
    private bool _booted;

    /// <summary>宿主（主窗口）监听这个事件来收起浮出层。</summary>
    public event Action<string?>? Completed;
    private bool _done;

    public void Finish(string? result)
    {
        if (_done) return;
        _done = true;
        Completed?.Invoke(result);
    }

    public void Cancel() => Finish(null);

    public PageDownloadVersionPicker()
    {
        AvaloniaXamlLoader.Load(this);
        Focusable = true;
        AttachedToVisualTree += async (_, _) =>
        {
            if (_booted) return;
            _booted = true;
            await BootAsync();
        };
        _repo = ModServices.Shared.Repository;
        _config = ModServices.Shared.Config;
    }

    public PageDownloadVersionPicker(ModVersion repo, ModConfig config) : this()
    {
        _repo = repo;
        _config = config;
    }

    private T? C<T>(string name) where T : Control => this.FindControl<T>(name);

    private async Task BootAsync()
    {
        var back = C<Button>("BackButton");
        if (back is not null) back.Click += (_, _) => Finish(null);

        var refresh = C<Button>("RefreshButton");
        if (refresh is not null) refresh.Click += async (_, _) => await ReloadAsync();

        var openDir = C<Button>("OpenDirButton");
        if (openDir is not null) openDir.Click += (_, _) => OpenFolder();

        var add = C<Button>("AddFolderButton");
        if (add is not null) add.Click += async (_, _) => await AddFolderAsync();

        var import = C<Button>("ImportPackButton");
        if (import is not null) import.Click += async (_, _) => await ImportPackAsync();

        var search = C<TextBox>("SearchBox");
        if (search is not null) search.TextChanged += (_, _) => RenderGroups();

        var sort = C<ComboBox>("SortBox");
        if (sort is not null)
        {
            sort.ItemsSource = new[] { "默认顺序", "按名称", "按时间" };
            sort.SelectedIndex = 0;
            sort.SelectionChanged += (_, _) => RenderGroups();
        }

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Finish(null);
            else if (e.Key == Key.Enter && _selectedId.Length > 0) Finish(_selectedId);
        };

        BuildFolders();
        await ReloadAsync();
    }

    // ---------- 左侧文件夹 ----------

    private void BuildFolders()
    {
        _folders.Clear();
        var official = _config.GameRoot;
        if (official.Length > 0)
            _folders.Add(new FolderEntry { Name = "Qingyao 文件夹", Path = official, Official = true });

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var (label, path) in new[]
                 {
                     ("PCL 文件夹", Path.Combine(home, "Library", "Application Support", "PCLCE", "minecraft")),
                     ("PCL 文件夹", Path.Combine(home, "Library", "Application Support", "PCL", "minecraft")),
                     ("Qingyao 文件夹", ModBase.HomeDir),
                 })
        {
            if (!Directory.Exists(path)) continue;
            if (_folders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            _folders.Add(new FolderEntry { Name = label, Path = path });
        }

        _current = _folders.FirstOrDefault();
        RenderFolders();
    }

    private void RenderFolders()
    {
        var host = C<StackPanel>("FolderHost");
        if (host is null) return;
        host.Children.Clear();
        foreach (var folder in _folders)
            host.Children.Add(MakeFolderRow(folder));
    }

    private Control MakeFolderRow(FolderEntry folder)
    {
        var active = ReferenceEquals(folder, _current);
        var title = new TextBlock
        {
            Text = folder.Name,
            FontSize = 13,
            FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = new SolidColorBrush(active ? BlueColor : TextDark),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var path = new TextBlock
        {
            Text = folder.Path,
            FontSize = 11,
            Foreground = new SolidColorBrush(TextGray),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        var icon = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(active ? BlueColor : Color.Parse("#E9E9EC")),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M2 4.6h4.4l1.4 1.6H14v6.8H2z"),
                Stroke = Brushes.White,
                StrokeThickness = 1.3,
                Width = 12,
                Height = 12,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var texts = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { title, path },
        };
        Grid.SetColumn(texts, 1);
        grid.Children.Add(icon);
        grid.Children.Add(texts);

        var button = new Button
        {
            Theme = Res("QaGhostButton") as ControlTheme,
            Content = grid,
            Height = 46,
            Padding = new Thickness(8, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(active ? Color.Parse("#F1F1F3") : Colors.Transparent),
        };
        button.Click += async (_, _) =>
        {
            if (ReferenceEquals(folder, _current)) return;
            _current = folder;
            RenderFolders();
            await ReloadAsync();
        };
        return button;
    }

    private async Task AddFolderAsync()
    {
        var storage = Avalonia.Controls.TopLevel.GetTopLevel(this)!.StorageProvider;
        if (storage is null) return;
        var dirs = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择 .minecraft 文件夹",
            AllowMultiple = false,
        });
        var path = dirs.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        if (_folders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))) return;
        var entry = new FolderEntry { Name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)), Path = path };
        _folders.Add(entry);
        _current = entry;
        RenderFolders();
        await ReloadAsync();
    }

    private async Task ImportPackAsync()
    {
        var storage = Avalonia.Controls.TopLevel.GetTopLevel(this)!.StorageProvider;
        if (storage is null) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择整合包",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("整合包压缩文件") { Patterns = new[] { "*.zip", "*.mrpack" } },
            },
        });
        var pack = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(pack)) return;

        // 真实行为：把压缩包复制到当前文件夹，刷新后就会出现在「可安装模组」里
        try
        {
            if (_current is null) return;
            Directory.CreateDirectory(_current.Path);
            var target = Path.Combine(_current.Path, Path.GetFileName(pack));
            if (!string.Equals(Path.GetFullPath(pack), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                File.Copy(pack, target, false);
            await ReloadAsync();
            SetStatus("整合包已复制到文件夹，可在「可安装模组」里看到。");
        }
        catch (Exception ex)
        {
            SetStatus($"导入失败：{ex.Message}");
        }
    }

    private void OpenFolder()
    {
        var path = _current?.Path;
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = OperatingSystem.IsMacOS() ? "open" : OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open",
                UseShellExecute = true,
            };
            psi.ArgumentList.Add(path);
            System.Diagnostics.Process.Start(psi);
        }
        catch
        {
            // 打不开就算了，别打断选择流程
        }
    }

    // ---------- 数据 ----------

    private async Task ReloadAsync()
    {
        if (_current is null || _loading) return;
        _loading = true;
        try
        {
            if (C<StackPanel>("GroupHost") is { } host)
            {
                host.Children.Clear();
                host.Children.Add(new TextBlock
                {
                    Text = "正在读取实例…",
                    FontSize = 12.5,
                    Foreground = new SolidColorBrush(TextGray),
                    Margin = new Thickness(4, 6, 0, 0),
                });
            }

            var root = _current.Path;
            var versions = await Task.Run(() => _repo.GetLocalVersions(root).Where(v => !v.Broken).ToList());
            var packs = await Task.Run(() => ScanPacks(root));
            _versions = versions;
            _packs = packs;
            if (_selectedId.Length == 0)
                _selectedId = _config.SelectedVersion is { Length: > 0 } s && versions.Any(v => v.Id == s)
                    ? s
                    : (versions.FirstOrDefault()?.Id ?? "");
            RenderGroups();
        }
        finally
        {
            _loading = false;
        }
    }

    private static List<string> ScanPacks(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return new List<string>();
            return Directory.EnumerateFiles(root, "*.*", SearchOption.TopDirectoryOnly)
                .Where(p => p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                            || p.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    private static string TypeLabel(string type) => type switch
    {
        "release" => "正式版",
        "snapshot" => "快照版",
        "old_beta" => "远古 Beta 版",
        "old_alpha" => "远古 Alpha 版",
        _ => "其它版本",
    };

    /// <summary>PCL 把远古版本和 rc / pre 这类归到「不常用实例」。</summary>
    private static bool IsUncommon(LocalVersion v) =>
        v.Type is "old_beta" or "old_alpha"
        || v.Id.Contains("-pre", StringComparison.OrdinalIgnoreCase)
        || v.Id.Contains("-rc", StringComparison.OrdinalIgnoreCase);

    // ---------- 渲染 ----------

    private void RenderGroups()
    {
        var host = C<StackPanel>("GroupHost");
        if (host is null) return;
        host.Children.Clear();

        var keyword = C<TextBox>("SearchBox")?.Text?.Trim() ?? "";
        IEnumerable<LocalVersion> filtered = _versions;
        if (keyword.Length > 0)
            filtered = filtered.Where(v =>
                v.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || (v.Note ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase));

        var sorted = Sort(filtered).ToList();
        var common = sorted.Where(v => !IsUncommon(v)).ToList();
        var uncommon = sorted.Where(IsUncommon).ToList();

        var packs = _packs
            .Where(p => keyword.Length == 0 || p.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (packs.Count > 0)
            host.Children.Add(MakeGroup("可安装模组", packs.Count, packs.Select(MakePackRow).ToList()));

        if (common.Count > 0)
            host.Children.Add(MakeGroup("常规实例", common.Count, common.Select(MakeInstanceRow).ToList()));
        if (uncommon.Count > 0)
            host.Children.Add(MakeGroup("不常用实例", uncommon.Count, uncommon.Select(MakeInstanceRow).ToList()));

        if (host.Children.Count == 0)
        {
            host.Children.Add(new TextBlock
            {
                Text = keyword.Length > 0 ? "没有匹配的实例。" : "这个文件夹里还没有已安装的实例。",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(TextGray),
                Margin = new Thickness(4, 10, 0, 0),
            });
        }
    }

    private IEnumerable<LocalVersion> Sort(IEnumerable<LocalVersion> items)
    {
        var mode = C<ComboBox>("SortBox")?.SelectedIndex ?? 0;
        return mode switch
        {
            1 => items.OrderBy(v => v.Id, StringComparer.OrdinalIgnoreCase),
            2 => items.OrderByDescending(LastWrite).ThenBy(v => v.Id, StringComparer.OrdinalIgnoreCase),
            _ => items,
        };
    }

    private static DateTime LastWrite(LocalVersion v)
    {
        try
        {
            if (!string.IsNullOrEmpty(v.Dir) && Directory.Exists(v.Dir))
                return Directory.GetLastWriteTime(v.Dir);
        }
        catch
        {
            // 读不到就当最旧
        }
        return DateTime.MinValue;
    }

    private Control MakeGroup(string title, int count, List<Control> rows)
    {
        var collapsed = _collapsed.Contains(title);
        var body = new StackPanel { Spacing = 2, IsVisible = !collapsed, Margin = new Thickness(4, 4, 4, 8) };
        foreach (var row in rows) body.Children.Add(row);

        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(collapsed ? "M2 4l4 4 4 -4" : "M2 6l4 -4 4 4"),
            Width = 10,
            Height = 10,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.Parse("#8A8A8E")),
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var headText = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        headText.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#1F2326")),
            VerticalAlignment = VerticalAlignment.Center,
        });
        headText.Children.Add(new TextBlock
        {
            Text = $"({count})",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#8A8A8E")),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var headGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        headGrid.Children.Add(headText);
        Grid.SetColumn(chevron, 1);
        headGrid.Children.Add(chevron);

        var header = new Button
        {
            Content = headGrid,
            Background = new SolidColorBrush(BlueSoft),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8),
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        header.Click += (_, _) =>
        {
            if (_collapsed.Contains(title)) _collapsed.Remove(title);
            else _collapsed.Add(title);
            RenderGroups();
        };

        return new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(9),
            BorderBrush = new SolidColorBrush(LineSoft),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = new StackPanel { Children = { header, body } },
        };
    }

    private Control MakeInstanceRow(LocalVersion version)
    {
        var active = string.Equals(version.Id, _selectedId, StringComparison.OrdinalIgnoreCase);

        // 图标跟下载页/实例设置一致：有加载器就显示加载器标志，纯原版才是方块
        var icon = ModIcons.Make(ModIcons.InstanceFor(version.Loader, version.Type), 32, crisp: true);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var title = version.Id;
        var name = new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            Foreground = new SolidColorBrush(TextDark),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var sub = new TextBlock
        {
            Text = version.Note is { Length: > 0 }
                ? $"{TypeLabel(version.Type)} {version.Id} · {version.Note}"
                : $"{TypeLabel(version.Type)} {version.Id}",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(TextGray),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var texts = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { name, sub },
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(texts, 1);
        grid.Children.Add(icon);
        grid.Children.Add(texts);

        var row = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 5),
            Background = new SolidColorBrush(active ? RowSelected : Colors.Transparent),
            Child = grid,
            Cursor = new Cursor(StandardCursorType.Hand),
        };

        row.PointerEntered += (_, _) => row.Background = new SolidColorBrush(RowHover);
        row.PointerExited += (_, _) => row.Background = new SolidColorBrush(
            string.Equals(_selectedId, version.Id, StringComparison.OrdinalIgnoreCase) ? RowSelected : Colors.Transparent);

        // 点一下实例就直接切换过去（PCL 的做法，没有额外的「使用」按钮）
        row.Tapped += (_, _) =>
        {
            _selectedId = version.Id;
            Finish(version.Id);
        };

        return row;
    }

    private Control MakePackRow(string packName)
    {
        var icon = ModIcons.Make("loader_none_px32", 30, crisp: true);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var texts = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = packName,
                    FontSize = 13.5,
                    Foreground = new SolidColorBrush(TextDark),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                new TextBlock
                {
                    Text = "未安装的整合包",
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(TextGray),
                },
            },
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        Grid.SetColumn(texts, 1);
        grid.Children.Add(icon);
        grid.Children.Add(texts);

        var row = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 5),
            Background = Brushes.Transparent,
            Child = grid,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        row.PointerEntered += (_, _) => row.Background = new SolidColorBrush(RowHover);
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.Tapped += (_, _) => SetStatus("整合包自动安装还没接上，可以先手动解压。");
        return row;
    }

    private void SetStatus(string text)
    {
        var label = C<TextBlock>("TitleText");
        if (label is null) return;
        label.Text = text;
        DispatcherTimer.RunOnce(() =>
        {
            if (label.Text == text) label.Text = "实例选择";
        }, TimeSpan.FromSeconds(2.5));
    }

    private static object? Res(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true ? value : null;
}
