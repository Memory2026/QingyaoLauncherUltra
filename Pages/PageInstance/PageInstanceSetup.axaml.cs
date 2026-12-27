using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Qingyao;

/// <summary>
/// PCL 风格的实例设置窗口：蓝色标题条 + 左侧分组导航 + 右侧白色分组卡片。
/// 所有页签的数据都来自真实实例目录；设置项写回 version_profiles，并在启动时真正生效
/// （最大/初始内存、窗口标题、自动进入服务器、额外 JVM 参数）。
/// </summary>
public partial class PageInstanceSetup : UserControl, IBuiltinModal
{
    private static readonly Color Blue = Color.Parse("#2B2F33");
    private static readonly Color BlueSoft = Color.Parse("#F4F4F6");
    private static readonly Color RowSelected = Color.Parse("#EFEFF2");
    private static readonly Color RowHover = Color.Parse("#F6F6F7");
    private static readonly Color TextDark = Color.Parse("#1F2326");
    private static readonly Color TextGray = Color.Parse("#8A8A8E");
    private static readonly Color LineSoft = Color.Parse("#E6E6E9");

    private readonly string _versionId;
    private readonly ModConfig _config;
    private string _page = "overview";
    private bool _booted;
    private bool _done;

    /// <summary>宿主（主窗口）监听这个事件来收起浮出层。</summary>
    public event Action<bool>? Completed;

    public void Finish(bool saved)
    {
        if (_done) return;
        _done = true;
        Completed?.Invoke(saved);
    }

    public void Cancel() => Finish(false);
    private readonly Dictionary<string, Border> _navRows = new();
    private readonly Dictionary<string, Border> _navIcons = new();

    // 设置页输入控件（切页后会被重建）
    private Slider? _maxSlider;
    private TextBlock? _maxValue;
    private Slider? _minSlider;
    private TextBlock? _minValue;
    private TextBox? _titleBox;
    private TextBox? _javaBox;
    private TextBox? _jvmBox;
    private TextBox? _serverBox;
    private TextBlock? _statusText;

    private sealed record NavItem(string Key, string Label, string Group, string Icon);

    private static readonly NavItem[] NavItems =
    {
        new("overview", "概览", "游戏本体", "M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h6v6h-6z"),
        new("settings", "设置", "游戏本体", "M12 8.4a3.6 3.6 0 1 0 0 7.2 3.6 3.6 0 0 0 0-7.2zM12 2.8v2.4M12 18.8v2.4M2.8 12h2.4M18.8 12h2.4M5.6 5.6l1.7 1.7M16.7 16.7l1.7 1.7M18.4 5.6l-1.7 1.7M7.3 16.7l-1.7 1.7"),
        new("modify", "修改", "游戏本体", "M14.6 3.4a4.6 4.6 0 0 0-5.9 5.7L4 13.8V20h6.2l4.7-4.7a4.6 4.6 0 0 0 5.7-5.9l-2.6 2.6-3-3z"),
        new("export", "导出", "游戏本体", "M12 15V3M8 7l4-4 4 4M4 15v4.5h16V15"),
        new("saves", "存档", "游戏资源", "M3.5 7.5h6l2 2.5h9v9.5a1.5 1.5 0 0 1-1.5 1.5h-14A1.5 1.5 0 0 1 3.5 19z"),
        new("screenshots", "截图", "游戏资源", "M3.5 8.5h4l1.6-2.2h5.8l1.6 2.2h4v10.5h-17zM12 17a3.4 3.4 0 1 0 0-6.8 3.4 3.4 0 0 0 0 6.8z"),
        new("mods", "模组", "游戏资源", "M5 5h5.6a2.4 2.4 0 1 1 4.8 0H19v5.6a2.4 2.4 0 1 1 0 4.8V19h-5.6a2.4 2.4 0 1 1-4.8 0H5v-5.6a2.4 2.4 0 1 1 0-4.8z"),
        new("resourcepacks", "资源包", "游戏资源", "M4 4h7v16H4zM13 4h7v16h-7M6.5 7.5h2M15.5 7.5h2"),
        new("shaderpacks", "光影包", "游戏资源", "M12 6.5a5.5 5.5 0 1 0 0 11 5.5 5.5 0 0 0 0-11zM12 2v2M12 20v2M2 12h2M20 12h2M5 5l1.5 1.5M17.5 17.5L19 19M19 5l-1.5 1.5M6.5 17.5L5 19"),
        new("schematics", "投影原图", "游戏资源", "M12 3l8 4.5v9L12 21l-8-4.5v-9zM4 7.5l8 4.5 8-4.5M12 12v9"),
        new("servers", "服务器", "游戏资源", "M12 3.2a8.8 8.8 0 1 0 0 17.6 8.8 8.8 0 0 0 0-17.6zM3.4 12h17.2M12 3.2c2.4 2.6 3.6 5.6 3.6 8.8S14.4 18.2 12 20.8c-2.4-2.6-3.6-5.6-3.6-8.8S9.6 5.8 12 3.2z"),
    };

    public PageInstanceSetup()
    {
        AvaloniaXamlLoader.Load(this);
        _versionId = "";
        _config = ModServices.Shared.Config;
    }

    public PageInstanceSetup(string versionId, ModConfig config) : this()
    {
        _versionId = versionId;
        _config = config;
        var hint = this.FindControl<TextBlock>("HeaderHint");
        if (hint is not null) hint.Text = "";
        Focusable = true;
        this.FindControl<Button>("BackButton")!.Click += (_, _) => Finish(false);
        BuildNav();
        Render();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Finish(false);
                return;
            }
            // 键盘兜底：设置页 Cmd/Ctrl+S 或 Enter 直接保存
            if (_page == "settings" &&
                (e.Key == Key.Enter || (e.Key == Key.S &&
                     (e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control)))))
            {
                if (_statusText is not null) SaveFromInputs(_statusText);
                e.Handled = true;
            }
        };
        AttachedToVisualTree += async (_, _) =>
        {
            if (_booted) return;
            _booted = true;
            await FadeInAsync();
        };
    }

    // ─────────────────────────── 外观与导航 ───────────────────────────

    private async Task FadeInAsync()
    {
        try
        {
            var host = this.FindControl<StackPanel>("PageHost");
            var translate = new TranslateTransform(0, 12);
            if (host is not null) host.RenderTransform = translate;
            Opacity = 0;
            for (var i = 1; i <= 12; i++)
            {
                var t = i / 12.0;
                var eased = 1 - Math.Pow(1 - t, 3);
                Opacity = eased;
                translate.Y = 12 * (1 - eased);
                await Task.Delay(16);
            }
            Opacity = 1;
            translate.Y = 0;
        }
        catch
        {
            Opacity = 1;
        }
    }

    private static Control Icon(string data, double size, Color color) => new Avalonia.Controls.Shapes.Path
    {
        Data = Geometry.Parse(data),
        Stroke = new SolidColorBrush(color),
        StrokeThickness = 1.7,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private void BuildNav()
    {
        var host = this.FindControl<StackPanel>("NavHost")!;
        host.Children.Clear();
        _navRows.Clear();
        _navIcons.Clear();
        string? group = null;
        foreach (var item in NavItems)
        {
            if (group != item.Group)
            {
                group = item.Group;
                host.Children.Add(new TextBlock
                {
                    Text = group,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.Parse("#8A8A8E")),
                    Margin = new Thickness(10, host.Children.Count == 0 ? 0 : 12, 0, 4),
                });
            }

            var iconHost = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                Child = Icon(item.Icon, 15, TextGray),
            };
            var text = new TextBlock
            {
                Text = item.Label,
                FontSize = 13,
                Foreground = new SolidColorBrush(TextDark),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            };
            var row = new Border
            {
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                Padding = new Thickness(8, 0, 8, 0),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 0,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { iconHost, text },
                },
            };
            var key = item.Key;
            row.Tapped += (_, _) => SetPage(key);
            row.PointerEntered += (_, _) =>
            {
                if (_page != key) row.Background = new SolidColorBrush(RowHover);
            };
            row.PointerExited += (_, _) =>
            {
                if (_page != key) row.Background = Brushes.Transparent;
            };
            _navRows[key] = row;
            _navIcons[key] = iconHost;
            host.Children.Add(row);
        }
        UpdateNavSelection();
    }

    private void UpdateNavSelection()
    {
        foreach (var (key, row) in _navRows)
        {
            var selected = key == _page;
            row.Background = selected ? new SolidColorBrush(RowSelected) : Brushes.Transparent;
            if (row.Child is StackPanel sp && sp.Children.Count == 2 && sp.Children[1] is TextBlock tb)
            {
                tb.Foreground = new SolidColorBrush(selected ? Blue : TextDark);
                tb.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
            }
            var item = NavItems.FirstOrDefault(n => n.Key == key);
            if (item is not null && _navIcons.TryGetValue(key, out var iconHost))
                iconHost.Child = Icon(item.Icon, 15, selected ? Blue : TextGray);
        }
    }

    private void SetPage(string key)
    {
        if (_page == key) return;
        _page = key;
        UpdateNavSelection();
        Render();
        _ = FadePageAsync();
    }

    private async Task FadePageAsync()
    {
        try
        {
            var host = this.FindControl<StackPanel>("PageHost");
            if (host is null) return;
            host.Opacity = 0;
            for (var i = 1; i <= 6; i++)
            {
                host.Opacity = i / 6.0;
                await Task.Delay(16);
            }
            host.Opacity = 1;
        }
        catch
        {
            // 忽略
        }
    }

    private void Reload()
    {
        UpdateNavSelection();
        Render();
    }

    private void Render()
    {
        var host = this.FindControl<StackPanel>("PageHost")!;
        host.Children.Clear();
        host.Opacity = 1;
        _maxSlider = _minSlider = null;
        _maxValue = _minValue = null;
        _titleBox = _javaBox = _jvmBox = _serverBox = null;
        _statusText = null;
        this.FindControl<TextBlock>("TitleText")!.Text = $"实例设置 - {InstanceTitle()}";

        try
        {
            switch (_page)
            {
                case "overview": BuildOverview(host); break;
                case "settings": BuildSettings(host); break;
                case "modify": BuildModify(host); break;
                case "export": BuildExport(host); break;
                case "saves": BuildSaves(host); break;
                case "screenshots": BuildScreenshots(host); break;
                case "mods": BuildMods(host); break;
                case "resourcepacks": BuildFileList(host, "资源包", "resourcepacks", null, "这里还没有资源包。"); break;
                case "shaderpacks": BuildFileList(host, "光影包", "shaderpacks", null, "这里还没有光影包。"); break;
                case "schematics":
                    BuildFileList(host, "投影原图", "schematics", new[] { ".litematic", ".schematic", ".nbt" }, "这里还没有投影文件。");
                    break;
                case "servers": BuildServers(host); break;
            }
        }
        catch (Exception ex)
        {
            host.Children.Add(Card("读取失败", new Control[]
            {
                Label($"这个页面的数据读取失败：{ex.Message}", 12.5, Color.Parse("#A33A2E")),
            }));
        }
    }

    // ─────────────────────────── 通用小件 ───────────────────────────

    private static TextBlock Label(string text, double size = 12.5, Color? color = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = new SolidColorBrush(color ?? TextGray),
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };

    private static Border Card(string title, IEnumerable<Control> children)
    {
        var inner = new StackPanel { Spacing = 8, Margin = new Thickness(12, 10, 12, 12) };
        foreach (var c in children) inner.Children.Add(c);

        var head = new Border
        {
            Background = new SolidColorBrush(BlueSoft),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 5, 10, 5),
            Child = new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Blue),
            },
        };

        return new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(10),
            BorderBrush = new SolidColorBrush(LineSoft),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Child = new StackPanel { Spacing = 0, Children = { head, inner } },
        };
    }

    /// <summary>PCL 那种扁按钮：用 Border + Tapped 实现，macOS 上比 Button.Click 稳。</summary>
    private static Control FlatButton(string text, Action click, bool accent = false)
    {
        var normal = accent ? Blue : Colors.White;
        var hover = accent ? Color.Parse("#1F2326") : Color.Parse("#FAFAFB");
        var border = new Border
        {
            Background = new SolidColorBrush(normal),
            BorderBrush = new SolidColorBrush(accent ? Blue : LineSoft),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(14, 6, 14, 6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(accent ? Colors.White : TextDark),
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        border.Tapped += (_, _) => click();
        border.PointerEntered += (_, _) => border.Background = new SolidColorBrush(hover);
        border.PointerExited += (_, _) => border.Background = new SolidColorBrush(normal);
        return border;
    }

    private static Control KeyValueRow(string left, string right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*") };
        grid.Children.Add(Label(left));
        var value = Label(right, 12.5, TextDark);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        return grid;
    }

    private static Control EditableRow(string label, Control input)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*") };
        grid.Children.Add(Label(label));
        Grid.SetColumn(input, 1);
        grid.Children.Add(input);
        return grid;
    }

    private static TextBox PlainBox(string watermark) => new()
    {
        Watermark = watermark,
        FontSize = 12.5,
        CornerRadius = new CornerRadius(6),
        Background = Brushes.White,
        BorderBrush = new SolidColorBrush(LineSoft),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(8, 5, 8, 5),
        MinHeight = 32,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private static WrapPanel ButtonRow(params Control[] children)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children)
        {
            if (c is Control ctl) ctl.Margin = new Thickness(0, 0, 8, 8);
            panel.Children.Add(c);
        }
        return panel;
    }

    private string InstanceTitle()
    {
        var name = ReadProfile("display_name");
        return string.IsNullOrWhiteSpace(name) ? _versionId : name;
    }

    private string ProfilePath() =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(_config.GameRoot, "versions", _versionId));

    private string ReadProfile(string key)
    {
        try
        {
            return _config.Root["version_profiles"]?[ProfilePath()]?[key]?.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private void WriteProfile(string key, string value)
    {
        if (_config.Root["version_profiles"] is not JsonObject profiles)
        {
            profiles = new JsonObject();
            _config.Root["version_profiles"] = profiles;
        }
        var path = ProfilePath();
        var obj = profiles[path] as JsonObject ?? new JsonObject();
        obj[key] = value;
        profiles[path] = obj;
        _config.Save();
    }

    private string GameDir() => _config.GameRoot;

    /// <summary>版本隔离：这个实例自己的游戏目录（mods / config / saves 都在里面）。</summary>
    private string InstanceDir() => ModInstance.Dir(_config.GameRoot, _versionId);

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            if (OperatingSystem.IsMacOS()) System.Diagnostics.Process.Start("open", path);
            else if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start("explorer.exe", path);
            else System.Diagnostics.Process.Start("xdg-open", path);
        }
        catch
        {
            // 打不开就算了，界面不崩
        }
    }

    private static string SizeText(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        >= 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes} B",
    };

    private static string TimeText(DateTime time) => time.ToString("yyyy/MM/dd HH:mm");

    // ─────────────────────────── 概览 ───────────────────────────

    private void BuildOverview(StackPanel host)
    {
        var versionsDir = System.IO.Path.Combine(GameDir(), "versions", _versionId);
        var json = System.IO.Path.Combine(versionsDir, _versionId + ".json");
        var type = "";
        try
        {
            if (File.Exists(json))
                type = JsonNode.Parse(File.ReadAllText(json))?["type"]?.ToString() ?? "";
        }
        catch
        {
            // ignore
        }

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titleStack = new StackPanel { Spacing = 3 };
        titleStack.Children.Add(Label(InstanceTitle(), 17, TextDark));
        var sub = $"{_versionId}";
        if (type.Length > 0) sub += $" · {TypeLabel(type)}";
        titleStack.Children.Add(Label(sub, 12));
        head.Children.Add(titleStack);

        var icon = ModIcons.Make(ModIcons.BlockFor(type), 34, true);
        Grid.SetColumn(icon, 1);
        head.Children.Add(icon);

        var headline = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(10),
            BorderBrush = new SolidColorBrush(LineSoft),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            Child = head,
        };
        host.Children.Add(headline);

        // 实例信息
        var info = new List<Control>
        {
            KeyValueRow("启动次数", $"已启动 {ModLaunchSettings.LaunchCount(_config, _versionId)} 次"),
            KeyValueRow("Minecraft", _versionId),
            KeyValueRow("版本类型", type.Length > 0 ? TypeLabel(type) : "未知"),
            KeyValueRow("加载器", LoaderSummary()),
            KeyValueRow("实例目录", versionsDir),
        };
        host.Children.Add(Card("实例信息", info));

        // 个性化
        var desc = ReadProfile("description");
        var favorite = ReadProfile("favorite") == "true";
        var editHost = new StackPanel { Spacing = 8, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
        var editLabel = Label("修改实例名", 12);
        var editBox = PlainBox("输入新的实例名");
        editBox.Text = InstanceTitle();

        var descHost = new StackPanel { Spacing = 8, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
        var descBox = PlainBox("输入实例描述");
        descBox.Text = desc;

        var personal = new List<Control>
        {
            KeyValueRow("显示名称", InstanceTitle()),
            KeyValueRow("实例描述", string.IsNullOrWhiteSpace(desc) ? "（未设置）" : desc),
            ButtonRow(
                FlatButton("修改实例名", () =>
                {
                    editHost.IsVisible = !editHost.IsVisible;
                    descHost.IsVisible = false;
                    if (editHost.IsVisible) editBox.Text = InstanceTitle();
                }),
                FlatButton("修改实例描述", () =>
                {
                    descHost.IsVisible = !descHost.IsVisible;
                    editHost.IsVisible = false;
                    if (descHost.IsVisible) descBox.Text = ReadProfile("description");
                }),
                FlatButton(favorite ? "取消收藏" : "加入收藏", ToggleFavorite)),
            editHost,
            descHost,
        };

        editHost.Children.Add(Label("新的实例名", 12));
        editHost.Children.Add(editBox);
        editHost.Children.Add(ButtonRow(
            FlatButton("保存名称", () =>
            {
                WriteProfile("display_name", editBox.Text?.Trim() ?? "");
                Reload();
            }, true),
            FlatButton("取消", () => editHost.IsVisible = false)));

        descHost.Children.Add(Label("实例描述", 12));
        descHost.Children.Add(descBox);
        descHost.Children.Add(ButtonRow(
            FlatButton("保存描述", () =>
            {
                WriteProfile("description", descBox.Text?.Trim() ?? "");
                Reload();
            }, true),
            FlatButton("取消", () => descHost.IsVisible = false)));

        host.Children.Add(Card("个性化", personal));

        // 快捷方式
        host.Children.Add(Card("快捷方式", new Control[]
        {
            ButtonRow(
                FlatButton("实例文件夹", () => OpenFolder(versionsDir)),
                FlatButton("存档文件夹", () => OpenFolder(System.IO.Path.Combine(InstanceDir(), "saves"))),
                FlatButton("模组文件夹", () => OpenFolder(System.IO.Path.Combine(InstanceDir(), "mods")))),
        }));
    }

    private static string TypeLabel(string type) => type switch
    {
        "release" => "正式版",
        "snapshot" => "快照版",
        "old_beta" => "远古 Beta",
        "old_alpha" => "远古 Alpha",
        _ => type,
    };

    private string LoaderSummary()
    {
        var dir = System.IO.Path.Combine(GameDir(), "versions", _versionId);
        var json = System.IO.Path.Combine(dir, _versionId + ".json");
        var loaders = new List<string>();
        try
        {
            if (File.Exists(json))
            {
                var text = File.ReadAllText(json);
                if (text.Contains("net.fabricmc", StringComparison.OrdinalIgnoreCase)) loaders.Add("Fabric");
                if (text.Contains("net.neoforged", StringComparison.OrdinalIgnoreCase)) loaders.Add("NeoForge");
                else if (text.Contains("net.minecraftforge", StringComparison.OrdinalIgnoreCase)) loaders.Add("Forge");
                if (text.Contains("optifine", StringComparison.OrdinalIgnoreCase)) loaders.Add("OptiFine");
            }
        }
        catch
        {
            // ignore
        }
        return loaders.Count == 0 ? "原版" : string.Join(" + ", loaders);
    }

    private void ToggleFavorite()
    {
        var current = ReadProfile("favorite") == "true";
        WriteProfile("favorite", current ? "false" : "true");
        Reload();
    }

    // ─────────────────────────── 设置 ───────────────────────────

    private static int TotalMemoryMb()
    {
        try
        {
            var bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            var mb = (int)(bytes / 1024 / 1024);
            if (mb < 1024) return 8192;
            return mb / 256 * 256;
        }
        catch
        {
            return 8192;
        }
    }

    private int UsedMemoryMb()
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            return (int)(proc.WorkingSet64 / 1024 / 1024);
        }
        catch
        {
            return 0;
        }
    }

    private void BuildSettings(StackPanel host)
    {
        var resolved = ModLaunchSettings.Resolve(_config, _versionId);
        var totalMb = TotalMemoryMb();
        var maxLimit = Math.Max(4096, totalMb);

        host.Children.Add(new Border
        {
            Background = new SolidColorBrush(BlueSoft),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Child = Label("这些设置只对该游戏实例生效，不影响其他实例。", 12, Color.Parse("#2B2F33")),
        });

        // 启动选项
        _titleBox = PlainBox("留空则使用版本名");
        _titleBox.Text = resolved.WindowTitle;
        _javaBox = PlainBox("留空则自动检测匹配的 Java");
        _javaBox.Text = resolved.JavaPath;
        _jvmBox = PlainBox("例如 -XX:+UseG1GC，用空格分隔");
        _jvmBox.Text = resolved.JvmArguments;

        var javaRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        javaRow.Children.Add(_javaBox);
        var browse = FlatButton("浏览", () => _ = BrowseJavaAsync());
        browse.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(browse, 1);
        javaRow.Children.Add(browse);

        host.Children.Add(Card("启动选项", new Control[]
        {
            EditableRow("游戏窗口标题", _titleBox),
            EditableRow("游戏 Java", javaRow),
            EditableRow("额外 JVM 参数", _jvmBox),
            Label($"内存来源：{resolved.MemorySource}　Java 来源：{resolved.JavaSource}", 11.5),
        }));

        // 内存
        _maxValue = Label("", 12.5, TextDark);
        _maxSlider = new Slider
        {
            Minimum = 512,
            Maximum = maxLimit,
            Value = Math.Clamp(resolved.MemoryMb, 512, maxLimit),
            TickFrequency = 256,
            IsSnapToTickEnabled = true,
            Width = 320,
        };
        _maxValue.Text = $"{(int)_maxSlider.Value} MB";

        _minValue = Label("", 12.5, TextDark);
        _minSlider = new Slider
        {
            Minimum = 512,
            Maximum = maxLimit,
            Value = Math.Clamp(resolved.InitialMemoryMb > 0 ? resolved.InitialMemoryMb : resolved.MemoryMb / 2, 512, maxLimit),
            TickFrequency = 256,
            IsSnapToTickEnabled = true,
            Width = 320,
        };
        _minValue.Text = $"{(int)_minSlider.Value} MB";

        _maxSlider.ValueChanged += (_, e) =>
        {
            _maxValue.Text = $"{(int)e.NewValue} MB";
            if (_minSlider is not null && _minSlider.Value > e.NewValue)
            {
                _minSlider.Value = e.NewValue;
                _minValue!.Text = $"{(int)e.NewValue} MB";
            }
        };
        _minSlider.ValueChanged += (_, e) =>
        {
            _minValue.Text = $"{(int)e.NewValue} MB";
            if (_maxSlider is not null && e.NewValue > _maxSlider.Value)
            {
                var capped = _maxSlider.Value;
                _minSlider.Value = capped;
                _minValue.Text = $"{(int)capped} MB";
            }
        };

        var memoryRows = new List<Control>
        {
            EditableRow("最大内存 (-Xmx)", new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { _maxSlider, _maxValue },
            }),
            EditableRow("初始内存 (-Xms)", new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { _minSlider, _minValue },
            }),
            Label($"本机物理内存约 {totalMb / 1024.0:0.#} GB，启动器自身占用 {UsedMemoryMb()} MB。", 11.5),
        };
        host.Children.Add(Card("游戏内存", memoryRows));

        // 服务器
        _serverBox = PlainBox("例如 play.example.com:25565，留空则不自动进入");
        _serverBox.Text = resolved.Server;
        var serverNote = Label("启动后自动进入该服务器；新版用 --quickPlayMultiplayer，旧版回落到 --server/--port。", 11.5);
        host.Children.Add(Card("服务器", new Control[]
        {
            EditableRow("自动进入服务器", _serverBox),
            serverNote,
        }));

        // 保存
        var status = Label("", 12);
        _statusText = status;
        host.Children.Add(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                ButtonRow(
                    FlatButton("保存设置", () => SaveFromInputs(status), true),
                    FlatButton("撤回本次修改", Render)),
                status,
            },
        });
    }

    private void SaveFromInputs(TextBlock status)
    {
        var max = (int)Math.Round(_maxSlider?.Value ?? 2048);
        var min = (int)Math.Round(_minSlider?.Value ?? 1024);
        if (min > max) min = max;
        var java = _javaBox?.Text?.Trim() ?? "";
        if (java.Length > 0 && !File.Exists(java))
        {
            status.Text = $"提示：{java} 当前不存在，启动会失败。";
            status.Foreground = new SolidColorBrush(Color.Parse("#A33A2E"));
        }
        else
        {
            status.Foreground = new SolidColorBrush(Color.Parse("#2F7D4F"));
        }
        ModLaunchSettings.SaveProfile(_config, _versionId, max, java,
            _jvmBox?.Text?.Trim() ?? "", min,
            _serverBox?.Text?.Trim() ?? "", _titleBox?.Text?.Trim() ?? "");
        status.Text = "已保存，下次启动生效。";
    }

    private async Task BrowseJavaAsync()
    {
        try
        {
            var files = await Avalonia.Controls.TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 java 可执行文件",
                AllowMultiple = false,
            });
            var file = files.FirstOrDefault();
            if (file?.TryGetLocalPath() is { Length: > 0 } path && _javaBox is not null)
                _javaBox.Text = path;
        }
        catch
        {
            // ignore
        }
    }

    // ─────────────────────────── 修改 ───────────────────────────

    private void BuildModify(StackPanel host)
    {
        var rows = new List<Control>
        {
            KeyValueRow("Minecraft", _versionId),
        };

        var dir = System.IO.Path.Combine(GameDir(), "versions", _versionId);
        var json = System.IO.Path.Combine(dir, _versionId + ".json");
        var loader = LoaderSummary();
        rows.Add(KeyValueRow("加载器", loader));

        // 从 mods 里识别加载器核心组件（真实文件）
        var modsDir = System.IO.Path.Combine(InstanceDir(), "mods");
        var apiFiles = new List<string>();
        if (Directory.Exists(modsDir))
        {
            foreach (var f in Directory.GetFiles(modsDir))
            {
                var name = System.IO.Path.GetFileName(f).ToLowerInvariant();
                if (!name.EndsWith(".jar") && !name.EndsWith(".jar.disabled")) continue;
                if (name.Contains("fabric-api") || name.Contains("fabric_api")) apiFiles.Add(System.IO.Path.GetFileName(f));
            }
        }
        rows.Add(KeyValueRow("Fabric API", apiFiles.Count == 0 ? "未安装" : string.Join("、", apiFiles)));
        rows.Add(KeyValueRow("版本文件", File.Exists(json) ? json : "缺失（需要重新安装）"));

        host.Children.Add(Card("游戏本体", rows));

        host.Children.Add(Card("操作", new Control[]
        {
            ButtonRow(
                FlatButton("打开实例文件夹", () => OpenFolder(dir)),
                FlatButton("打开模组文件夹", () => OpenFolder(modsDir)),
                FlatButton("重新检测", Reload)),
            Label("如需更换加载器或 Minecraft 版本，请到「游戏版本下载」安装对应版本后再选择它。", 11.5),
        }));
    }

    // ─────────────────────────── 导出 ───────────────────────────

    private void BuildExport(StackPanel host)
    {
        var status = Label("导出会把该实例的版本文件、模组与配置打成一个 zip 包，可以直接分享或备份。", 12);
        var progress = Label("", 12, TextDark);

        host.Children.Add(Card("导出实例", new Control[]
        {
            KeyValueRow("实例", _versionId),
            KeyValueRow("包含内容", "versions/版本文件、mods、config、options.txt、servers.dat"),
            status,
            progress,
            ButtonRow(FlatButton("导出为压缩包…", () => _ = ExportAsync(progress), true)),
        }));
    }

    private async Task ExportAsync(TextBlock progress)
    {
        try
        {
            var suggested = _versionId + "-instance.zip";
            var file = await Avalonia.Controls.TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出实例",
                SuggestedFileName = suggested,
                DefaultExtension = "zip",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("压缩包") { Patterns = new[] { "*.zip" } },
                },
            });
            var target = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(target)) return;

            progress.Text = "正在打包…";
            var root = GameDir();
            var versionDir = System.IO.Path.Combine(root, "versions", _versionId);
            var extras = new[] { "mods", "config", "resourcepacks", "shaderpacks", "schematics" };

            await Task.Run(() =>
            {
                if (File.Exists(target)) File.Delete(target);
                using var zip = ZipFile.Open(target, ZipArchiveMode.Create);
                AddDirectory(zip, versionDir, "versions/" + _versionId);
                foreach (var extra in extras)
                {
                    var path = System.IO.Path.Combine(root, extra);
                    if (Directory.Exists(path)) AddDirectory(zip, path, extra);
                }
                foreach (var single in new[] { "options.txt", "servers.dat" })
                {
                    var path = System.IO.Path.Combine(root, single);
                    if (File.Exists(path)) zip.CreateEntryFromFile(path, single);
                }
            });

            var size = new FileInfo(target).Length;
            progress.Text = $"导出完成：{target}（{SizeText(size)}）";
            progress.Foreground = new SolidColorBrush(Color.Parse("#2F7D4F"));
        }
        catch (Exception ex)
        {
            progress.Text = $"导出失败：{ex.Message}";
            progress.Foreground = new SolidColorBrush(Color.Parse("#A33A2E"));
        }
    }

    private static void AddDirectory(ZipArchive zip, string sourceDir, string prefix)
    {
        if (!Directory.Exists(sourceDir)) return;
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = System.IO.Path.GetRelativePath(sourceDir, file).Replace('\\', '/');
            zip.CreateEntryFromFile(file, prefix + "/" + rel, CompressionLevel.Fastest);
        }
    }

    // ─────────────────────────── 存档 ───────────────────────────

    private void BuildSaves(StackPanel host)
    {
        var savesDir = System.IO.Path.Combine(InstanceDir(), "saves");
        Directory.CreateDirectory(savesDir);
        var dirs = Directory.GetDirectories(savesDir)
            .Select(d => new DirectoryInfo(d))
            .OrderByDescending(d => d.LastWriteTime)
            .ToList();

        host.Children.Add(Card("快捷操作", new Control[]
        {
            ButtonRow(
                FlatButton("打开存档文件夹", () => OpenFolder(savesDir)),
                FlatButton("刷新", Reload)),
            Label($"存档列表（{dirs.Count}）", 12, TextDark),
        }));

        var rows = new List<Control>();
        if (dirs.Count == 0) rows.Add(Label("这个实例还没有存档。", 12));
        foreach (var dir in dirs)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(Label(dir.Name, 12.8, TextDark));
            stack.Children.Add(Label($"最后修改：{TimeText(dir.LastWriteTime)}", 11.3));
            row.Children.Add(stack);
            var open = FlatButton("打开", () => OpenFolder(dir.FullName));
            Grid.SetColumn(open, 1);
            row.Children.Add(open);
            rows.Add(new Border
            {
                Padding = new Thickness(8, 6, 8, 6),
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.Parse("#FFFFFF")),
                BorderBrush = new SolidColorBrush(LineSoft),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = row,
            });
        }
        host.Children.Add(Card("存档列表", rows));
    }

    // ─────────────────────────── 截图 ───────────────────────────

    private void BuildScreenshots(StackPanel host)
    {
        var dir = System.IO.Path.Combine(InstanceDir(), "screenshots");
        Directory.CreateDirectory(dir);
        var files = Directory.GetFiles(dir)
            .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTime)
            .ToList();

        host.Children.Add(Card("快捷操作", new Control[]
        {
            ButtonRow(
                FlatButton("打开截图文件夹", () => OpenFolder(dir)),
                FlatButton("刷新", Reload)),
            Label($"共 {files.Count} 张截图", 12, TextDark),
        }));

        var grid = new WrapPanel { Orientation = Orientation.Horizontal };
        if (files.Count == 0)
        {
            grid.Children.Add(Label("这个实例还没有截图。", 12));
        }
        foreach (var file in files)
        {
            var thumb = new Border
            {
                Width = 210,
                Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(LineSoft),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel
                {
                    Spacing = 5,
                    Children =
                    {
                        LoadThumb(file, 198, 118),
                        Label(System.IO.Path.GetFileName(file), 11.2),
                        Label(TimeText(File.GetLastWriteTime(file)), 10.6),
                    },
                },
            };
            thumb.Tapped += (_, _) => OpenFolder(file);
            grid.Children.Add(thumb);
        }
        host.Children.Add(Card("截图", new[] { grid }));
    }

    private static Control LoadThumb(string path, double width, double height)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var bitmap = Bitmap.DecodeToWidth(stream, (int)width * 2);
            return new Image
            {
                Source = bitmap,
                Width = width,
                Height = height,
                Stretch = Stretch.UniformToFill,
            };
        }
        catch
        {
            return new Border
            {
                Width = width,
                Height = height,
                Background = new SolidColorBrush(Color.Parse("#F6F6F7")),
                Child = Label("无法预览", 11),
            };
        }
    }

    // ─────────────────────────── 模组 ───────────────────────────

    private void BuildMods(StackPanel host)
    {
        var dir = System.IO.Path.Combine(InstanceDir(), "mods");
        Directory.CreateDirectory(dir);
        var files = Directory.GetFiles(dir)
            .Where(f =>
            {
                var n = f.ToLowerInvariant();
                return n.EndsWith(".jar") || n.EndsWith(".jar.disabled");
            })
            .OrderBy(f => System.IO.Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();

        var enabled = files.Count(f => !f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase));

        host.Children.Add(Card("快捷操作", new Control[]
        {
            ButtonRow(
                FlatButton("打开文件夹", () => OpenFolder(dir)),
                FlatButton("刷新", Reload)),
            Label($"共 {files.Count} 个模组，已启用 {enabled} 个。", 12, TextDark),
        }));

        var rows = new List<Control>();
        if (files.Count == 0) rows.Add(Label("这个实例还没有安装模组。", 12));
        foreach (var file in files)
        {
            var name = System.IO.Path.GetFileName(file);
            var isOn = !file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(Label(isOn ? name : name[..^".disabled".Length], 12.6, TextDark));
            var info = new FileInfo(file);
            stack.Children.Add(Label($"{(isOn ? "已启用" : "已禁用")} · {SizeText(info.Length)}", 11.2));
            row.Children.Add(stack);

            var toggle = FlatButton(isOn ? "禁用" : "启用", () =>
            {
                try
                {
                    if (isOn) File.Move(file, file + ".disabled");
                    else File.Move(file, file[..^".disabled".Length]);
                }
                catch
                {
                    // ignore
                }
                Reload();
            });
            toggle.Margin = new Thickness(6, 0, 6, 0);
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);

            var open = FlatButton("打开", () => OpenFolder(dir));
            Grid.SetColumn(open, 2);
            row.Children.Add(open);

            rows.Add(new Border
            {
                Padding = new Thickness(8, 6, 8, 6),
                BorderBrush = new SolidColorBrush(LineSoft),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = row,
            });
        }
        host.Children.Add(Card("模组列表", rows));
    }

    // ─────────────────────────── 通用文件列表（资源包/光影包/投影原图） ───────────────────────────

    private void BuildFileList(StackPanel host, string title, string subDir, string[]? extensions, string emptyText)
    {
        var dir = System.IO.Path.Combine(InstanceDir(), subDir);
        Directory.CreateDirectory(dir);

        var items = new List<(string Name, long Size, DateTime Time)>();
        foreach (var file in Directory.GetFiles(dir))
        {
            var ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
            if (extensions is { Length: > 0 } && !extensions.Contains(ext)) continue;
            if (System.IO.Path.GetFileName(file).StartsWith(".", StringComparison.Ordinal)) continue;
            var info = new FileInfo(file);
            items.Add((info.Name, info.Length, info.LastWriteTime));
        }
        foreach (var d in Directory.GetDirectories(dir))
        {
            var info = new DirectoryInfo(d);
            var size = 0L;
            try
            {
                size = info.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            }
            catch
            {
                // ignore
            }
            items.Add((info.Name + "/", size, info.LastWriteTime));
        }
        items = items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();

        host.Children.Add(Card("快捷操作", new Control[]
        {
            ButtonRow(
                FlatButton("打开文件夹", () => OpenFolder(dir)),
                FlatButton("刷新", Reload)),
            Label($"{title}（{items.Count}）", 12, TextDark),
        }));

        var rows = new List<Control>();
        if (items.Count == 0) rows.Add(Label(emptyText, 12));
        foreach (var item in items)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(Label(item.Name, 12.6, TextDark));
            stack.Children.Add(Label($"{SizeText(item.Size)} · {TimeText(item.Time)}", 11.2));
            row.Children.Add(stack);
            var open = FlatButton("打开", () => OpenFolder(dir));
            Grid.SetColumn(open, 1);
            row.Children.Add(open);
            rows.Add(new Border
            {
                Padding = new Thickness(8, 6, 8, 6),
                BorderBrush = new SolidColorBrush(LineSoft),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = row,
            });
        }
        host.Children.Add(Card(title + "列表", rows));
    }

    // ─────────────────────────── 服务器 ───────────────────────────

    private void BuildServers(StackPanel host)
    {
        var dat = System.IO.Path.Combine(InstanceDir(), "servers.dat");
        var servers = MiniNbt.ReadServers(dat);

        host.Children.Add(Card("快捷操作", new Control[]
        {
            ButtonRow(
                FlatButton("打开实例文件夹", () => OpenFolder(InstanceDir())),
                FlatButton("刷新", Reload)),
            Label($"服务器列表（{servers.Count}）· 读取自 servers.dat", 12, TextDark),
        }));

        var rows = new List<Control>();
        if (!File.Exists(dat))
            rows.Add(Label("还没有服务器列表（进入游戏添加一个服务器后就会写进 servers.dat）。", 12));
        else if (servers.Count == 0)
            rows.Add(Label("servers.dat 里没有解析到服务器。", 12));

        foreach (var (name, ip) in servers)
        {
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(Label(string.IsNullOrWhiteSpace(name) ? ip : name, 12.6, TextDark));
            stack.Children.Add(Label(ip, 11.2));
            rows.Add(new Border
            {
                Padding = new Thickness(8, 6, 8, 6),
                BorderBrush = new SolidColorBrush(LineSoft),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = stack,
            });
        }
        host.Children.Add(Card("服务器列表", rows));
    }
}

/// <summary>
/// 极简 NBT 读取：只为了把 servers.dat 里的服务器名与地址读出来（不引入第三方库）。
/// </summary>
internal static class MiniNbt
{
    public static List<(string Name, string Ip)> ReadServers(string path)
    {
        var result = new List<(string, string)>();
        if (!File.Exists(path)) return result;
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            var rootType = reader.ReadByte();
            if (rootType != 10) return result;
            ReadString(reader); // root name
            ReadCompound(reader, result, 0);
        }
        catch
        {
            // 文件损坏就当作空列表
        }
        return result;
    }

    private static void ReadCompound(BinaryReader reader, List<(string, string)> servers, int depth)
    {
        if (depth > 12) return;
        while (true)
        {
            var type = reader.ReadByte();
            if (type == 0) return;
            var name = ReadString(reader);
            switch (type)
            {
                case 8: ReadString(reader); break;
                case 1: reader.ReadByte(); break;
                case 2: reader.ReadInt16(); break;
                case 3: reader.ReadInt32(); break;
                case 4: reader.ReadInt64(); break;
                case 5: reader.ReadSingle(); break;
                case 6: reader.ReadDouble(); break;
                case 7:
                    var len = reader.ReadInt32();
                    if (len > 0) reader.ReadBytes(len);
                    break;
                case 9:
                    var itemType = reader.ReadByte();
                    var count = reader.ReadInt32();
                    if (itemType == 10)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var entry = new List<(string, string)>();
                            ReadCompound(reader, entry, depth + 1);
                            if (name == "servers")
                            {
                                var serverName = entry.FirstOrDefault(e => e.Item1 == "name").Item2 ?? "";
                                var ip = entry.FirstOrDefault(e => e.Item1 == "ip").Item2 ?? "";
                                if (!string.IsNullOrWhiteSpace(ip)) servers.Add((serverName, ip));
                            }
                        }
                    }
                    else
                    {
                        for (var i = 0; i < count; i++) SkipPayload(reader, itemType);
                    }
                    break;
                case 10:
                    var nested = new List<(string, string)>();
                    ReadCompound(reader, nested, depth + 1);
                    break;
                case 11:
                    var intLen = reader.ReadInt32();
                    if (intLen > 0) reader.ReadInt32s(intLen);
                    break;
                case 12:
                    var longLen = reader.ReadInt32();
                    if (longLen > 0)
                        for (var i = 0; i < longLen; i++) reader.ReadInt64();
                    break;
                default:
                    return;
            }
        }
    }

    private static void SkipPayload(BinaryReader reader, byte type)
    {
        switch (type)
        {
            case 1: reader.ReadByte(); break;
            case 2: reader.ReadInt16(); break;
            case 3: reader.ReadInt32(); break;
            case 4: reader.ReadInt64(); break;
            case 5: reader.ReadSingle(); break;
            case 6: reader.ReadDouble(); break;
            case 7:
                var len = reader.ReadInt32();
                if (len > 0) reader.ReadBytes(len);
                break;
            case 8: ReadString(reader); break;
        }
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = reader.ReadUInt16();
        if (length == 0) return "";
        var bytes = reader.ReadBytes(length);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    private static void ReadInt32s(this BinaryReader reader, int count)
    {
        for (var i = 0; i < count; i++) reader.ReadInt32();
    }
}
