using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
namespace Qingyao;

/// <summary>
/// 下载页：照 PCL 下载页的结构——左侧分类栏（Minecraft 在社区资源上方，下面是各分类，最后是安装包），
/// 右侧「最新版本」卡 + 各分类折叠组，组里是带图标和日期的版本行。
/// 目前真实接上的是「Minecraft」（Mojang 官方清单）和「社区资源 / 模组」（本机 mods 管理），
/// 其余分类只出占位说明，不假装能下。
/// </summary>
public partial class PageDownloadVersion : UserControl, IRefreshablePage
{
    private readonly ModServices _services = ModServices.Shared;
    private List<ManifestVersion> _all = new();
    private readonly List<LocalVersion> _installed = new();
    private readonly HashSet<string> _installedIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy;

    private ManifestVersion? _selected;
    private LocalVersion? _selectedLocal;
    private string _section = "minecraft";

    private readonly Dictionary<string, NavigationItem> _navs = new();
    private readonly List<VersionGroup> _groups = new();
    private StackPanel? _latestHost;
    private TextBlock? _localStatus;
    private VersionGroup? _localGroup;

    /// <summary>一次先铺这么多行，剩下的用「显示全部」展开，避免 800 多行一口气怼进视觉树。</summary>
    private const int RowsPerChunk = 100;

    public PageDownloadVersion()
    {
        AvaloniaXamlLoader.Load(this);

        var detail = this.FindControl<PageDownloadDetail>("DetailHost")!;
        detail.BackRequested += HideDetail;
        detail.Installed += RefreshInstalled;

        BuildSideNav();
        BuildGroups();
        SelectSection("minecraft");
        _ = LoadManifestAsync();
    }

    /// <summary>从别的地方（实例设置的模组右键）跳进来，直接落在某个社区项目的详情上。</summary>
    public void OpenCommunityProject(string section, string projectId)
    {
        SelectSection(section);
        var host = this.FindControl<PageDownloadCommunity>("CommunityHost")!;
        host.Configure(section);
        _ = host.OpenProjectFromElsewhereAsync(projectId);
    }

    public void OnShown()
    {
        HideDetail();
        if (_section is "mods" or "modpack" or "datapack" or "resourcepack" or "shader")
            this.FindControl<PageDownloadCommunity>("CommunityHost")?.Configure(_section);
        else
            RefreshInstalled();
        if (_all.Count == 0 && !_busy) _ = LoadManifestAsync();
    }

    /// <summary>构造期控件尚未挂到树上，this.FindResource 拿不到 Application 资源，统一走这里。</summary>
    private static object? Res(string key)
    {
        if (Application.Current is { } app && app.Resources.TryGetResource(key, null, out var value))
            return value;
        return null;
    }

    // ───────────────────────── 左栏 ─────────────────────────

    private sealed class NavigationItem
    {
        public required string Key;
        public required Border Indicator;
        public required TextBlock Label;
    }

    private static readonly (string Key, string Label, string Icon)[] CommunityItems =
    {
        ("mods", "模组", "M8 2l6 6-6 6-6-6z"),
        ("modpack", "整合包", "M2 5l6-3 6 3v6l-6 3-6-3zM2 5l6 3 6-3M8 8v9"),
        ("datapack", "数据包", "M3 4c0-1.1 2.2-2 5-2s5 .9 5 2v8c0 1.1-2.2 2-5 2s-5-.9-5-2zM3 4v8M13 4v8M3 8c0 1.1 2.2 2 5 2s5-.9 5-2"),
        ("resourcepack", "资源包", "M2 5h12M2 8h12M2 11h12"),
        ("shader", "光影包", "M8 5.6a2.4 2.4 0 1 0 0 4.8 2.4 2.4 0 0 0 0-4.8zM8 1v2M8 13v2M1 8h2M13 8h2M3.2 3.2l1.4 1.4M11.4 11.4l1.4 1.4M12.8 3.2l-1.4 1.4M4.6 11.4l-1.4 1.4"),
        ("world", "世界", "M8 1a7 7 0 1 0 0 14A7 7 0 0 0 8 1zM1 8h14M8 1c2.4 2.2 2.4 11.8 0 14"),
        ("favorite", "收藏夹", "M8 13.4C3.2 10.2 2 7.9 2 6.1A3.2 3.2 0 0 1 8 4.9 3.2 3.2 0 0 1 14 6.1c0 1.8-1.2 4.1-6 7.3z"),
    };

    /// <summary>侧栏顶部单独一条：Minecraft 本体（PCL 里它挂在「社区资源」上方）。</summary>
    private static readonly (string Key, string Label, string Icon) MinecraftItem =
        ("minecraft", "Minecraft", "M8 1.6l6 3.4v6l-6 3.4-6-3.4v-6zM2 5l6 3.4L14 5M8 8.4v6");

    private static readonly (string Key, string Label, string Icon)[] InstallerItems =
    {
        ("optifine", "OptiFine", "M8 1a7 7 0 1 0 0 14A7 7 0 0 0 8 1zM8 6a2 2 0 1 0 0 4 2 2 0 0 0 0-4z"),
        ("forge", "Forge", "M3 12.4l6.2-6.2 2.2 2.2-6.2 6.2zM9 5.4l2-2 2.2 2.2-2 2zM2.6 9.4l2.6 2.6"),
        ("neoforge", "NeoForge", "M2 2h12v12H2zM8 5v6M5 8h6"),
    };

    private void BuildSideNav()
    {
        var host = this.FindControl<StackPanel>("SideNav")!;

        // Minecraft 本体放在最上面，社区资源各分类跟在它下面（和 PCL 下载页一致）
        host.Children.Add(MakeNavButton(MinecraftItem.Key, MinecraftItem.Label, MinecraftItem.Icon, emphasis: true));
        host.Children.Add(new TextBlock { Text = "社区资源", Classes = { "dim" }, Margin = new Thickness(9, 12, 0, 4) });
        foreach (var item in CommunityItems) host.Children.Add(MakeNavButton(item.Key, item.Label, item.Icon));
        host.Children.Add(new TextBlock { Text = "安装包", Classes = { "dim" }, Margin = new Thickness(9, 14, 0, 4) });
        foreach (var item in InstallerItems) host.Children.Add(MakeNavButton(item.Key, item.Label, item.Icon));
    }

    private Button MakeNavButton(string key, string label, string icon, bool emphasis = false)
    {
        var indicator = new Border
        {
            Width = 3,
            Height = emphasis ? 18 : 16,
            CornerRadius = new CornerRadius(1.5),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = new TextBlock
        {
            Text = label,
            FontSize = emphasis ? 14 : 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res("QaTextDimBrush") as IBrush,
        };
        var iconShape = new Path
        {
            Data = Geometry.Parse(icon),
            Width = emphasis ? 18 : 16,
            Height = emphasis ? 18 : 16,
            Stretch = Stretch.Uniform,
            Stroke = Res("QaMutedBrush") as IBrush,
            StrokeThickness = 1.2,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
        };
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("14,Auto,*"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(iconShape, 1);
        Grid.SetColumn(text, 2);
        content.Children.Add(indicator);
        content.Children.Add(iconShape);
        content.Children.Add(text);

        var button = new Button
        {
            Content = content,
            Theme = Res("QaGhostButton") as ControlTheme,
            Height = emphasis ? 38 : 32,
            Padding = new Thickness(6, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, emphasis ? 2 : 1, 0, emphasis ? 4 : 1),
            CornerRadius = new CornerRadius(7),
        };
        button.Click += (_, _) => SelectSection(key);
        _navs[key] = new NavigationItem { Key = key, Indicator = indicator, Label = text };
        return button;
    }

    private void SelectSection(string key)
    {
        _section = key;
        foreach (var (k, nav) in _navs)
        {
            var active = k == key;
            nav.Indicator.Background = active
                ? Res("QaAccentBrush") as IBrush ?? Brushes.Black
                : Brushes.Transparent;
            nav.Label.Foreground = (active ? Res("QaTextBrush") : Res("QaTextDimBrush")) as IBrush;
            nav.Label.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
        }

        var minecraft = key is "minecraft";
        var community = key is "mods" or "modpack" or "datapack" or "resourcepack" or "shader" or "world";
        this.FindControl<Grid>("MinecraftPane")!.IsVisible = minecraft;
        var communityHost = this.FindControl<PageDownloadCommunity>("CommunityHost")!;
        communityHost.IsVisible = community;
        if (community) communityHost.Configure(key);

        var empty = this.FindControl<Border>("EmptyPane")!;
        empty.IsVisible = !minecraft && !community;
        if (empty.IsVisible)
        {
            var (title, hint) = key switch
            {
                "favorite" => ("收藏夹", "还没做过收藏功能，这里先空着。"),
                "optifine" => ("OptiFine 安装", "还没接 OptiFine 的版本源，暂时只能走 Minecraft 原版安装。"),
                "forge" => ("Forge 安装", "还没接 Forge 的版本源，暂时只能走 Minecraft 原版安装。"),
                "neoforge" => ("NeoForge 安装", "还没接 NeoForge 的版本源，暂时只能走 Minecraft 原版安装。"),
                _ => ("", ""),
            };
            this.FindControl<TextBlock>("EmptyTitle")!.Text = title;
            this.FindControl<TextBlock>("EmptyHint")!.Text = hint;
        }

        if (minecraft) RefreshInstalled();
    }

    // ───────────────────────── 右侧折叠组 ─────────────────────────

    private sealed class VersionGroup
    {
        public required string Key;
        public required TextBlock Title;
        public required TextBlock Count;
        public required Path Chevron;
        public required StackPanel Body;
        public required Border BodyHost;
        public bool Expanded;
        public bool ShowAll;
        public Func<IEnumerable<ManifestVersion>> Source = () => Enumerable.Empty<ManifestVersion>();
        public Action? CustomRender;
        public string EmptyHint = "这一类还没有版本。";
    }

    private Border MakeGroupShell(VersionGroup group)
    {
        var title = new TextBlock { FontSize = 13.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var count = new TextBlock { Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 1, 0, 0) };
        var chevron = new Path
        {
            Data = Geometry.Parse("M6 4l4 4-4 4"),
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            Stroke = Res("QaMutedBrush") as IBrush,
            StrokeThickness = 1.4,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var headGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(count, 1);
        Grid.SetColumn(chevron, 3);
        headGrid.Children.Add(title);
        headGrid.Children.Add(count);
        headGrid.Children.Add(chevron);

        var header = new Button
        {
            Content = headGrid,
            Theme = Res("QaGhostButton") as ControlTheme,
            Height = 46,
            Padding = new Thickness(14, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(10),
        };

        var body = new StackPanel { Spacing = 2 };
        var bodyHost = new Border
        {
            Child = body,
            IsVisible = false,
            Padding = new Thickness(10, 0, 10, 10),
        };

        group.Title = title;
        group.Count = count;
        group.Chevron = chevron;
        group.Body = body;
        group.BodyHost = bodyHost;

        header.Click += (_, _) => ToggleGroup(group);
        return new Border
        {
            Classes = { "card" },
            Padding = new Thickness(0),
            Child = new StackPanel { Children = { header, bodyHost } },
        };
    }

    private void ToggleGroup(VersionGroup group)
    {
        group.Expanded = !group.Expanded;
        group.BodyHost.IsVisible = group.Expanded;
        group.Chevron.Data = Geometry.Parse(group.Expanded ? "M4 6l4 4 4-4" : "M6 4l4 4-4 4");
        if (!group.Expanded) return;
        if (group.CustomRender != null) group.CustomRender();
        else RenderGroup(group);
    }

    private void BuildGroups()
    {
        var host = this.FindControl<StackPanel>("GroupsHost")!;

        // 最新版本卡：最新正式版 + 最新预览版两行
        var latestHost = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 0, 0) };
        _latestHost = latestHost;
        host.Children.Add(new Border
        {
            Classes = { "card" },
            Padding = new Thickness(14, 12, 14, 12),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "最新版本", Classes = { "h2" }, Margin = new Thickness(4, 4, 0, 2) },
                    latestHost,
                },
            },
        });

        AddGroup(host, "release", "正式版", () => _all.Where(v => v.Type == "release"));
        AddGroup(host, "snapshot", "预览版", () => _all.Where(v => v.Type == "snapshot" && !IsFunny(v)));
        AddGroup(host, "old", "远古版", () => _all.Where(v => v.Type is "old_beta" or "old_alpha"));
        AddGroup(host, "funny", "愚人节版", () => _all.Where(IsFunny));

        // 本机已安装（保功能：设为当前版本 / 启动）
        var local = new VersionGroup
        {
            Key = "local", Title = null!, Count = null!, Chevron = null!, Body = null!, BodyHost = null!,
            CustomRender = RenderLocal,
        };
        var shell = MakeGroupShell(local);
        local.Title.Text = "本机已安装";

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(4, 6, 0, 2),
        };
        var selectButton = new Button { Content = "设为当前版本", Theme = Res("QaButton") as ControlTheme, Height = 32, FontSize = 12.5 };
        var launchButton = new Button { Content = "启动这个版本", Theme = Res("QaButton") as ControlTheme, Height = 32, FontSize = 12.5 };
        selectButton.Click += (_, _) => SelectInstalled();
        launchButton.Click += async (_, _) => await LaunchInstalledAsync();
        actions.Children.Add(selectButton);
        actions.Children.Add(launchButton);
        _localStatus = new TextBlock { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 2, 0, 2) };

        local.BodyHost.Child = null;               // 摘掉 shell 里的空 StackPanel，换成带操作按钮的版本
        var localBody = new StackPanel { Spacing = 2 };
        local.Body = localBody;
        local.BodyHost.Child = new StackPanel { Children = { localBody, actions, _localStatus } };

        host.Children.Add(shell);
        _localGroup = local;
    }

    private void AddGroup(StackPanel host, string key, string title, Func<IEnumerable<ManifestVersion>> source)
    {
        var group = new VersionGroup
        {
            Key = key, Title = null!, Count = null!, Chevron = null!, Body = null!, BodyHost = null!,
            Source = source,
        };
        host.Children.Add(MakeGroupShell(group));
        group.Title.Text = title;
        _groups.Add(group);
    }

    private static bool IsFunny(ManifestVersion v)
    {
        string[] names =
        {
            "15w14a", "3D Shareware", "20w14infinite", "22w13oneblockatatime",
            "23w13a_or_b", "24w14potato", "25w14craftmine", "26w14a", "1.RV-Pre1", "love-and-hoes",
        };
        return names.Any(n => v.Id.Contains(n, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>愚人节版本的一行说明（PCL 的写法：「年份 | 一句话介绍」）。</summary>
    private static string? FunnyBlurb(string id)
    {
        var n = id.ToLowerInvariant();
        if (n.Contains("26w14a")) return "2026 | 为什么需要物品栏？让方块们跟着你走吧！";
        if (n.Contains("25w14craftmine")) return "2025 | 你可以合成任何东西——包括合成你的世界！";
        if (n.Contains("24w14potato")) return "2024 | 毒马铃薯一直都被大家忽视和低估，于是我们超级加强了它！";
        if (n.Contains("23w13a")) return "2023 | 这一次，游戏规则由全体玩家投票决定！";
        if (n.Contains("22w13oneblockatatime")) return "2022 | 整座世界只剩一个方块，而你就是那个方块。";
        if (n.Contains("20w14infinite")) return "2020 | 无限个维度，每一个都是随机生成的新世界。";
        if (n.Contains("3d shareware")) return "2019 | 3D 版 Minecraft，请打开命令行启动！";
        if (n.Contains("1.rv-pre1")) return "2016 | 时尚科技，把潮流穿在身上。";
        if (n.Contains("15w14a")) return "2015 | 爱与拥抱，Minecraft 变成了一款温馨的恋爱模拟。";
        if (n.Contains("love-and-hoes")) return "2014 | 爱与锄头，一场关于农业与浪漫的实验。";
        return null;
    }

    // ───────────────────────── 版本行 ─────────────────────────

    private Button MakeVersionRow(ManifestVersion version)
    {
        var iconName = IsFunny(version) ? "block_gold" : ModIcons.BlockSmallFor(version.Type);
        var icon = ModIcons.Make(iconName, 32, crisp: true);

        var id = new TextBlock { FontSize = 13.5 };
        id.Inlines!.Add(new Avalonia.Controls.Documents.Run(version.Id));
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 1, 0, 0) };
        if (_installedIds.Contains(version.Id))
            meta.Children.Add(new TextBlock { Text = "已安装", Classes = { "dim" }, Foreground = Res("QaOkBrush") as IBrush });
        // 愚人节版：第二行换成「年份 | 一句话说明」，跟 PCL 一样
        var blurb = IsFunny(version) ? FunnyBlurb(version.Id) : null;
        meta.Children.Add(new TextBlock { Text = blurb ?? FormatTime(version.ReleaseTime), Classes = { "dim" } });

        var texts = new StackPanel
        {
            Margin = new Thickness(12, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { id, meta },
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(texts, 1);
        grid.Children.Add(icon);
        grid.Children.Add(texts);

        var row = new Button
        {
            Content = grid,
            Theme = Res("QaGhostButton") as ControlTheme,
            Height = 54,
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = version.Id == _selected?.Id ? Res("QaSurface2Brush") as IBrush : Brushes.Transparent,
        };
        row.Click += (_, _) => SelectVersion(version);
        return row;
    }

    private Button MakeLocalRow(LocalVersion version)
    {
        var icon = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Background = Res("QaSurface2Brush") as IBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Path
            {
                Data = Geometry.Parse("M8 1.6l6 3.4v6l-6 3.4-6-3.4v-6zM2 5l6 3.4L14 5M8 8.4v6"),
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                Stroke = Res("QaTextDimBrush") as IBrush,
                StrokeThickness = 1.1,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
            },
        };
        var idText = new TextBlock { Text = version.Id, FontSize = 13.5 };
        var meta = new TextBlock { Text = version.Note, Classes = { "dim" }, Margin = new Thickness(0, 1, 0, 0) };
        var texts = new StackPanel
        {
            Margin = new Thickness(12, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { idText, meta },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(texts, 1);
        grid.Children.Add(icon);
        grid.Children.Add(texts);

        var selected = version.Id == _selectedLocal?.Id;
        var row = new Button
        {
            Content = grid,
            Theme = Res("QaGhostButton") as ControlTheme,
            Height = 54,
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = selected ? Res("QaSurface2Brush") as IBrush : Brushes.Transparent,
        };
        row.Click += (_, _) =>
        {
            _selectedLocal = version;
            RenderLocal();
            SetStatus($"已选中本机版本 {version.Id}，可设为当前版本或直接启动。");
        };
        return row;
    }

    private static string FormatTime(string releaseTime) =>
        DateTime.TryParse(releaseTime, out var t) ? t.ToLocalTime().ToString("yyyy/M/d HH:mm") : releaseTime;

    private void SelectVersion(ManifestVersion version) => ShowDetail(version);

    /// <summary>点版本行：列表让位给详情页。</summary>
    private void ShowDetail(ManifestVersion version)
    {
        _selected = version;
        var detail = this.FindControl<PageDownloadDetail>("DetailHost")!;
        this.FindControl<ScrollViewer>("ListScroll")!.IsVisible = false;
        detail.IsVisible = true;
        detail.Show(version);
    }

    private void HideDetail()
    {
        var detail = this.FindControl<PageDownloadDetail>("DetailHost")!;
        if (detail.IsVisible) detail.IsVisible = false;
        this.FindControl<ScrollViewer>("ListScroll")!.IsVisible = true;
    }

    // ───────────────────────── 列表渲染 ─────────────────────────

    private void RenderGroup(VersionGroup group)
    {
        group.Body.Children.Clear();
        var items = group.Source().ToList();
        group.Count.Text = $"({items.Count})";
        if (items.Count == 0)
        {
            group.Body.Children.Add(new TextBlock
            {
                Text = group.EmptyHint,
                Classes = { "dim" },
                Margin = new Thickness(10, 6, 0, 8),
            });
            return;
        }

        foreach (var version in items.Take(group.ShowAll ? int.MaxValue : RowsPerChunk))
            group.Body.Children.Add(MakeVersionRow(version));

        if (!group.ShowAll && items.Count > RowsPerChunk)
        {
            var more = new Button
            {
                Content = $"显示全部 {items.Count} 个",
                Theme = Res("QaButton") as ControlTheme,
                Height = 32,
                FontSize = 12.5,
                Margin = new Thickness(8, 6, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            more.Click += (_, _) =>
            {
                group.ShowAll = true;
                RenderGroup(group);
            };
            group.Body.Children.Add(more);
        }
    }

    private void RenderLatest()
    {
        if (_latestHost is null) return;
        _latestHost.Children.Clear();
        foreach (var version in _latest)
            _latestHost.Children.Add(MakeVersionRow(version));
    }

    private void RenderLocal()
    {
        if (_localGroup is null) return;
        _localGroup.Body.Children.Clear();
        _localGroup.Count.Text = $"({_installed.Count})";
        if (_installed.Count == 0)
        {
            _localGroup.Body.Children.Add(new TextBlock
            {
                Text = "本机还没有装任何版本。",
                Classes = { "dim" },
                Margin = new Thickness(10, 6, 0, 8),
            });
            return;
        }
        foreach (var version in _installed)
            _localGroup.Body.Children.Add(MakeLocalRow(version));
    }

    // ───────────────────────── 数据 ─────────────────────────

    private readonly List<ManifestVersion> _latest = new();

    private async Task LoadManifestAsync(bool force = false)
    {
        if (_busy) return;
        _busy = true;
        SetStatus("正在获取官方版本清单…");
        try
        {
            var (versions, latestRelease, _) = await _services.Repository.GetManifestAsync(force);
            _all = versions;

            _latest.Clear();
            var release = _all.FirstOrDefault(v => v.Id == latestRelease)
                          ?? _all.FirstOrDefault(v => v.Type == "release");
            if (release != null) _latest.Add(release);
            var snapshot = _all.FirstOrDefault(v => v.Type == "snapshot" && !IsFunny(v));
            if (snapshot != null) _latest.Add(snapshot);

            RenderLatest();
            foreach (var group in _groups)
                if (group.Expanded) RenderGroup(group);
            foreach (var group in _groups)
                group.Count.Text = $"({group.Source().Count()})";

            SetStatus($"清单已更新：共 {_all.Count} 个版本，最新正式版 {release?.Id}。");
        }
        catch (Exception ex)
        {
            SetStatus($"获取版本清单失败：{ex.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    private void RefreshInstalled()
    {
        _installed.Clear();
        _installed.AddRange(_services.Repository.GetLocalVersions(_services.Config.GameRoot));
        _installedIds.Clear();
        foreach (var version in _installed) _installedIds.Add(version.Id);

        var current = _services.Config.SelectedVersion;
        _selectedLocal = _installed.FirstOrDefault(v => v.Id == current) ?? _selectedLocal;

        RenderLocal();
        RenderLatest();
        foreach (var group in _groups)
            if (group.Expanded) RenderGroup(group);
    }

    private void SelectInstalled()
    {
        if (_selectedLocal is null)
        {
            SetStatus("先在「本机已安装」里点一个版本。");
            return;
        }
        _services.Config.SelectedVersion = _selectedLocal.Id;
        _services.Config.Save();
        ModInstance.EnsureCurrent(_services.Config);
        SetStatus($"当前版本已设为 {_selectedLocal.Id}。");
    }

    private async Task LaunchInstalledAsync()
    {
        if (_selectedLocal is null)
        {
            SetStatus("先在「本机已安装」里点一个版本。");
            return;
        }
        _services.Config.SelectedVersion = _selectedLocal.Id;
        _services.Config.Save();
        ModInstance.EnsureCurrent(_services.Config);
        SetStatus($"正在启动 {_selectedLocal.Id}…");
        var error = await ModLaunch.Shared.LaunchAsync(_selectedLocal.Id);
        SetStatus(error ?? $"{_selectedLocal.Id} 已启动。");
    }

    private void SetStatus(string text)
    {
        if (_localStatus is null) return;
        Dispatcher.UIThread.Post(() => _localStatus.Text = text);
    }
}
