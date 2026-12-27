using System;
using System.Collections.Generic;
using System.IO;
using IOPath = System.IO.Path;
using Path = Avalonia.Controls.Shapes.Path;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
namespace Qingyao;

/// <summary>
/// 单个版本的详情页：下载源 + 模组加载器（不安装 / Forge / NeoForge / Fabric / OptiFine）。
/// 加载器版本都是现拉的：Forge 走 maven-metadata，Fabric 走 meta.fabricmc.net，
/// Fabric API 走 Modrinth；取不到就照实写「暂无可用匹配版本」。
/// </summary>
public partial class PageDownloadDetail : UserControl
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly ModServices _services = ModServices.Shared;

    public event Action? BackRequested;
    public event Action? Installed;

    private ManifestVersion? _version;
    private readonly List<LoaderRow> _rows = new();
    private LoaderRow? _selected;
    private bool _busy;
    private bool _nameTouched;          // 用户自己改过实例名，之后就不再自动命名
    private bool _suppressNameEvent;
    private string _lastAutoName = "";  // 上一次自动给出的名字，用来判断名字框是不是还"没被改过"

    public PageDownloadDetail()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Button>("BackButton")!.Click += (_, _) => BackRequested?.Invoke();
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => BackRequested?.Invoke();
        this.FindControl<Button>("ConfirmButton")!.Click += async (_, _) => await ConfirmAsync();
        var heroId = this.FindControl<TextBlock>("HeroId")!;
        heroId.PointerPressed += (_, _) => BeginEditName();

        var nameBox = this.FindControl<TextBox>("NameBox")!;
        nameBox.TextChanged += (_, _) =>
        {
            if (_suppressNameEvent) return;
            if ((nameBox.Text ?? "").Trim() != _lastAutoName) _nameTouched = true;
            RefreshNameState();
        };
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { EndEditName(true); e.Handled = true; }
            else if (e.Key == Avalonia.Input.Key.Escape) { EndEditName(false); e.Handled = true; }
        };
        nameBox.LostFocus += (_, _) =>
        {
            if (nameBox.IsVisible) EndEditName(true);
        };
        BuildSourceRows();
    }

    private static object? Res(string key)
    {
        if (Application.Current is { } app && app.Resources.TryGetResource(key, null, out var value))
            return value;
        return null;
    }

    // ───────────────────────── 对外入口 ─────────────────────────

    public async void Show(ManifestVersion version)
    {
        _version = version;
        _selected = null;
        _rows.Clear();
        IsBusy = false;

        this.FindControl<TextBlock>("HeroId")!.Text = version.Id;
        this.FindControl<TextBlock>("HeroId")!.IsVisible = true;
        this.FindControl<TextBox>("NameBox")!.IsVisible = false;
        this.FindControl<TextBlock>("HeroType")!.Text = version.TypeLabel;
        _nameTouched = false;
        UpdateHeroIcon();
        SetStatus("默认安装纯净原版；选好加载器后点「确认下载」。");

        this.FindControl<ScrollViewer>("DetailScroll")!.Offset = new Vector(0, 0);
        PaintSources();
        var host = this.FindControl<StackPanel>("LoadersHost")!;
        host.Children.Clear();
        BuildRows(host);
        SelectRow(_rows[0], null);        // 默认选中「不安装（原版）」

        await LoadLoaderDataAsync(version.Id);
    }

    private bool IsBusy
    {
        get => _busy;
        set
        {
            _busy = value;
            RefreshNameState();
        }
    }

    // ───────────────────────── 下载源 ─────────────────────────

    private readonly List<(string Id, Border Shell, TextBlock Title, Border Dot, Border DotInner)>
        _sourceRows = new();

    /// <summary>下载源：官方直连 / BMCLAPI 国内镜像（PCL 同款），点一下即切换并写进配置。</summary>
    private void BuildSourceRows()
    {
        var host = this.FindControl<StackPanel>("SourceHost")!;
        host.Children.Clear();
        _sourceRows.Clear();

        foreach (var src in ModMirror.Sources)
        {
            var dotInner = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var dot = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1.4),
                BorderBrush = Res("QaLineStrongBrush") as IBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Child = dotInner,
            };
            var title = new TextBlock
            {
                Text = src.Title,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            var hint = new TextBlock
            {
                Text = src.Hint,
                Classes = { "dim" },
                VerticalAlignment = VerticalAlignment.Center,
            };

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(title, 1);
            Grid.SetColumn(hint, 2);
            grid.Children.Add(dot);
            grid.Children.Add(title);
            grid.Children.Add(hint);

            var shell = new Border
            {
                Child = grid,
                Padding = new Thickness(14, 13),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                BorderBrush = Res("QaLineBrush") as IBrush,
                Background = Res("QaSurfaceBrush") as IBrush,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            };
            var id = src.Id;
            shell.PointerPressed += (_, e) =>
            {
                PickSource(id);
                e.Handled = true;
            };

            host.Children.Add(shell);
            _sourceRows.Add((id, shell, title, dot, dotInner));
        }

        PaintSources();
    }

    private void PaintSources()
    {
        foreach (var row in _sourceRows)
        {
            var on = row.Id == ModMirror.Id;
            row.Shell.Background = (on ? Res("QaHoverBrush") : Res("QaSurfaceBrush")) as IBrush;
            row.Shell.BorderBrush = (on ? Res("QaLineStrongBrush") : Res("QaLineBrush")) as IBrush;
            row.Title.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            row.Dot.BorderBrush = (on ? Res("QaTextBrush") : Res("QaLineStrongBrush")) as IBrush;
            row.DotInner.Background = on ? Res("QaTextBrush") as IBrush : Brushes.Transparent;
        }
    }

    private void PickSource(string id)
    {
        if (ModMirror.Id == id)
        {
            PaintSources();
            return;
        }

        ModMirror.Set(id);
        PaintSources();
        SetStatus($"下载源已切到「{ModMirror.Title}」，后面下载的文件都走这个源。");
    }

    // ───────────────────────── 加载器行 ─────────────────────────

    /// <summary>展开区里的一行可选项（版本、Fabric API 或不安装）。</summary>
    private sealed class Choice
    {
        public required string Version;
        public bool Latest;
        public required Border Dot;
        public required Button Shell;
    }

    private sealed class LoaderRow
    {
        public required string Kind;
        public required string Title;
        public required string Subtitle;
        public string? SelectedVersion;
        public bool Selected;
        public bool Expanded;

        public required TextBlock BadgeText;
        public required Border BadgeChip;
        public required Path Check;
        public required Path Chevron;
        public required Border BodyHost;
        public required StackPanel Body;
        public Border Shell = null!;

        // 展开后的两段列表（各自带滚动条，版本多时在区域内上下滑动）
        public required TextBlock VersionTitle;
        public required ScrollViewer VersionScroll;
        public required StackPanel VersionList;
        public required Grid ApiTitleRow;
        public required ScrollViewer ApiScroll;
        public required StackPanel ApiList;

        public readonly List<Choice> Versions = new();
        /// <summary>标签 → 清单项（安装时要拿到 installerPath 之类的附加信息）。</summary>
        public readonly Dictionary<string, LoaderVersion> VersionMeta = new();
        public readonly List<Choice> ApiVersions = new();
        public Choice? ApiNone;
        public string ApiChoice = "";
        public bool HasApi;
    }


    private void BuildRows(StackPanel host)
    {
        AddLoaderRow(host, "none", "不安装（原版）", "纯净的 Minecraft，无任何模组加载器");
        AddLoaderRow(host, "forge", "Forge", "Forge 模组加载核心组件");
        AddLoaderRow(host, "neoforge", "NeoForge", "NeoForge 新一代模组加载核心组件");
        AddLoaderRow(host, "fabric", "Fabric", "轻量化 Fabric 高性能加载器");
        AddLoaderRow(host, "optifine", "OptiFine", "OptiFine 经典高清优化及光影扩展");
    }

    private void AddLoaderRow(StackPanel host, string kind, string title, string subtitle)
    {
        var badge = new TextBlock
        {
            Classes = { "dim" },
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var badgeChip = new Border
        {
            Child = badge,
            Background = Res("QaSurface2Brush") as IBrush ?? new SolidColorBrush(Color.Parse("#F2F2F2")),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 1, 0, 0),
            IsVisible = false,
        };
        var check = new Path
        {
            Data = Geometry.Parse("M3 8.4l3.2 3.2L13 4.6"),
            Width = 15,
            Height = 15,
            Stretch = Stretch.Uniform,
            Stroke = Res("QaTextBrush") as IBrush,
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            IsVisible = false,
        };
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
            IsVisible = kind != "none",
        };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }, badgeChip } };
        var texts = new StackPanel
        {
            Margin = new Thickness(12, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 1,
            Children = { titleRow, new TextBlock { Text = subtitle, Classes = { "dim" } } },
        };

        var iconBox = ModIcons.Make(ModIcons.LoaderFor(kind), 32, crisp: true);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(check, 2);
        Grid.SetColumn(chevron, 3);
        grid.Children.Add(iconBox);
        grid.Children.Add(texts);
        grid.Children.Add(check);
        grid.Children.Add(chevron);

        var header = new Button
        {
            Content = grid,
            Theme = Res("QaGhostButton") as ControlTheme,
            Height = 64,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };

        var body = new StackPanel { Spacing = 0 };

        var versionTitle = new TextBlock
        {
            Classes = { "dim" },
            Margin = new Thickness(2, 2, 0, 6),
            IsVisible = false,
        };
        var versionList = new StackPanel { Spacing = 1 };
        var versionScroll = new ScrollViewer
        {
            Content = versionList,
            MaxHeight = 168,
            IsVisible = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var apiTitle = new TextBlock
        {
            Text = "配置 Fabric API（可选依赖）",
            Classes = { "dim" },
            Margin = new Thickness(2, 12, 0, 6),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var apiAuto = new TextBlock
        {
            Text = "自动匹配",
            Classes = { "dim" },
            FontSize = 11.5,
            Margin = new Thickness(0, 12, 6, 6),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var apiTitleRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            IsVisible = false,
            Children = { apiTitle, apiAuto },
        };
        var apiList = new StackPanel { Spacing = 1 };
        var apiScroll = new ScrollViewer
        {
            Content = apiList,
            MaxHeight = 150,
            IsVisible = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        body.Children.Add(versionTitle);
        body.Children.Add(versionScroll);
        body.Children.Add(apiTitleRow);
        body.Children.Add(apiScroll);

        var bodyHost = new Border
        {
            Child = body,
            IsVisible = false,
            Padding = new Thickness(56, 0, 12, 10),
        };

        var row = new LoaderRow
        {
            Kind = kind,
            Title = title,
            Subtitle = subtitle,
            BadgeText = badge,
            BadgeChip = badgeChip,
            Check = check,
            Chevron = chevron,
            BodyHost = bodyHost,
            Body = body,
            VersionTitle = versionTitle,
            VersionScroll = versionScroll,
            VersionList = versionList,
            ApiTitleRow = apiTitleRow,
            ApiScroll = apiScroll,
            ApiList = apiList,
        };

        header.Click += (_, _) =>
        {
            if (kind == "none")
            {
                SelectRow(row, null);
                return;
            }
            row.Expanded = !row.Expanded;
            if (row.Expanded) CollapseOthers(row);   // 同一时间只展开一个加载器
            ApplyExpanded(row);
            if (row.Expanded && row.Versions.Count == 0 && row.ApiVersions.Count == 0)
            {
                // 加载器清单还没回来（或真的没有匹配版本）时给占位行
                FillPlaceholder(row);
            }
            // 没有可用版本的加载器只展开看说明，不抢选中态（勾和实例名都不动）
            if (row.Expanded && (row.Versions.Count > 0 || row.ApiVersions.Count > 0))
                SelectRow(row, row.SelectedVersion ?? row.Versions.Select(v => v.Version).FirstOrDefault());
        };

        var shell = new Border
        {
            Classes = { "card" },
            Padding = new Thickness(0),
            Child = new StackPanel { Children = { header, bodyHost } },
        };

        // 记录壳子，选中时要改边框
        row.Shell = shell;
        _rows.Add(row);
        host.Children.Add(shell);
    }

    /// <summary>把某一行的展开态同步到界面（chevron 方向 + 展开区显隐）。</summary>
    private static void ApplyExpanded(LoaderRow row)
    {
        row.BodyHost.IsVisible = row.Expanded;
        row.Chevron.Data = Geometry.Parse(row.Expanded ? "M4 6l4 4 4-4" : "M6 4l4 4-4 4");
    }

    /// <summary>手风琴：展开一行时把其他加载器的展开区收起来。</summary>
    private void CollapseOthers(LoaderRow keep)
    {
        foreach (var other in _rows)
        {
            if (ReferenceEquals(other, keep) || !other.Expanded) continue;
            other.Expanded = false;
            ApplyExpanded(other);
        }
    }

    private void FillPlaceholder(LoaderRow row)
    {
        if (row.VersionScroll.IsVisible || row.ApiScroll.IsVisible) return;
        row.VersionList.Children.Add(new TextBlock
        {
            Text = "正在获取版本…",
            Classes = { "dim" },
            Margin = new Thickness(2, 4, 0, 6),
        });
        row.VersionScroll.IsVisible = true;
    }

    private void SelectRow(LoaderRow row, string? version)
    {
        _selected = row;
        row.SelectedVersion = version ?? row.SelectedVersion;
        foreach (var other in _rows)
        {
            other.Selected = ReferenceEquals(other, row);
            other.Check.IsVisible = other.Selected;
            other.Chevron.IsVisible = other.Kind != "none";
            other.Shell.BorderBrush = other.Selected
                ? Res("QaTextBrush") as IBrush
                : Res("QaLineBrush") as IBrush;
            other.Shell.BorderThickness = new Thickness(1);
            if (!other.Selected)
            {
                foreach (var c in other.Versions) SetDot(c.Dot, false);
                foreach (var c in other.ApiVersions) SetDot(c.Dot, false);
                if (other.ApiNone != null) SetDot(other.ApiNone.Dot, false);
            }
            PaintChoices(other);
            UpdateBadge(other);
        }

        if (row.SelectedVersion != null)
        {
            foreach (var c in row.Versions) SetDot(c.Dot, c.Version == row.SelectedVersion);
        }
        PaintChoices(row);
        UpdateBadge(row);

        SyncAutoName();
        UpdateHeroIcon();
    }

    /// <summary>
    /// 两种高亮分开画：已选中的版本用浅灰底 + 实心圆点，
    /// 「最新推荐」那一条即使没选中也保留一圈细描边，方便一眼看出官方推荐的是哪个。
    /// </summary>
    private static void PaintChoices(LoaderRow row)
    {
        foreach (var c in row.Versions)
            PaintChoice(c, row.Selected && c.Version == row.SelectedVersion, c.Latest);
        foreach (var c in row.ApiVersions)
            PaintChoice(c, row.Selected && c.Version == row.ApiChoice, c.Latest);
        if (row.ApiNone != null)
            PaintChoice(row.ApiNone, row.Selected && row.ApiChoice == "none", false);
    }

    private static void PaintChoice(Choice choice, bool selected, bool recommended)
    {
        choice.Shell.Background = selected
            ? Res("QaHoverBrush") as IBrush
            : Brushes.Transparent;
        choice.Shell.BorderThickness = new Thickness(1);
        choice.Shell.BorderBrush = selected
            ? Brushes.Transparent
            : recommended
                ? Res("QaLineStrongBrush") as IBrush
                : Brushes.Transparent;
        // 圆点也算选中态的一部分，点了就得到位（Fabric API 那几行以前只有首次填充时画过一次）
        SetDot(choice.Dot, selected);
    }

    private static void SetDot(Border dot, bool active)
    {
        dot.BorderBrush = Res(active ? "QaTextBrush" : "QaLineStrongBrush") as IBrush;
        dot.Background = active ? Res("QaTextBrush") as IBrush : Brushes.Transparent;
    }

    private void UpdateBadge(LoaderRow row)
    {
        if (row.Kind == "none")
        {
            row.BadgeChip.IsVisible = false;
            return;
        }
        var text = row.SelectedVersion
                   ?? row.Versions.Select(v => v.Version).FirstOrDefault()
                   ?? row.ApiVersions.Select(v => v.Version).FirstOrDefault()
                   ?? (row.Kind == "optifine" ? "该版本无 OptiFine 构建" : "暂无可用匹配版本");
        row.BadgeText.Text = text;
        row.BadgeChip.IsVisible = true;
    }

    // ───────────────────────── 拉加载器版本 ─────────────────────────

    private async Task LoadLoaderDataAsync(string mc)
    {
        var tasks = new List<Task> { LoadForgeAsync(mc), LoadNeoForgeAsync(mc), LoadFabricAsync(mc), LoadOptiFineAsync(mc) };
        try { await Task.WhenAll(tasks); }
        catch { /* 单个源失败不影响其他行 */ }
    }

    private LoaderRow? Row(string kind) => _rows.FirstOrDefault(r => r.Kind == kind);

    private async Task LoadForgeAsync(string mc)
    {
        var row = Row("forge")!;
        var list = await ModLoaders.ForgeAsync(Http, mc);
        FillVersions(row, list);
    }

    private async Task LoadNeoForgeAsync(string mc)
    {
        var row = Row("neoforge")!;
        var list = await ModLoaders.NeoForgeAsync(Http, mc);
        if (list.Count == 0) Log("neoforge 清单为空（镜像没返回或这个版本没构建）。");
        FillVersions(row, list);
    }

    private async Task LoadOptiFineAsync(string mc)
    {
        var row = Row("optifine")!;
        var list = await ModLoaders.OptiFineAsync(Http, mc);
        FillVersions(row, list);
    }

    private async Task LoadFabricAsync(string mc)
    {
        var row = Row("fabric")!;
        var list = await ModLoaders.FabricAsync(Http);
        FillVersions(row, list);

        // Fabric API（可选依赖）按当前 Minecraft 版本查 Modrinth
        try
        {
            var url = $"https://api.modrinth.com/v2/project/fabric-api/version?game_versions=%5B%22{Uri.EscapeDataString(mc)}%22%5D";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("User-Agent", "Qingyao/1.0 (Minecraft launcher)");
            using var resp = await Http.SendAsync(req);
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var api = doc.RootElement.EnumerateArray()
                .Select(e => e.GetProperty("version_number").GetString() ?? "")
                .Where(v => v.Length > 0)
                .Take(3)
                .ToList();
            FillApiVersions(row, api);
        }
        catch
        {
            Log("fabric api 加载失败。");
            FillApiVersions(row, new List<string>());
        }
    }

    private static void Log(string message)
    {
        try { System.IO.File.AppendAllText("/tmp/qingyao-download.log", $"{DateTime.Now:HH:mm:ss} {message}\n"); } catch { }
    }

    // ───────────────────────── 版本行渲染 ─────────────────────────

    private void FillVersions(LoaderRow row, List<LoaderVersion> versions)
    {
        row.Versions.Clear();
        row.VersionMeta.Clear();
        row.VersionList.Children.Clear();
        row.VersionTitle.IsVisible = false;
        row.VersionScroll.IsVisible = false;

        if (row.SelectedVersion != null && versions.All(v => v.Label != row.SelectedVersion))
            row.SelectedVersion = null;

        if (versions.Count == 0)
        {
            if (row.Kind == "fabric" && row.HasApi) return;   // Fabric 还有 API 段
            ShowNoVersions(row);
            UpdateBadge(row);
            return;
        }

        row.VersionTitle.Text = VersionSectionTitle(row, versions.Count);
        row.VersionTitle.IsVisible = true;
        row.VersionScroll.IsVisible = true;

        foreach (var version in versions)
        {
            var isLatest = version.Label == versions[0].Label;
            var choice = MakeChoiceRow(row, version.Label, isLatest: isLatest, tag: isLatest ? "最新推荐" : null);
            row.Versions.Add(choice);
            row.VersionMeta[version.Label] = version;
            var captured = version.Label;
            choice.Shell.Click += (_, _) => SelectRow(row, captured);
            row.VersionList.Children.Add(choice.Shell);
        }

        // 版本到了就默认选最新的（和点开加载器时的选择保持一致）
        if (row.SelectedVersion == null && row.Versions.Count > 0)
            row.SelectedVersion = row.Versions[0].Version;

        if (row.Kind == "fabric" && row.HasApi) AppendApiSection(row);
        PaintChoices(row);
        UpdateBadge(row);

        // 名字是在版本还没回来时算的，这里补一次，保证默认名带完整的加载器版本号
        if (ReferenceEquals(row, _selected)) SyncAutoName();
    }

    private static string VersionSectionTitle(LoaderRow row, int count) =>
        row.Kind == "fabric" ? "Fabric 核心版本" : $"全部版本 ({count})";

    /// <summary>没有匹配版本时也给一行占位（带加载器图标 + 最新推荐标记），和参考图一致。</summary>
    private void ShowNoVersions(LoaderRow row)
    {
        row.VersionTitle.Text = VersionSectionTitle(row, 1);
        row.VersionTitle.IsVisible = true;
        row.VersionScroll.IsVisible = true;

        if (row.Kind == "optifine")
        {
            // OptiFine 官方没有为每个快照/新版本出构建，这里说明原因
            row.VersionList.Children.Add(new TextBlock
            {
                Text = $"OptiFine 还没为 {_version?.Id} 放出构建，换正式版通常就有。",
                Classes = { "dim" },
                Margin = new Thickness(10, 6, 0, 6),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            });
            UpdateBadge(row);
            return;
        }

        var choice = MakeChoiceRow(row, "暂无可用匹配版本", isLatest: true, tag: "最新推荐", filled: true, clickable: false);
        row.VersionList.Children.Add(choice.Shell);
    }

    private void FillApiVersions(LoaderRow row, List<string> versions)
    {
        row.HasApi = true;

        if (row.Versions.Count > 0)
        {
            // 核心版本已经画好了，只补 API 段
        }
        else if (row.VersionScroll.IsVisible)
        {
            row.VersionScroll.IsVisible = false;
            row.VersionList.Children.Clear();
        }

        if (versions.Count > 0 && string.IsNullOrEmpty(row.ApiChoice)) row.ApiChoice = versions[0];
        AppendApiSection(row, versions);
        UpdateBadge(row);
    }

    private void AppendApiSection(LoaderRow row, List<string>? apiVersions = null)
    {
        apiVersions ??= row.ApiVersions.Select(v => v.Version).ToList();
        row.ApiList.Children.Clear();
        row.ApiVersions.Clear();
        row.ApiNone = null;
        row.ApiTitleRow.IsVisible = true;
        row.ApiScroll.IsVisible = true;

        var none = MakeChoiceRow(row, "不安装 Fabric API 扩展", isLatest: false, tag: null, filled: row.ApiChoice == "none", clickable: true, apiNone: true);
        row.ApiNone = none;
        none.Shell.Click += (_, _) =>
        {
            row.ApiChoice = "none";
            SelectRow(row, row.SelectedVersion);
        };
        row.ApiList.Children.Add(none.Shell);

        foreach (var version in apiVersions)
        {
            var choice = MakeChoiceRow(row, version, isLatest: false, tag: null, filled: false);
            row.ApiVersions.Add(choice);
            var captured = version;
            choice.Shell.Click += (_, _) =>
            {
                row.ApiChoice = captured;
                SelectRow(row, row.SelectedVersion);
            };
            row.ApiList.Children.Add(choice.Shell);
        }

        if (apiVersions.Count == 0)
        {
            row.ApiList.Children.Add(new TextBlock { Text = "这个 Minecraft 版本暂时没有 Fabric API 版本。", Classes = { "dim" }, Margin = new Thickness(30, 2, 0, 6) });
            return;
        }

        // 统一按 ApiChoice 归一化圆点，默认选中最新一个（和参考图一致）
        if (string.IsNullOrEmpty(row.ApiChoice)) row.ApiChoice = apiVersions[0];
        SetDot(none.Dot, row.ApiChoice == "none");
        foreach (var c in row.ApiVersions) SetDot(c.Dot, c.Version == row.ApiChoice);
        PaintChoices(row);
    }

    /// <summary>展开区里的一行：左边加载器小图标 + 版本号 +（可选）推荐标记，右边一颗选择圆点。</summary>
    private Choice MakeChoiceRow(LoaderRow row, string text, bool isLatest, string? tag, bool filled = false, bool clickable = true, bool apiNone = false)
    {
        var dot = new Border
        {
            Width = 11,
            Height = 11,
            CornerRadius = new CornerRadius(5.5),
            BorderThickness = new Thickness(1.2),
            BorderBrush = Res(filled ? "QaTextBrush" : "QaLineStrongBrush") as IBrush,
            Background = filled ? Res("QaTextBrush") as IBrush : Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 4, 0),
        };

        Control icon;
        if (apiNone)
        {
            icon = new Border
            {
                Width = 18,
                Height = 18,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Path
                {
                    Data = Geometry.Parse("M9 1.6a7.4 7.4 0 1 0 0 14.8A7.4 7.4 0 0 0 9 1.6zM3.9 3.9l10.2 10.2"),
                    Width = 16,
                    Height = 16,
                    Stretch = Stretch.Uniform,
                    Stroke = Res("QaErrorBrush") as IBrush,
                    StrokeThickness = 1.5,
                    StrokeLineCap = PenLineCap.Round,
                },
            };
        }
        else
        {
            icon = ModIcons.Make(ModIcons.LoaderSmallFor(row.Kind), 16, crisp: true);
            icon.IsHitTestVisible = false;
        }

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(icon);
        left.Children.Add(new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        if (tag != null)
        {
            left.Children.Add(new Border
            {
                Background = Res("QaSurface2Brush") as IBrush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = tag, FontSize = 10.5, Foreground = Res("QaMutedBrush") as IBrush },
            });
        }

        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(dot, 1);
        content.Children.Add(left);
        content.Children.Add(dot);

        var button = new Button
        {
            Content = content,
            Theme = Res("QaGhostButton") as ControlTheme,
            Height = 34,
            Padding = new Thickness(6, 0, 6, 0),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = clickable,
            Background = Brushes.Transparent,
        };
        return new Choice { Version = text, Latest = isLatest, Dot = dot, Shell = button };
    }

    // ───────────────────────── 实例名 / 头部图标 ─────────────────────────

    /// <summary>按加载器自动起名：原版 26.4.1、Fabric 26.4.1-Fabric-0.20.1、Forge 26.4.1-Forge-68.0.2…</summary>
    private string AutoName()
    {
        if (_version is null) return "";
        if (_selected is null || _selected.Kind == "none") return _version.Id;

        var label = _selected.Kind switch
        {
            "fabric" => "Fabric",
            "forge" => "Forge",
            "neoforge" => "NeoForge",
            "optifine" => "OptiFine",
            _ => _selected.Title,
        };
        var ver = _selected.SelectedVersion ?? _selected.Versions.Select(v => v.Version).FirstOrDefault() ?? "";
        return ver.Length > 0 ? $"{_version.Id}-{label}-{ver}" : $"{_version.Id}-{label}";
    }

    private string CurrentName()
    {
        var box = this.FindControl<TextBox>("NameBox");
        return (box?.Text ?? "").Trim();
    }

    /// <summary>点版本名进入编辑：把标题换成输入框。</summary>
    private void BeginEditName()
    {
        if (_version is null) return;
        var label = this.FindControl<TextBlock>("HeroId");
        var box = this.FindControl<TextBox>("NameBox");
        if (label is null || box is null || box.IsVisible) return;

        _suppressNameEvent = true;
        box.Text = label.Text ?? "";
        _suppressNameEvent = false;

        label.IsVisible = false;
        box.IsVisible = true;
        box.Focus();
        box.SelectAll();
        RefreshNameState();
    }

    /// <summary>收起编辑框：commit=true 用输入的名字，false 退回原来的名字。</summary>
    private void EndEditName(bool commit)
    {
        var label = this.FindControl<TextBlock>("HeroId");
        var box = this.FindControl<TextBox>("NameBox");
        if (label is null || box is null || !box.IsVisible) return;

        if (commit)
        {
            var name = (box.Text ?? "").Trim();
            if (name.Length == 0) name = _lastAutoName.Length > 0 ? _lastAutoName : (_version?.Id ?? "");
            _suppressNameEvent = true;
            box.Text = name;
            _suppressNameEvent = false;
            label.Text = name;
        }
        else
        {
            _suppressNameEvent = true;
            box.Text = label.Text ?? "";
            _suppressNameEvent = false;
        }

        box.IsVisible = false;
        label.IsVisible = true;
        RefreshNameState();
    }

    /// <summary>没被手动改过就跟着加载器/加载器版本自动改名。</summary>
    private void SyncAutoName()
    {
        var box = this.FindControl<TextBox>("NameBox");
        if (box is null) return;
        var label = this.FindControl<TextBlock>("HeroId");
        if (box.IsVisible) return;   // 正在改名，别把它覆盖掉

        var auto = AutoName();
        var cur = (box.Text ?? "").Trim();
        // 框里还是上次自动填的名字（或本来就是空的）就继续跟着加载器走，只有用户真改过才锁定
        if (cur.Length == 0 || !_nameTouched || cur == _lastAutoName)
        {
            _suppressNameEvent = true;
            box.Text = auto;
            _suppressNameEvent = false;
            _lastAutoName = auto;
            _nameTouched = false;
        }
        if (label is not null) label.Text = (box.Text ?? "").Trim();
        RefreshNameState();
    }

    /// <summary>名字的问题（空 / 非法字符 / 重名）；空串表示没问题。</summary>
    private string NameError()
    {
        var name = CurrentName();
        if (name.Length == 0) return "实例名不能为空。";
        if (name.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
            return "实例名里不能有 \\ / : * ? \" < > | 这些字符。";
        if (name.EndsWith(".") || name.EndsWith(" ")) return "实例名不能以点或空格结尾。";
        var versions = IOPath.Combine(_services.Config.GameRoot, "versions");
        if (Directory.Exists(IOPath.Combine(versions, name)))
        {
            // macOS 的磁盘默认不区分大小写，可能撞上的其实是只差大小写的旧实例，把真实目录名说出来
            var real = Directory.EnumerateDirectories(versions)
                .Select(System.IO.Path.GetFileName)
                .FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            return $"已经有叫「{real ?? name}」的实例了，换一个名字，或者直接去「选择版本」里用它。";
        }
        return "";
    }

    private void RefreshNameState()
    {
        var hint = this.FindControl<TextBlock>("NameHint");
        var confirm = this.FindControl<Button>("ConfirmButton");
        if (hint is null || confirm is null) return;

        var error = NameError();
        hint.Text = error;
        hint.IsVisible = error.Length > 0;
        hint.Foreground = Res("QaErrorBrush") as IBrush ?? Brushes.IndianRed;
        confirm.IsEnabled = !_busy && error.Length == 0;
    }

    /// <summary>头部大图跟着加载器走：原版是版本方块，选了加载器就换成它的图标。</summary>
    private void UpdateHeroIcon()
    {
        if (_version is null) return;
        var image = this.FindControl<Image>("HeroBlock");
        if (image is null) return;

        var kind = _selected?.Kind ?? "none";
        // 跟实例列表/实例设置同一套映射，下载页看到的加载器标志就是装完后实例上那个图标
        image.Source = ModIcons.Load(ModIcons.InstanceHeroFor(kind, _version.Type));
        RenderOptions.SetBitmapInterpolationMode(image, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
    }

    /// <summary>加载器安装会落到哪个版本目录（用来在安装前把同名旧实例挪开）。</summary>
    private string PredictedInstallId()
    {
        if (_version is null) return "";
        var kind = _selected?.Kind ?? "none";
        if (kind == "none") return _version.Id;

        var v = _selected?.SelectedVersion ?? _selected?.Versions.Select(x => x.Version).FirstOrDefault() ?? "";
        if (v.Length == 0) return "";
        return kind switch
        {
            "fabric" => $"fabric-loader-{v}-{_version.Id}",
            "forge" => $"{_version.Id}-forge-{v}",
            "neoforge" => $"neoforge-{v}",
            _ => "",
        };
    }

    /// <summary>安装前把同名旧版本目录挪到一边，装完改好名再挪回来，免得覆盖掉玩家已有的实例。</summary>
    private static string? ParkExisting(string gameRoot, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var versions = IOPath.Combine(gameRoot, "versions");
        var dir = IOPath.Combine(versions, id);
        if (!Directory.Exists(dir)) return null;

        var bak = IOPath.Combine(versions, $".{id}.qy-tmp");
        try
        {
            if (Directory.Exists(bak)) Directory.Delete(bak, true);
            Directory.Move(dir, bak);
            return bak;
        }
        catch
        {
            return null;
        }
    }

    private static void RestoreExisting(string gameRoot, string id, string? bak)
    {
        if (string.IsNullOrWhiteSpace(id) || bak is null || !Directory.Exists(bak)) return;
        var dir = IOPath.Combine(gameRoot, "versions", id);
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.Move(bak, dir);
        }
        catch
        {
            // 还原不了就留着 .xxx.qy-tmp 备份目录，至少数据没丢
        }
    }

    /// <summary>装完后按用户起的名字重建版本目录（目录名、json 文件名、json 里的 id 一起改）。</summary>
    private static string RenameVersionDir(string gameRoot, string fromId, string toName)
    {
        if (string.IsNullOrWhiteSpace(fromId) || string.IsNullOrWhiteSpace(toName)) return fromId;
        if (string.Equals(fromId, toName, StringComparison.Ordinal)) return fromId;

        var versions = IOPath.Combine(gameRoot, "versions");
        var src = IOPath.Combine(versions, fromId);
        var dst = IOPath.Combine(versions, toName);
        if (!Directory.Exists(src) || Directory.Exists(dst)) return fromId;

        try
        {
            Directory.Move(src, dst);

            var srcJson = IOPath.Combine(dst, fromId + ".json");
            var dstJson = IOPath.Combine(dst, toName + ".json");
            if (File.Exists(srcJson))
            {
                var text = File.ReadAllText(srcJson);
                try
                {
                    var node = System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject();
                    node["id"] = toName;
                    text = node.ToJsonString();
                }
                catch
                {
                    // 解析不了就保持原样，至少文件名对得上
                }
                File.WriteAllText(dstJson, text);
                if (!string.Equals(srcJson, dstJson, StringComparison.OrdinalIgnoreCase)) File.Delete(srcJson);
            }

            var srcJar = IOPath.Combine(dst, fromId + ".jar");
            if (File.Exists(srcJar)) File.Move(srcJar, IOPath.Combine(dst, toName + ".jar"));

            return toName;
        }
        catch
        {
            return fromId;
        }
    }

    // ───────────────────────── 确认下载 ─────────────────────────

    private async Task ConfirmAsync()
    {
        if (_version is null || _busy) return;

        var gameRoot = _services.Config.GameRoot;
        var versionJson = IOPath.Combine(gameRoot, "versions", _version.Id, _version.Id + ".json");
        var needVanilla = !File.Exists(versionJson);

        if (_selected is null || _selected.Kind == "none")
        {
            await InstallVanillaAsync();
            return;
        }

        var row = _selected;
        var picked = row.SelectedVersion ?? row.Versions.Select(v => v.Version).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(picked))
        {
            SetStatus("先选一个版本再下载。");
            return;
        }

        IsBusy = true;
        var progressBar = this.FindControl<ProgressBar>("InstallProgress")!;
        progressBar.IsVisible = true;
        progressBar.Value = 0;

        var job = ModDownloads.Begin($"{CurrentName()} 安装", _version.Id);
        // 原版九步 + 加载器那一步，任务管理卡里逐条推进
        ModDownloads.SetSteps(job, LoaderSteps(row.Kind));
        var progress = new Progress<InstallProgress>(p =>
        {
            progressBar.Value = p.Fraction;
            ModDownloads.Report(job, p);
            if (p.Total > 0) SetStatus($"{p.Stage}：{p.Done}/{p.Total}　{p.Current}");
            else SetStatus($"{p.Stage}：{p.Message}");
        });

        var parkId = PredictedInstallId();
        var bak = ParkExisting(gameRoot, parkId);
        try
        {
            // 加载器版本都继承原版，先把原版装好
            if (needVanilla)
            {
                SetStatus($"先装原版 {_version.Id}…");
                await _services.Installer.InstallAsync(_version.Id, gameRoot, progress, default);
            }

            row.VersionMeta.TryGetValue(picked, out var meta);
            var javaPath = FindJava(gameRoot);
            LoaderInstallResult result;

            switch (row.Kind)
            {
                case "fabric":
                    result = await ModLoaders.InstallFabricAsync(Http, _version.Id, picked, gameRoot, progress, default);
                    break;
                case "forge":
                    result = await ModLoaders.InstallForgeAsync(Http, _version.Id, picked, gameRoot, javaPath, progress, default);
                    break;
                case "neoforge":
                    result = await ModLoaders.InstallNeoForgeAsync(Http, _version.Id, picked, meta?.Extra ?? "", gameRoot, javaPath, progress, default);
                    break;
                case "optifine":
                    result = await ModLoaders.DownloadOptiFineAsync(Http, _version.Id, picked, gameRoot, progress, default);
                    break;
                default:
                    result = new LoaderInstallResult(false, "", "这个加载器还没接。");
                    break;
            }

            progressBar.Value = result.Ok ? 1 : 0;
            SetStatus(result.Message);
            ModDownloads.Finish(job, result.Ok, result.Message);
            if (result.Ok) ModNotify.Success($"{CurrentName()} 安装成功！", _version.Id);
            else ModNotify.Error($"{CurrentName()} 安装失败", result.Message);
            if (result.Ok)
            {
                var finalId = result.VersionId.Length > 0
                    ? RenameVersionDir(gameRoot, result.VersionId, CurrentName())
                    : "";
                if (finalId.Length > 0 && finalId != result.VersionId)
                    SetStatus($"已安装为 {finalId}。{result.Message}");

                // Fabric API 是可选项：选了具体版本就顺手下载到 mods 目录
                if (row.Kind == "fabric")
                {
                    var apiChoice = row.ApiChoice;
                    if (apiChoice.Length > 0 && apiChoice != "none")
                    {
                        SetStatus($"正在下载 Fabric API {apiChoice}…");
                        var api = await ModCommunity.DownloadFabricApiAsync(_version.Id, apiChoice, System.IO.Path.Combine(gameRoot, "versions", finalId), default);
                        SetStatus(api.Ok
                            ? $"{finalId} 装好了，Fabric API {apiChoice} 已放进 mods（{api.Message}）。"
                            : $"{finalId} 装好了，但 Fabric API 没下成：{api.Message}");
                    }
                }
                Installed?.Invoke();
            }
        }
        catch (Exception ex)
        {
            SetStatus($"安装失败：{ex.Message}");
            ModDownloads.Finish(job, false, ex.Message);
            ModNotify.Error($"{CurrentName()} 安装失败", ex.Message);
        }
        finally
        {
            RestoreExisting(gameRoot, parkId, bak);
            progressBar.IsVisible = false;
            IsBusy = false;
        }
    }

    /// <summary>给 Forge / NeoForge 安装器找一个 Java（配置里指定的优先，否则本机探测）。</summary>
    private string? FindJava(string gameRoot)
    {
        try
        {
            var runtimes = ModJava.Detect(gameRoot, _services.Config.JavaPath);
            var best = ModJava.PickBest(runtimes, 17) ?? runtimes.FirstOrDefault();
            return best?.ExePath;
        }
        catch
        {
            return null;
        }
    }

    private async Task InstallVanillaAsync()
    {
        if (_version is null || _busy) return;
        IsBusy = true;
        var progressBar = this.FindControl<ProgressBar>("InstallProgress")!;
        progressBar.IsVisible = true;
        progressBar.Value = 0;

        var job = ModDownloads.Begin($"{CurrentName()} 安装", _version.Id);
        // 原版安装走 PCL 那九步，任务管理卡里逐条推进
        ModDownloads.SetSteps(job, ModVersionInstaller.InstallSteps);
        var progress = new Progress<InstallProgress>(p =>
        {
            progressBar.Value = p.Fraction;
            ModDownloads.Report(job, p);
            if (p.Total > 0)
            {
                var mb = p.BytesTotal > 0 ? $"　{FormatBytes(p.BytesDone)} / {FormatBytes(p.BytesTotal)}" : "";
                SetStatus($"{p.Stage}：{p.Done}/{p.Total}{mb}　{p.Current}");
            }
            else
            {
                SetStatus($"{p.Stage}：{p.Message}");
            }
        });

        var bak = ParkExisting(_services.Config.GameRoot, _version.Id);
        try
        {
            await _services.Installer.InstallAsync(_version.Id, _services.Config.GameRoot, progress, default);
            progressBar.Value = 1;
            var finalId = RenameVersionDir(_services.Config.GameRoot, _version.Id, CurrentName());
            SetStatus($"{finalId} 安装完成，已可在「选择版本」里启动。");
            ModDownloads.Finish(job, true, "安装完成");
            ModNotify.Success($"{finalId} 安装成功！", "已可在「选择版本」里启动");
            Installed?.Invoke();
        }
        catch (Exception ex)
        {
            SetStatus($"安装失败：{ex.Message}");
            ModDownloads.Finish(job, false, ex.Message);
            ModNotify.Error($"{CurrentName()} 安装失败", ex.Message);
        }
        finally
        {
            RestoreExisting(_services.Config.GameRoot, _version.Id, bak);
            progressBar.IsVisible = false;
            IsBusy = false;
        }
    }

    /// <summary>带模组加载器的安装：原版九步之后还有加载器自己那一步。</summary>
    private static string[] LoaderSteps(string kind)
    {
        var steps = new List<string>(ModVersionInstaller.InstallSteps);
        steps.Add(kind switch
        {
            "fabric" => "Fabric",
            "forge" => "Forge",
            "neoforge" => "NeoForge",
            "optifine" => "OptiFine",
            _ => "安装加载器",
        });
        return steps.ToArray();
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.#} {units[unit]}";
    }

    private void SetStatus(string text)
    {
        Dispatcher.UIThread.Post(() => this.FindControl<TextBlock>("StatusText")!.Text = text);
    }
}
