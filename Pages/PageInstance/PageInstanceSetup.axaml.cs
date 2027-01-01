using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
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
    private TextBlock? _overviewStatus;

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

    public PageInstanceSetup(string versionId, ModConfig config, string initialPage = "overview") : this()
    {
        _versionId = versionId;
        _config = config;
        if (NavItems.Any(n => n.Key == initialPage)) _page = initialPage;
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
                Transitions = new Avalonia.Animation.Transitions
                {
                    new Avalonia.Animation.BrushTransition
                    {
                        Property = TextBlock.ForegroundProperty,
                        Duration = TimeSpan.FromMilliseconds(160),
                        Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                    },
                },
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
                // 侧栏底色跟着 PCL 的节奏淡入淡出，不做硬切
                Transitions = new Avalonia.Animation.Transitions
                {
                    new Avalonia.Animation.BrushTransition
                    {
                        Property = Border.BackgroundProperty,
                        Duration = TimeSpan.FromMilliseconds(160),
                        Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                    },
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
        AnimateTurn();
    }

    /// <summary>
    /// 切侧栏页时的进场：淡入 + 8 px 上浮，交给 Transition 让渲染帧驱动（以前是手写 6 段
    /// Task.Delay 循环，肉眼能看到分档，跟 PCL 那种一口气滑进来不一样）。
    /// </summary>
    private void AnimateTurn()
    {
        var host = this.FindControl<StackPanel>("PageHost");
        if (host is null) return;

        var shift = new TranslateTransform(0, 8)
        {
            Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = TranslateTransform.YProperty,
                    Duration = TimeSpan.FromMilliseconds(220),
                    Easing = new CubicEaseOut(),
                },
            },
        };
        host.Opacity = 0;
        host.RenderTransform = shift;
        host.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(170),
                Easing = new CubicEaseOut(),
            },
        };

        Dispatcher.UIThread.Post(() =>
        {
            host.Opacity = 1;
            shift.Y = 0;
        }, DispatcherPriority.Render);
        DispatcherTimer.RunOnce(() =>
        {
            host.Opacity = 1;
            shift.Y = 0;
        }, TimeSpan.FromMilliseconds(320));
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
        _overviewStatus = null;
        var overview = _page == "overview";
        var body = this.FindControl<Grid>("SetupBody");
        var nav = this.FindControl<Border>("NavPanel");
        var titleBar = this.FindControl<Border>("TitleBar");
        var contentScroll = this.FindControl<ScrollViewer>("ContentScroll");
        if (body is not null)
            body.ColumnDefinitions = new ColumnDefinitions("208,*");
        if (nav is not null) nav.IsVisible = true;
        if (titleBar is not null) titleBar.IsVisible = true;
        if (contentScroll is not null)
        {
            Grid.SetColumn(contentScroll, 1);
            contentScroll.Background = Brushes.Transparent;
        }
        host.Margin = new Thickness(18, 16, 18, 20);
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
                case "mods": BuildResourcePage(host, ResKind.Mods); break;
                case "resourcepacks": BuildResourcePage(host, ResKind.Packs); break;
                case "shaderpacks": BuildResourcePage(host, ResKind.Shaders); break;
                case "schematics": BuildResourcePage(host, ResKind.Schematics); break;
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
        // wave 风格输入框自带浮动标签：把行标签并进输入框，原占位提示挪到 ToolTip。
        var boxes = new List<TextBox>();
        CollectTextBoxes(input, boxes);
        if (boxes.Count == 1)
        {
            ApplyWaveLabel(boxes[0], label);
            CenterRowButtons(input);
            return input;
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*") };
        grid.Children.Add(Label(label));
        Grid.SetColumn(input, 1);
        grid.Children.Add(input);
        return grid;
    }

    private static void CollectTextBoxes(Control root, List<TextBox> found)
    {
        switch (root)
        {
            case TextBox box:
                found.Add(box);
                break;
            case Panel panel:
                foreach (var child in panel.Children) CollectTextBoxes(child, found);
                break;
            case Border { Child: Control borderChild }:
                CollectTextBoxes(borderChild, found);
                break;
            case ContentControl { Content: Control content }:
                CollectTextBoxes(content, found);
                break;
            case Decorator { Child: Control decoratorChild }:
                CollectTextBoxes(decoratorChild, found);
                break;
        }
    }

    private static void ApplyWaveLabel(TextBox box, string label)
    {
        var hint = box.PlaceholderText;
        if (!string.IsNullOrWhiteSpace(hint) && hint != label && ToolTip.GetTip(box) is null)
            ToolTip.SetTip(box, hint);
        box.PlaceholderText = label;
    }

    private static void CenterRowButtons(Control root)
    {
        switch (root)
        {
            case Button { Height: > 0 } button:
                button.VerticalAlignment = VerticalAlignment.Center;
                break;
            case Panel panel:
                foreach (var child in panel.Children) CenterRowButtons(child);
                break;
            case Border { Child: Control borderChild }:
                CenterRowButtons(borderChild);
                break;
            case ContentControl { Content: Control content }:
                CenterRowButtons(content);
                break;
            case Decorator { Child: Control decoratorChild }:
                CenterRowButtons(decoratorChild);
                break;
        }
    }

    private static TextBox PlainBox(string watermark) => new()
    {
        PlaceholderText = watermark,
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
        var jsonPath = System.IO.Path.Combine(versionsDir, _versionId + ".json");
        JsonObject? meta = null;
        var type = "";
        try
        {
            if (File.Exists(jsonPath))
            {
                meta = JsonNode.Parse(File.ReadAllText(jsonPath)) as JsonObject;
                type = meta?["type"]?.ToString() ?? "";
            }
        }
        catch
        {
            // 版本 json 坏了也照常展示概览
        }

        var mcVersion = ModInstance.MinecraftVersion(_config, _versionId);
        if (string.IsNullOrWhiteSpace(mcVersion)) mcVersion = _versionId;
        var loaderKind = ModInstance.LoaderKind(_config, _versionId);
        var loaderName = LoaderDisplayName(loaderKind);
        var loaderVersion = LoaderVersion(meta, loaderKind, mcVersion, _versionId);
        var loaderLine = loaderKind == "none"
            ? ""
            : (string.IsNullOrWhiteSpace(loaderVersion) ? loaderName : $"{loaderName} {loaderVersion}");
        var typeLabel = type.Length > 0 ? TypeLabel(type) : "未知";

        var textBrush = ModTheme.BrushResource("QaTextBrush", "#1B1B1B");
        var dimBrush = ModTheme.BrushResource("QaTextDimBrush", "#3D3D3D");
        var mutedBrush = ModTheme.BrushResource("QaMutedBrush", "#6B7280");
        var tagBg = new SolidColorBrush(Color.Parse(ModTheme.IsDark ? "#2B3744" : "#E4EBF4"));
        var tagFg = new SolidColorBrush(Color.Parse(ModTheme.IsDark ? "#C5D2E0" : "#5E6B7B"));

        // ── 顶部：实例名 + 标签 + 一行概述 ──
        var header = new StackPanel { Spacing = 4, Margin = new Thickness(0) };
        header.Children.Add(new TextBlock
        {
            Text = InstanceTitle(),
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            Foreground = textBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var tagRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        tagRow.Children.Add(OverviewTag(mcVersion, tagBg, tagFg));
        if (!string.IsNullOrWhiteSpace(loaderLine)) tagRow.Children.Add(OverviewTag(loaderLine, tagBg, tagFg));
        header.Children.Add(tagRow);
        header.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(loaderLine)
                ? $"{typeLabel} {mcVersion}"
                : $"{typeLabel} {mcVersion}, {loaderLine}",
            FontSize = 12,
            Foreground = mutedBrush,
        });
        host.Children.Add(OverviewSurface(header));

        // ── 实例信息 ──
        var infoGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            ColumnSpacing = 16,
        };
        var launchCount = ModLaunchSettings.LaunchCount(_config, _versionId);
        infoGrid.Children.Add(OverviewInfoTile("启动次数", $"已启动 {launchCount} 次",
            ModIcons.Make("block_gold", 34, true), 0, glow: true));
        infoGrid.Children.Add(OverviewInfoTile("Minecraft", mcVersion,
            ModIcons.Make(ModIcons.BlockHeroFor(type), 34, true), 1));
        infoGrid.Children.Add(OverviewInfoTile(
            loaderKind == "none" ? "加载器" : loaderName,
            loaderKind == "none" ? "原版" : (string.IsNullOrWhiteSpace(loaderVersion) ? "—" : loaderVersion),
            TagGlyph(), 2));
        host.Children.Add(OverviewCard("实例信息", infoGrid));

        // ── 个性化 ──
        var iconOptions = new (string Label, string Value)[]
        {
            ("自动", "auto"),
            ("草方块", "block_grass_hero"),
            ("金块", "block_gold"),
            ("圆石", "block_cobble"),
            ("命令方块", "block_command"),
            ("Fabric", "loader_fabric"),
            ("Forge", "loader_forge"),
            ("NeoForge", "loader_neo"),
            ("OptiFine", "loader_optifine"),
        };
        var categoryOptions = new (string Label, string Value)[]
        {
            ("自动", "auto"),
            ("正式版", "release"),
            ("测试版", "snapshot"),
            ("旧版本", "old"),
            ("收藏", "favorite"),
        };
        var storedIcon = ReadProfile("icon");
        var iconIndex = Array.FindIndex(iconOptions, o => o.Value == storedIcon);
        if (iconIndex < 0) iconIndex = 0;
        var storedCategory = ReadProfile("category");
        var categoryIndex = Array.FindIndex(categoryOptions, o => o.Value == storedCategory);
        if (categoryIndex < 0) categoryIndex = 0;

        var iconCombo = MakeCombo(iconOptions.Select(o => o.Label).ToList(), iconIndex);
        iconCombo.SelectionChanged += (_, _) =>
        {
            if (iconCombo.SelectedIndex >= 0) WriteProfile("icon", iconOptions[iconCombo.SelectedIndex].Value);
        };
        var categoryCombo = MakeCombo(categoryOptions.Select(o => o.Label).ToList(), categoryIndex);
        categoryCombo.SelectionChanged += (_, _) =>
        {
            if (categoryCombo.SelectedIndex >= 0) WriteProfile("category", categoryOptions[categoryCombo.SelectedIndex].Value);
        };

        var desc = ReadProfile("description");
        var favorite = ReadProfile("favorite") == "true";
        var editHost = new StackPanel { Spacing = 8, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
        var editBox = PlainBox("新的实例名");
        ToolTip.SetTip(editBox, "输入新的实例名");
        editBox.Text = InstanceTitle();

        var descHost = new StackPanel { Spacing = 8, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
        var descBox = PlainBox("实例描述");
        ToolTip.SetTip(descBox, "输入实例描述");
        descBox.Text = desc;

        editHost.Children.Add(editBox);
        editHost.Children.Add(WrapButtons(
            PclButton("保存名称", () =>
            {
                WriteProfile("display_name", editBox.Text?.Trim() ?? "");
                Reload();
            }, PclButtonKind.Primary),
            PclButton("取消", () => editHost.IsVisible = false)));

        descHost.Children.Add(descBox);
        descHost.Children.Add(WrapButtons(
            PclButton("保存描述", () =>
            {
                WriteProfile("description", descBox.Text?.Trim() ?? "");
                Reload();
            }, PclButtonKind.Primary),
            PclButton("取消", () => descHost.IsVisible = false)));

        var personalButtons = WrapButtons(
            PclButton("修改实例名", () =>
            {
                editHost.IsVisible = !editHost.IsVisible;
                descHost.IsVisible = false;
                if (editHost.IsVisible) editBox.Text = InstanceTitle();
            }),
            PclButton("修改实例描述", () =>
            {
                descHost.IsVisible = !descHost.IsVisible;
                editHost.IsVisible = false;
                if (descHost.IsVisible) descBox.Text = ReadProfile("description");
            }),
            PclButton(favorite ? "取消收藏" : "加入收藏夹", ToggleFavorite));
        host.Children.Add(OverviewCard("个性化",
            SettingRow("图标", iconCombo),
            SettingRow("分类", categoryCombo),
            personalButtons,
            editHost,
            descHost));

        // ── 快捷方式 ──
        host.Children.Add(OverviewCard("快捷方式", WrapButtons(
            PclButton("实例文件夹", () => OpenFolder(versionsDir)),
            PclButton("存档文件夹", () => OpenFolder(System.IO.Path.Combine(InstanceDir(), "saves"))),
            PclButton("模组文件夹", () => OpenFolder(System.IO.Path.Combine(InstanceDir(), "mods"))))));

        // ── 高级管理 ──
        var status = new TextBlock
        {
            FontSize = 12,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            Margin = new Thickness(0, 2, 0, 0),
        };
        _overviewStatus = status;
        host.Children.Add(OverviewCard("高级管理",
            WrapButtons(
                PclButton("导出启动脚本", () => _ = ExportLaunchScriptAsync(status)),
                PclButton("测试游戏", () => _ = TestGameAsync(status)),
                PclButton("补全文件", () => CompleteFiles(status)),
                PclButton("重置", () => ResetInstanceSettings(status))),
            WrapButtons(
                PclButton("删除实例", ConfirmDeleteInstance, PclButtonKind.Danger),
                PclButton("修补核心", () => _ = RepairCoreAsync(status), PclButtonKind.Dark)),
            status));
    }

    // ─────────────────────────── 概览构件 ───────────────────────────

    private static Border OverviewCard(string title, params Control[] children)
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = ModTheme.BrushResource("QaTextBrush", "#1B1B1B"),
        });
        foreach (var child in children) stack.Children.Add(child);
        return new Border
        {
            Background = ModTheme.BrushResource("QaSurfaceBrush", "#FFFFFF"),
            BorderBrush = ModTheme.BrushResource("QaLineBrush", "#E6E6E6"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14, 18, 15),
            BoxShadow = BoxShadows.Parse(ModTheme.IsDark ? "0 10 26 0 #33000000" : "0 10 26 0 #12000000"),
            Child = stack,
        };
    }

    private static Border OverviewSurface(Control child) => new()
    {
        Background = ModTheme.BrushResource("QaSurfaceBrush", "#FFFFFF"),
        BorderBrush = ModTheme.BrushResource("QaLineBrush", "#E6E6E6"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(18, 14, 18, 15),
        BoxShadow = BoxShadows.Parse(ModTheme.IsDark ? "0 10 26 0 #33000000" : "0 10 26 0 #12000000"),
        Child = child,
    };

    private static Border OverviewTag(string text, IBrush background, IBrush foreground) => new()
    {
        Background = background,
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(8, 3, 8, 3),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private static Control OverviewInfoTile(string label, string value, Control icon, int column, bool glow = false)
    {
        var iconHost = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(12),
            Background = ModTheme.BrushResource("QaSurface2Brush", "#F5F5F5"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon,
        };
        if (glow) iconHost.BoxShadow = BoxShadows.Parse("0 0 16 0 #332F6FD0");

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            Foreground = ModTheme.BrushResource("QaMutedBrush", "#6B7280"),
        });
        texts.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = ModTheme.BrushResource("QaTextBrush", "#1B1B1B"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children = { iconHost, texts },
        };
        Grid.SetColumn(row, column);
        return row;
    }

    private static Control TagGlyph()
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M3.2 11.6 V5.4 A1.8 1.8 0 0 1 5 3.6 H11.2 L20.2 12.6 L12.6 20.2 Z M7 7 H7.2"),
            Stroke = new SolidColorBrush(Color.Parse("#4E7FD0")),
            StrokeThickness = 1.8,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = 23,
            Height = 23,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return path;
    }

    private static ComboBox MakeCombo(IReadOnlyList<string> items, int selectedIndex)
    {
        var combo = new ComboBox
        {
            ItemsSource = items,
            SelectedIndex = selectedIndex,
            Width = double.NaN,
            Height = 36,
            FontSize = 13,
            CornerRadius = new CornerRadius(8),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        return combo;
    }

    private static Control SettingRow(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*") };
        grid.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            Foreground = ModTheme.BrushResource("QaTextDimBrush", "#3D3D3D"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    private enum PclButtonKind { Normal, Primary, Danger, Dark }

    private static Control PclButton(string text, Action click, PclButtonKind kind = PclButtonKind.Normal)
    {
        var dark = ModTheme.IsDark;
        var normal = kind switch
        {
            PclButtonKind.Primary => Color.Parse("#3B82F6"),
            _ => dark ? Color.Parse("#1F2833") : Colors.White,
        };
        var hover = kind switch
        {
            PclButtonKind.Primary => Color.Parse("#2563EB"),
            PclButtonKind.Danger => dark ? Color.Parse("#3A2222") : Color.Parse("#FFF3F3"),
            _ => dark ? Color.Parse("#283341") : Color.Parse("#F2F7FE"),
        };
        var borderColor = kind switch
        {
            PclButtonKind.Primary => Color.Parse("#3B82F6"),
            PclButtonKind.Danger => Color.Parse("#D9534F"),
            PclButtonKind.Dark => dark ? Color.Parse("#C3CCD6") : Color.Parse("#4B5563"),
            _ => dark ? Color.Parse("#3A4654") : Color.Parse("#D5DDE8"),
        };
        var foreground = kind switch
        {
            PclButtonKind.Primary => Colors.White,
            PclButtonKind.Danger => Color.Parse("#D9534F"),
            _ => dark ? Color.Parse("#E8E8E8") : Color.Parse("#2B3340"),
        };

        var border = new Border
        {
            Background = new SolidColorBrush(normal),
            BorderBrush = new SolidColorBrush(borderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(foreground),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        };
        border.Tapped += (_, _) => click();
        border.PointerEntered += (_, _) =>
        {
            border.Background = new SolidColorBrush(hover);
            if (kind == PclButtonKind.Danger) border.BorderBrush = new SolidColorBrush(Color.Parse("#C0392B"));
        };
        border.PointerExited += (_, _) =>
        {
            border.Background = new SolidColorBrush(normal);
            border.BorderBrush = new SolidColorBrush(borderColor);
        };
        return border;
    }

    private static WrapPanel WrapButtons(params Control[] children)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children)
        {
            child.Margin = new Thickness(0, 0, 10, 8);
            panel.Children.Add(child);
        }
        return panel;
    }

    private static string LoaderDisplayName(string kind) => kind switch
    {
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "optifine" => "OptiFine",
        _ => "原版",
    };

    private static string? AfterPrefix(string name, string prefix) =>
        name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? name[prefix.Length..] : null;

    private static string LoaderVersion(JsonObject? meta, string kind, string mcVersion, string versionId)
    {
        if (kind == "none") return "";
        try
        {
            if (meta?["libraries"] is JsonArray libs)
            {
                foreach (var lib in libs.OfType<JsonObject>())
                {
                    var name = lib["name"]?.ToString() ?? "";
                    string? version = kind switch
                    {
                        "fabric" => AfterPrefix(name, "net.fabricmc:fabric-loader:"),
                        "forge" => AfterPrefix(name, "net.minecraftforge:forge:"),
                        "neoforge" => AfterPrefix(name, "net.neoforged:neoforge:"),
                        _ => null,
                    };
                    if (string.IsNullOrWhiteSpace(version)) continue;
                    version = version.Split(':')[0];
                    if (kind == "forge" && !string.IsNullOrWhiteSpace(mcVersion) &&
                        version.StartsWith(mcVersion + "-", StringComparison.OrdinalIgnoreCase))
                        version = version[(mcVersion.Length + 1)..];
                    if (!string.IsNullOrWhiteSpace(version)) return version;
                }
            }
        }
        catch
        {
            // 库列表异常时继续从版本名里猜
        }

        var id = versionId ?? "";
        Match match = kind switch
        {
            "fabric" => Regex.Match(id, @"fabric[-_ ]?(?:loader[-_ ]?)?(\d[\w.\-+]+)", RegexOptions.IgnoreCase),
            "forge" => Regex.Match(id, @"forge[-_ ]?(\d[\d.\-]+)", RegexOptions.IgnoreCase),
            "neoforge" => Regex.Match(id, @"neoforge[-_ ]?(\d[\d.\-]+)", RegexOptions.IgnoreCase),
            "optifine" => Regex.Match(id, @"optifine[-_ ]?([^\s]+)", RegexOptions.IgnoreCase),
            _ => Match.Empty,
        };
        return match.Success ? match.Groups[1].Value : "";
    }

    private static void SetOverviewStatus(TextBlock status, string text, bool error = false)
    {
        status.Text = text;
        status.Foreground = new SolidColorBrush(error
            ? Color.Parse("#C0392B")
            : ModTheme.ColorResource("QaMutedBrush", "#5F6B7A"));
        status.IsVisible = true;
    }

    private async Task LaunchGameFromPowerAsync()
    {
        if (string.IsNullOrWhiteSpace(_versionId)) return;
        if (ModServices.Shared.Game.IsRunning)
        {
            if (_overviewStatus is not null) SetOverviewStatus(_overviewStatus, "游戏已经在运行了。");
            else QaMessageBox.Show("提示", "游戏已经在运行了。", QaMessageBox.AccentBlue, "确定");
            return;
        }
        if (_overviewStatus is not null) SetOverviewStatus(_overviewStatus, "正在启动游戏…");
        var error = await ModLaunch.Shared.LaunchAsync(_versionId);
        if (error is null)
        {
            if (_overviewStatus is not null) SetOverviewStatus(_overviewStatus, "已开始启动游戏。");
        }
        else
        {
            QaMessageBox.Show("启动失败", error, QaMessageBox.AccentRed, "确定");
        }
    }

    private async Task ExportLaunchScriptAsync(TextBlock status)
    {
        try
        {
            var isWin = OperatingSystem.IsWindows();
            var exe = Environment.ProcessPath ?? "";
            if (string.IsNullOrWhiteSpace(exe))
            {
                SetOverviewStatus(status, "无法确定启动器可执行文件路径。", true);
                return;
            }
            var top = TopLevel.GetTopLevel(this);
            if (top is null) return;
            var suggested = $"启动-{SafeFileName(InstanceTitle())}" + (isWin ? ".bat" : ".command");
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出启动脚本",
                SuggestedFileName = suggested,
                DefaultExtension = isWin ? "bat" : "command",
                FileTypeChoices = new[]
                {
                    isWin
                        ? new FilePickerFileType("批处理脚本") { Patterns = new[] { "*.bat" } }
                        : new FilePickerFileType("启动脚本") { Patterns = new[] { "*.command", "*.sh" } },
                },
            });
            var target = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(target)) return;

            string script;
            if (isWin)
            {
                script = $"@echo off\r\ncd /d \"{GameDir()}\"\r\n\"{exe}\" --launch \"{_versionId}\"\r\n";
            }
            else
            {
                script = $"#!/bin/sh\ncd \"{GameDir()}\" || exit 1\n\"{exe}\" --launch \"{_versionId}\"\n";
            }
            await File.WriteAllTextAsync(target, script, new UTF8Encoding(false));
            if (!isWin)
            {
                try
                {
                    File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                        UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                catch
                {
                    // 改不了权限也能用 sh 手动跑
                }
            }
            SetOverviewStatus(status, $"启动脚本已导出：{target}");
        }
        catch (Exception ex)
        {
            SetOverviewStatus(status, $"导出启动脚本失败：{ex.Message}", true);
        }
    }

    private static string SafeFileName(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return cleaned.Length == 0 ? "instance" : cleaned;
    }

    private async Task TestGameAsync(TextBlock status)
    {
        if (ModServices.Shared.Game.IsRunning)
        {
            SetOverviewStatus(status, "游戏已经在运行了。");
            return;
        }
        SetOverviewStatus(status, "正在启动游戏…");
        var error = await ModLaunch.Shared.LaunchAsync(_versionId);
        if (error is null) SetOverviewStatus(status, "已开始启动游戏，日志可在 .qingyao/logs 查看。");
        else SetOverviewStatus(status, error, true);
    }

    private void CompleteFiles(TextBlock status)
    {
        try
        {
            var dir = InstanceDir();
            Directory.CreateDirectory(dir);
            var created = 0;
            foreach (var folder in ModInstance.GameFolders)
            {
                var path = System.IO.Path.Combine(dir, folder);
                if (Directory.Exists(path)) continue;
                Directory.CreateDirectory(path);
                created++;
            }
            ModInstance.EnsureSeeded(_config, _versionId);
            var jsonPath = System.IO.Path.Combine(GameDir(), "versions", _versionId, _versionId + ".json");
            var jar = ModVersion.ResolveClientJar(GameDir(), _versionId)
                      ?? ModVersion.ResolveClientJar(GameDir(), ModInstance.MinecraftVersion(_config, _versionId));
            var missing = new List<string>();
            if (!File.Exists(jsonPath)) missing.Add("版本 json");
            if (jar is null) missing.Add("客户端 jar");
            if (missing.Count > 0)
            {
                SetOverviewStatus(status,
                    $"已补全目录（新建 {created} 个文件夹），但缺少{string.Join("、", missing)}，可点「修补核心」。", true);
            }
            else if (created > 0)
            {
                SetOverviewStatus(status, $"已补全实例文件：新建了 {created} 个文件夹。");
            }
            else
            {
                SetOverviewStatus(status, "实例文件已经完整，无需补全。");
            }
        }
        catch (Exception ex)
        {
            SetOverviewStatus(status, $"补全文件失败：{ex.Message}", true);
        }
    }

    private void ResetInstanceSettings(TextBlock status)
    {
        try
        {
            if (_config.Root["version_profiles"] is JsonObject profiles &&
                profiles[ProfilePath()] is JsonObject obj)
            {
                foreach (var key in new[]
                         {
                             "memory_mb", "java_path", "jvm_arguments", "initial_memory_mb",
                             "server", "window_title",
                         })
                    obj.Remove(key);
                _config.Save();
            }
            var resolved = ModLaunchSettings.Resolve(_config, _versionId);
            SetOverviewStatus(status, $"已重置为默认设置（内存 {resolved.MemoryMb} MB，Java 自动检测）。");
        }
        catch (Exception ex)
        {
            SetOverviewStatus(status, $"重置失败：{ex.Message}", true);
        }
    }

    private void ConfirmDeleteInstance()
    {
        QaMessageBox.Show("删除实例",
            $"确定删除实例 {InstanceTitle()}？\n将删除 versions/{_versionId} 目录以及该实例的配置，删除后无法恢复。",
            QaMessageBox.AccentRed, "删除", DeleteInstance);
    }

    private void DeleteInstance()
    {
        try
        {
            var dir = ProfilePath();
            var root = System.IO.Path.GetFullPath(GameDir());
            if (Directory.Exists(dir) && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(dir, true);

            if (_config.Root["version_profiles"] is JsonObject profiles) profiles.Remove(ProfilePath());
            if (_config.Root["launch_counts"] is JsonObject counts) counts.Remove(_versionId);
            if (_config.SelectedVersion == _versionId) _config.SelectedVersion = "";
            _config.Save();
            Finish(true);
        }
        catch (Exception ex)
        {
            QaMessageBox.Show("删除失败", ex.Message, QaMessageBox.AccentRed, "确定");
        }
    }

    private async Task RepairCoreAsync(TextBlock status)
    {
        try
        {
            var mcVersion = ModInstance.MinecraftVersion(_config, _versionId);
            var jar = ModVersion.ResolveClientJar(GameDir(), _versionId)
                      ?? (string.IsNullOrWhiteSpace(mcVersion) ? null : ModVersion.ResolveClientJar(GameDir(), mcVersion));
            if (jar is not null)
            {
                SetOverviewStatus(status, "核心文件完整，无需修补。");
                return;
            }
            var baseVersion = string.IsNullOrWhiteSpace(mcVersion) ? _versionId : mcVersion;
            SetOverviewStatus(status, $"缺少客户端 jar，正在修补 {baseVersion}…");
            await ModServices.Shared.Installer.InstallAsync(baseVersion, GameDir(), null, CancellationToken.None);
            var repaired = ModVersion.ResolveClientJar(GameDir(), baseVersion);
            SetOverviewStatus(status, repaired is not null
                ? $"核心修补完成：已补齐 {baseVersion} 的核心文件。"
                : $"修补完成，但仍未找到 {baseVersion} 的客户端 jar，请到下载页重新安装该版本。", repaired is null);
        }
        catch (Exception ex)
        {
            SetOverviewStatus(status, $"修补核心失败：{ex.Message}", true);
        }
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
            if (reader.ReadByte() != 10) return result;   // root 必须是 compound
            ReadString(reader);                            // root name
            ReadRoot(reader, result);
        }
        catch
        {
            // 文件损坏就当作空列表
        }
        return result;
    }

    /// <summary>根层遍历：只关心名为 servers 的 compound 列表，其余整段跳过。</summary>
    private static void ReadRoot(BinaryReader reader, List<(string, string)> servers)
    {
        while (true)
        {
            var type = reader.ReadByte();
            if (type == 0) return;
            var name = ReadString(reader);
            if (type == 9)
            {
                var itemType = reader.ReadByte();
                var count = reader.ReadInt32();
                if (itemType == 10 && name == "servers")
                {
                    for (var i = 0; i < count; i++)
                    {
                        var fields = ReadFields(reader);
                        var serverName = fields.TryGetValue("name", out var n) ? n : "";
                        var ip = fields.TryGetValue("ip", out var addr) ? addr : "";
                        if (!string.IsNullOrWhiteSpace(ip)) servers.Add((serverName, ip));
                    }
                }
                else
                {
                    for (var i = 0; i < count; i++) Skip(reader, itemType);
                }
            }
            else
            {
                Skip(reader, type);
            }
        }
    }

    /// <summary>读一个 compound 的标量字段，嵌套结构直接跳过。</summary>
    private static Dictionary<string, string> ReadFields(BinaryReader reader)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        while (true)
        {
            var type = reader.ReadByte();
            if (type == 0) return fields;
            var name = ReadString(reader);
            if (type == 8) fields[name] = ReadString(reader);
            else Skip(reader, type);
        }
    }

    private static void Skip(BinaryReader reader, byte type)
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
                {
                    var len = reader.ReadInt32();
                    if (len > 0) reader.ReadBytes(len);
                    break;
                }
            case 8: ReadString(reader); break;
            case 9:
                {
                    var itemType = reader.ReadByte();
                    var count = reader.ReadInt32();
                    for (var i = 0; i < count; i++) Skip(reader, itemType);
                    break;
                }
            case 10: SkipCompound(reader); break;
            case 11:
                {
                    var len = reader.ReadInt32();
                    if (len > 0) reader.ReadBytes(len * 4);
                    break;
                }
            case 12:
                {
                    var len = reader.ReadInt32();
                    if (len > 0) reader.ReadBytes(len * 8);
                    break;
                }
            default: break;
        }
    }

    private static void SkipCompound(BinaryReader reader)
    {
        while (true)
        {
            var type = reader.ReadByte();
            if (type == 0) return;
            ReadString(reader);
            Skip(reader, type);
        }
    }

    private static string ReadString(BinaryReader reader)
    {
        // NBT 的字符串长度是 big-endian 的 unsigned short，BinaryReader 默认小端，这里手动拼
        var hi = reader.ReadByte();
        var lo = reader.ReadByte();
        var length = (hi << 8) | lo;
        if (length == 0) return "";
        var bytes = reader.ReadBytes(length);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }
}
