using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace Qingyao;

/// <summary>
/// 下载页「社区资源」分类的通用页：搜索框 + 来源/标签/排序方式/版本/加载器 筛选 + 结果列表 + 翻页。
/// 数据全部来自 Modrinth，下载按当前游戏版本和加载器挑文件，落到 mods / resourcepacks / shaderpacks 等目录。
/// </summary>
public partial class PageDownloadCommunity : UserControl
{
    private readonly ModServices _services = ModServices.Shared;

    private static readonly Dictionary<string, Bitmap?> IconCache = new();

    private const int PageSize = 20;

    /// <summary>搜索结果短缓存（同一次筛选三分钟内复用）。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, CommunityPage Page)>
        SearchCache = new(StringComparer.Ordinal);

    private static readonly TimeSpan SearchCacheTtl = TimeSpan.FromMinutes(3);

    private string _kind = "mods";

    /// <summary>资源来源：curseforge / modrinth。</summary>
    private string _source = "all";
    private string _sort = "relevance";
    private string _version = "";
    private string _category = "";
    private string _loader = "";
    private int _page;
    private int _total;
    private bool _busy;
    private bool _configured;
    private CancellationTokenSource? _cts;

    private readonly List<ManifestVersion> _versions = new();
    private bool _versionsLoaded;
    private readonly Dictionary<string, List<CommunityTag>> _tags = new();

    // 下拉按钮的文案（筛选值一变就重画）
    private readonly Dictionary<string, TextBlock> _selectTexts = new();

    public PageDownloadCommunity()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Button>("SearchButton")!.Click += (_, _) => { _page = 0; _ = SearchAsync(); };
        this.FindControl<Button>("BackButton")!.Click += (_, _) =>
        {
            // 从「必要前置资源」点进来的，先退回上一个资源详情
            if (_detailBack.Count > 0)
            {
                var prev = _detailBack.Pop();
                _ = OpenDetailAsync(prev, remember: false);
                return;
            }

            CloseDetail();
        };
        this.FindControl<TextBox>("SearchBox")!.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                _page = 0;
                _ = SearchAsync();
            }
        };
    }

    /// <summary>从详情态退回列表态（不动当前分类的搜索与筛选）。</summary>
    private void CloseDetail()
    {
        _detailCts?.Cancel();
        _detailBack.Clear();
        _detailHit = null;
        this.FindControl<Grid>("DetailPane")!.IsVisible = false;
        this.FindControl<Grid>("ListPane")!.IsVisible = true;
    }

    /// <summary>外部（下载页侧栏）切换分类时调用。</summary>
    public void Configure(string kind)
    {
        // 正停在某个资源详情上时，点侧栏任一分类（哪怕是当前分类）都先退回列表
        var wasInDetail = _detailHit is not null;
        if (wasInDetail) CloseDetail();

        var changed = kind != _kind || !_configured;
        _kind = kind;
        if (!changed) return;
        _configured = true;

        _page = 0;
        _total = 0;
        _category = "";
        _loader = "";
        _version = "";
        _sort = "relevance";

        var box = this.FindControl<TextBox>("SearchBox")!;
        box.Text = "";
        box.PlaceholderText = $"搜索{KindName(kind)}";
        this.FindControl<TextBlock>("StatusText")!.Text = "输入关键词后回车或点「搜索」；留空则按下载量列热门。";

        BuildFilters();
        _ = SearchAsync();
    }

    private static string KindName(string kind) => kind switch
    {
        "mods" => "模组",
        "modpack" => "整合包",
        "datapack" => "数据包",
        "resourcepack" => "资源包",
        "shader" => "光影包",
        "world" => "世界",
        _ => "资源",
    };

    private static string KindUnit(string kind) => kind switch
    {
        "modpack" => "个整合包",
        "datapack" => "个数据包",
        "resourcepack" => "个资源包",
        "shader" => "个光影包",
        "world" => "个世界",
        _ => "个模组",
    };

    private static object? Res(string key)
    {
        if (Application.Current is { } app && app.Resources.TryGetResource(key, null, out var value))
            return value;
        return null;
    }

    // ───────────────────────── 筛选条 ─────────────────────────

    private void BuildFilters()
    {
        var row1 = this.FindControl<StackPanel>("FilterRow1")!;
        var row2 = this.FindControl<StackPanel>("FilterRow2")!;
        row1.Children.Clear();
        row2.Children.Clear();
        _selectTexts.Clear();

        // 来源：CurseForge（官方 API）与 Modrinth 都可以搜
        row1.Children.Add(MakeSelect("source", "来源", new[] { ("all", "全部"), ("curseforge", "CurseForge"), ("modrinth", "Modrinth") },
            _source, id =>
            {
                _source = id;
                _page = 0;
                RefreshCategoryOptions();
                _ = SearchAsync();
            }));

        // 标签：第一次用到时从 Modrinth 拉分类表
        row1.Children.Add(MakeSelect("category", "标签", Array.Empty<(string, string)>(), "", id =>
        {
            _category = id;
            _page = 0;
            _ = SearchAsync();
        }));
        RefreshCategoryOptions();

        row1.Children.Add(MakeSelect("sort", "排序方式", ModCommunity.Sorts.Select(s => (s.Id, s.Label)).ToArray(),
            _sort, id =>
            {
                _sort = id;
                _page = 0;
                _ = SearchAsync();
            }));

        row2.Children.Add(MakeSelect("version", "版本", new[] { ("", "全部") }, "", id =>
        {
            _version = id;
            _page = 0;
            _ = SearchAsync();
        }));
        RefreshVersionOptions();

        var loaders = ModCommunity.Loaders(_kind);
        if (loaders.Length > 1)
        {
            row2.Children.Add(MakeSelect("loader", "加载器", loaders, "", id =>
            {
                _loader = id;
                _page = 0;
                _ = SearchAsync();
            }));
        }

        SyncSelectTexts();
    }

    private async void RefreshCategoryOptions()
    {
        if (_source != "modrinth")
        {
            UpdateSelect("category", new List<(string, string)> { ("", "全部") });
            return;
        }

        var type = ModCommunity.ProjectType(_kind);
        if (!_tags.TryGetValue(type, out var tags))
        {
            tags = await ModCommunity.TagsAsync(type).ConfigureAwait(true);
            _tags[type] = tags;
        }

        var opts = new List<(string, string)> { ("", "全部") };
        foreach (var t in tags.OrderBy(t => ModCommunity.CategoryLabel(t.Name), StringComparer.Ordinal))
            opts.Add((t.Name, ModCommunity.CategoryLabel(t.Name)));

        UpdateSelect("category", opts);
    }

    private async void RefreshVersionOptions()
    {
        if (!_versionsLoaded)
        {
            _versionsLoaded = true;
            try
            {
                var (list, _, _) = await _services.Repository.GetManifestAsync().ConfigureAwait(true);
                _versions.Clear();
                _versions.AddRange(list.OrderByDescending(v => v.ReleaseTime).Take(400));
            }
            catch
            {
                // 没网就只给「全部」
            }
        }

        // 版本筛选只列大版本（26.4-rc-2 / 26.4-snapshot-8 都折到 26.4），重复的只留一个
        var opts = new List<(string, string)> { ("", "全部") };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in _versions)
        {
            var major = MajorOf(v.Id);
            if (!IsMajorVersion(major) || !seen.Add(major)) continue;
            opts.Add((major, major));
        }
        UpdateSelect("version", opts);
    }

    /// <summary>一行筛选：小标题 + 下拉按钮（MenuFlyout），选中项直接改按钮文案。</summary>
    private Control MakeSelect(string key, string label, (string Id, string Label)[] options,
        string initial, Action<string> onPick)
    {
        var initialLabel = options.FirstOrDefault(o => o.Id == initial).Label;
        var text = new TextBlock
        {
            Text = string.IsNullOrEmpty(initialLabel) ? "全部" : initialLabel,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _selectTexts[key] = text;

        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M2 4l4 4 4-4"),
            Width = 10,
            Height = 10,
            Stretch = Stretch.Uniform,
            Stroke = Res("QaMutedBrush") as IBrush,
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, chevron } };

        var button = new Button
        {
            Content = content,
            Theme = Res("QaButton") as ControlTheme,
            Height = 32,
            MinWidth = 116,
            Padding = new Thickness(11, 0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Tag = key,
        };

        FillFlyout(button, options, onPick);

        var head = new TextBlock
        {
            Text = label,
            Classes = { "dim" },
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };

        var wrap = new StackPanel { Orientation = Orientation.Horizontal };
        wrap.Children.Add(head);
        wrap.Children.Add(button);
        return wrap;
    }

    private void FillFlyout(Button button, (string Id, string Label)[] options, Action<string> onPick)
    {
        var flyout = new MenuFlyout();
        foreach (var (id, label) in options)
        {
            var item = new MenuItem { Header = label, Tag = id };
            item.Click += (_, _) =>
            {
                onPick(id);
                var text = _selectTexts.TryGetValue((string)button.Tag!, out var t) ? t : null;
                if (text is not null) text.Text = label;
                SyncSelectTexts();
            };
            flyout.Items.Add(item);
        }
        button.Flyout = flyout;
        button.Command = null;
    }

    private void UpdateSelect(string key, List<(string, string)> options)
    {
        if (!_selectTexts.TryGetValue(key, out var text)) return;
        // 找到承载这个按钮的父级 Button：筛选行里 Button 是 wrap 的第二个子控件
        foreach (var row in new[] { this.FindControl<StackPanel>("FilterRow1")!, this.FindControl<StackPanel>("FilterRow2")! })
        {
            foreach (var child in row.Children)
            {
                if (child is not StackPanel wrap || wrap.Children.Count < 2) continue;
                if (wrap.Children[1] is not Button btn || (string?)btn.Tag != key) continue;
                var current = options.FirstOrDefault(o => o.Item1 == (key switch
                {
                    "category" => _category,
                    "version" => _version,
                    "loader" => _loader,
                    "sort" => _sort,
                    _ => "",
                }));
                text.Text = string.IsNullOrEmpty(current.Item2) ? "全部" : current.Item2;
                FillFlyout(btn, options.ToArray(), id =>
                {
                    if (key == "category") { _category = id; _page = 0; _ = SearchAsync(); }
                    else if (key == "version") { _version = id; _page = 0; _ = SearchAsync(); }
                    else if (key == "loader") { _loader = id; _page = 0; _ = SearchAsync(); }
                    else if (key == "sort") { _sort = id; _page = 0; _ = SearchAsync(); }
                });
                return;
            }
        }
    }

    private void SyncSelectTexts()
    {
        if (_selectTexts.TryGetValue("source", out var src))
            src.Text = _source switch
            {
                "curseforge" => "CurseForge",
                "modrinth" => "Modrinth",
                _ => "全部",
            };
        if (_selectTexts.TryGetValue("category", out var cat))
            cat.Text = _category.Length == 0 ? "全部" : ModCommunity.CategoryLabel(_category);
        if (_selectTexts.TryGetValue("version", out var ver))
            ver.Text = _version.Length == 0 ? "全部" : _version;
        if (_selectTexts.TryGetValue("loader", out var ld))
        {
            var hit = ModCommunity.Loaders(_kind).FirstOrDefault(l => l.Id == _loader);
            ld.Text = string.IsNullOrEmpty(hit.Label) ? "任意加载器" : hit.Label;
        }
        if (_selectTexts.TryGetValue("sort", out var st))
            st.Text = ModCommunity.Sorts.FirstOrDefault(s => s.Id == _sort).Label ?? "相关度";
    }

    // ───────────────────────── 搜索与渲染 ─────────────────────────

    /// <summary>先把列表换成「正在加载」占位，让切分类这一下立刻有反应。</summary>
    private void ShowLoading(string kind)
    {
        var list = this.FindControl<StackPanel>("ResultList")!;
        list.Children.Clear();
        list.Children.Add(new TextBlock
        {
            Text = $"正在加载{KindName(kind)}…",
            Classes = { "dim" },
            Margin = new Thickness(12, 26, 0, 26),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        this.FindControl<StackPanel>("PagerHost")!.Children.Clear();
    }

    /// <summary>结果条数那一行文案（缓存直出和联网回来都用它，避免两套说法）。</summary>
    private void Describe(CommunityPage page)
    {
        var start = _page * PageSize + 1;
        var end = Math.Min(page.Total, _page * PageSize + page.Hits.Count);
        this.FindControl<TextBlock>("StatusText")!.Text = page.Total == 0
            ? $"没有找到匹配的{KindName(_kind)}，换个关键词或放宽筛选试试。"
            : $"共 {ModCommunity.Human(page.Total)} {KindUnit(_kind)}，当前 {start}–{end}。（点开条目挑版本后下载）";
    }

    /// <summary>
    /// 「全部」来源：两个源并行取，再按站点交错合并（不按下载量全局排，
    /// 否则 CurseForge 的头部项目会把 Modrinth 的结果全挤到后面几页）。
    /// </summary>
    private static async Task<CommunityPage> FetchPageAsync(
        string kind, string query, string sort, string version, string loader, string category, int page, CancellationToken ct)
    {
        if (page < 0) page = 0;
        // 两个源各取前 (页码+1) 页，合并按站点交错，再切当前页
        var take = Math.Clamp((page + 1) * PageSize, PageSize, 200);
        var cfTask = ModCurseForge.SearchAsync(kind, query, sort, version, loader, 0, take, ct);
        var mrTask = kind == "world"
            ? Task.FromResult(new CommunityPage(Array.Empty<CommunityHit>(), 0))
            : ModCommunity.SearchAsync(kind, query, sort, version, category, loader, 0, take, ct);
        await Task.WhenAll(cfTask, mrTask).ConfigureAwait(false);

        var cfPage = cfTask.Result;
        var mrPage = mrTask.Result;
        var merged = new List<CommunityHit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; ; i++)
        {
            var added = false;
            if (i < cfPage.Hits.Count)
            {
                var h = cfPage.Hits[i];
                if (seen.Add(h.Title.Trim())) merged.Add(h);
                added = true;
            }
            if (i < mrPage.Hits.Count)
            {
                var h = mrPage.Hits[i];
                if (seen.Add(h.Title.Trim())) merged.Add(h);
                added = true;
            }
            if (!added) break;
        }

        var total = 0;
        var failed = true;
        if (cfPage.Total >= 0) { total += cfPage.Total; failed = false; }
        if (mrPage.Total >= 0) { total += mrPage.Total; failed = false; }

        return new CommunityPage(merged.Skip(page * PageSize).Take(PageSize).ToList(), failed ? -1 : total);
    }

    private async Task SearchAsync()
    {
        if (_busy) _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _busy = true;

        var sourceName = _source switch
        {
            "curseforge" => "CurseForge",
            "modrinth" => "Modrinth",
            _ => "CurseForge 和 Modrinth",
        };
        var status = this.FindControl<TextBlock>("StatusText")!;

        // Modrinth 没有「世界」这一类，单源选它时直接说清楚，别发无用的请求
        if (_kind == "world" && _source == "modrinth")
        {
            _busy = false;
            _total = 0;
            Render(Array.Empty<CommunityHit>());
            status.Text = "Modrinth 没有「世界」分类，把来源切到「全部」或 CurseForge 再搜。";
            return;
        }

        var query = this.FindControl<TextBox>("SearchBox")!.Text ?? "";

        // 同一次搜索（同源/同筛选）三分钟内直接复用结果
        var cacheKey = $"{_source}|{_kind}|{query}|{_sort}|{_version}|{_loader}|{_category}|{_page}";

        // 有缓存就先画出来，哪怕已经过期 —— 切分类时列表立刻有内容，
        // 然后后台再刷新；只有确实没缓存时才显示「正在加载」
        if (SearchCache.TryGetValue(cacheKey, out var cached) && cached.Page.Total >= 0)
        {
            _total = cached.Page.Total;
            Render(cached.Page.Hits);
            Describe(cached.Page);
            if (DateTime.UtcNow - cached.At < SearchCacheTtl)
            {
                _busy = false;
                return;
            }
            status.Text = $"先显示上次的{KindName(_kind)}结果，正在后台更新…";
        }
        else
        {
            ShowLoading(_kind);
            status.Text = $"正在从 {sourceName} 搜索{KindName(_kind)}…";
        }

        CommunityPage result;
        try
        {
            result = _source switch
            {
                "curseforge" => await ModCurseForge.SearchAsync(_kind, query, _sort, _version, _loader,
                    _page * PageSize, PageSize, ct).ConfigureAwait(true),
                "modrinth" => await ModCommunity.SearchAsync(_kind, query, _sort, _version, _category, _loader,
                    _page * PageSize, PageSize, ct).ConfigureAwait(true),
                _ => await FetchPageAsync(_kind, query, _sort, _version, _loader, _category, _page, ct).ConfigureAwait(true),
            };
        }
        catch (OperationCanceledException)
        {
            if (ct.IsCancellationRequested) return;   // 已经被下一次搜索顶掉了
            _busy = false;
            status.Text = $"搜索失败：{sourceName} 请求超时。";
            return;
        }
        catch (Exception ex)
        {
            _busy = false;
            status.Text = $"搜索失败：{ex.Message}";
            return;
        }

        if (ct.IsCancellationRequested) return;

        // 失败（-1）不入缓存，下次还会重新试
        if (result.Total >= 0)
        {
            if (SearchCache.Count > 40) SearchCache.Clear();
            SearchCache[cacheKey] = (DateTime.UtcNow, result);
        }

        _busy = false;

        if (result.Total < 0)
        {
            status.Text = $"搜索失败：{sourceName} 暂时连不上（检查网络或 API Key 后重试）。";
            this.FindControl<StackPanel>("ResultList")!.Children.Clear();
            this.FindControl<StackPanel>("PagerHost")!.Children.Clear();
            return;
        }

        _total = result.Total;
        Render(result.Hits);
        Describe(result);

        // 顺手把其它分类的第一页也取好，下次切过去就是秒开
        WarmOtherKinds();
    }

    private static bool _warming;

    /// <summary>
    /// 后台预取其它分类的第一页（只取默认筛选），丢进同一个缓存。
    /// 以前从「模组」切到「世界」要等一两个来回的 HTTPS 请求，就是这个缺口。
    /// </summary>
    private void WarmOtherKinds()
    {
        if (_warming) return;
        _warming = true;

        var current = _kind;
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var kind in new[] { "mods", "modpack", "datapack", "resourcepack", "shader", "world" })
                {
                    if (kind == current) continue;

                    var key = $"all|{kind}||relevance||||0";
                    if (SearchCache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < SearchCacheTtl) continue;

                    // 用户正在自己搜/切的时候先让路，别抢带宽
                    for (var i = 0; i < 15 && _busy; i++) await Task.Delay(200).ConfigureAwait(false);
                    if (_busy) continue;

                    try
                    {
                        var page = await FetchPageAsync(kind, "", "relevance", "", "", "", 0, CancellationToken.None)
                            .ConfigureAwait(false);
                        if (page.Total >= 0)
                        {
                            if (SearchCache.Count > 40) SearchCache.Clear();
                            SearchCache[key] = (DateTime.UtcNow, page);
                        }
                    }
                    catch
                    {
                        // 预取失败不影响任何事：用户真切过去时再按正常流程报错
                    }

                    await Task.Delay(400).ConfigureAwait(false);
                }
            }
            finally
            {
                _warming = false;
            }
        });
    }

    /// <summary>
    /// 从别的页面（实例设置里右键模组）跳进来：按项目 id/ slug 直接打开这个资源的下载详情。
    /// 纯数字按 CurseForge 处理，其他先当 Modrinth 的 id / slug 查。
    /// </summary>
    public async Task OpenProjectFromElsewhereAsync(string projectId)
    {
        var key = (projectId ?? "").Trim();
        if (key.Length == 0) return;

        var status = this.FindControl<TextBlock>("StatusText");
        try
        {
            var hits = ModCurseForge.IsCurseForge(key)
                ? await ModCurseForge.ProjectsAsync(new List<string> { key }).ConfigureAwait(true)
                : await ModCommunity.ProjectsAsync(new[] { key }).ConfigureAwait(true);
            var hit = hits.FirstOrDefault(h => h.Id.Length > 0);
            if (hit is null)
            {
                if (status is not null)
                    status.Text = $"没在 CurseForge / Modrinth 上找到「{key}」这个模组。";
                return;
            }
            await OpenDetailAsync(hit, remember: false).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            if (status is not null) status.Text = "打开模组详情失败：" + ex.Message;
        }
    }

    private void Render(IReadOnlyList<CommunityHit> hits)
    {
        var list = this.FindControl<StackPanel>("ResultList")!;
        list.Children.Clear();

        if (hits.Count == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = "这一页没有结果。",
                Classes = { "dim" },
                Margin = new Thickness(12, 24, 0, 24),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            BuildPager();
            return;
        }

        foreach (var hit in hits) list.Children.Add(MakeRow(hit));
        BuildPager();
    }

    private Control MakeRow(CommunityHit hit)
    {
        var iconBox = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(9),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            ClipToBounds = true,
        };
        var image = new Image { Stretch = Stretch.UniformToFill };
        iconBox.Child = image;
        if (!string.IsNullOrEmpty(hit.IconUrl)) _ = LoadIconAsync(image, hit.IconUrl);

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        titleRow.Children.Add(new TextBlock
        {
            Text = hit.Title,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!string.IsNullOrEmpty(hit.Slug) && !string.Equals(hit.Slug, hit.Title, StringComparison.OrdinalIgnoreCase))
        {
            titleRow.Children.Add(new TextBlock
            {
                Text = hit.Slug,
                FontSize = 12,
                Classes = { "dim" },
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        // 标签 chips（最多 3 个，和 PCL 一样给一行）
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        var loaderNames = new HashSet<string>(hit.Loaders, StringComparer.OrdinalIgnoreCase) { "minecraft" };
        foreach (var cat in hit.Categories.Where(c => !loaderNames.Contains(c)
                                                       && !c.Equals(hit.ProjectType, StringComparison.OrdinalIgnoreCase)
                                                       && !c.Equals("datapack", StringComparison.OrdinalIgnoreCase)).Take(3))
        {
            chips.Children.Add(new Border
            {
                Background = Res("QaSurface2Brush") as IBrush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Child = new TextBlock
                {
                    Text = ModCommunity.CategoryLabel(cat),
                    FontSize = 10.5,
                    Classes = { "dim" },
                },
            });
        }

        var desc = new TextBlock
        {
            Text = hit.Description,
            FontSize = 12,
            Classes = { "dim" },
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };

        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        void AddMeta(string text)
        {
            meta.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center });
        }

        var loaders = hit.Loaders.Where(l => !string.Equals(l, "minecraft", StringComparison.OrdinalIgnoreCase))
            .Select(LoaderLabel).Distinct().Take(3).ToArray();
        if (loaders.Length > 0) AddMeta(string.Join(" / ", loaders));
        else if (hit.Versions.Length > 0)
            AddMeta("支持 " + string.Join("、", hit.Versions.Take(3)) + (hit.Versions.Length > 3 ? " 等" : ""));
        else AddMeta("支持全版本");
        AddMeta("↓ " + ModCommunity.Human(hit.Downloads));
        AddMeta("↑ " + ModCommunity.Ago(hit.Updated));
        AddMeta(ModCurseForge.IsCurseForge(hit.Id) ? "CurseForge" : "Modrinth");

        var texts = new StackPanel
        {
            Spacing = 3,
            Margin = new Thickness(12, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var headRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        headRow.Children.Add(titleRow);
        headRow.Children.Add(chips);
        texts.Children.Add(headRow);
        texts.Children.Add(desc);
        texts.Children.Add(meta);

        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M3 2l4 4-4 4"),
            Width = 9,
            Height = 9,
            Stretch = Stretch.Uniform,
            Stroke = Res("QaMutedBrush") as IBrush,
            StrokeThickness = 1.7,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 10, 0),
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(chevron, 2);
        grid.Children.Add(iconBox);
        grid.Children.Add(texts);
        grid.Children.Add(chevron);

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(10, 9),
            CornerRadius = new CornerRadius(9),
            Background = Brushes.Transparent,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        row.PointerEntered += (_, _) => row.Background = Res("QaHoverBrush") as IBrush;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            _ = OpenDetailAsync(hit);
        };
        return row;
    }


    private static string LoaderLabel(string loader) => (loader ?? "").ToLowerInvariant() switch
    {
        "minecraft" => "原版",
        "liteloader" => "LiteLoader",
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "quilt" => "Quilt",
        "iris" => "Iris",
        "optifine" => "OptiFine",
        "canvas" => "Canvas",
        "datapack" => "数据包",
        _ => loader,
    };

    private static string ShortPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    private async Task LoadIconAsync(Image image, string url)
    {
        if (IconCache.TryGetValue(url, out var cached))
        {
            image.Source = cached;
            return;
        }

        try
        {
            var bytes = await _services.Http.GetByteArrayAsync(url).ConfigureAwait(true);
            using var ms = new System.IO.MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            IconCache[url] = bmp;
            image.Source = bmp;
        }
        catch
        {
            IconCache[url] = null;
            image.Source = null;
        }
    }

    // ───────────────────────── 详情页 ─────────────────────────

    private CommunityHit? _detailHit;
    private readonly List<CommunityFile> _detailFiles = new();
    private readonly Dictionary<string, string> _depTitles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CommunityHit> _depHits = new(StringComparer.Ordinal);
    private readonly Stack<CommunityHit> _detailBack = new();
    private string _detailKind = "mods";
    private string _detailVersion = "";
    private string _detailSeries = "";
    private string _detailLoader = "";
    private readonly HashSet<string> _openGroups = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _openTypes = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _detailCts;

    /// <summary>点列表里的项目 → 打开它的详情（PCL 的「资源下载」卡片）。</summary>
    private async Task OpenDetailAsync(CommunityHit hit, bool remember = true)
    {
        if (remember && _detailHit is { } current && current.Id != hit.Id) _detailBack.Push(current);

        _detailHit = hit;
        _detailKind = ModCommunity.KindOf(hit.ProjectType) is { Length: > 0 } k ? k : _kind;
        _detailVersion = "";
        _detailSeries = "";
        _detailLoader = "";
        _openGroups.Clear();
        _openTypes.Clear();
        _loaderInit = false;
        _autoOpenVersion = "";
        _detailCts?.Cancel();
        _detailCts = new CancellationTokenSource();
        var ct = _detailCts.Token;

        this.FindControl<Grid>("ListPane")!.IsVisible = false;
        this.FindControl<Grid>("DetailPane")!.IsVisible = true;

        this.FindControl<TextBlock>("DetailCrumb")!.Text = $"← 资源下载 · {KindName(_detailKind)}";
        (this.FindControl<Button>("BackButton")!.Content as TextBlock)!.Text =
            _detailBack.Count > 0 ? "‹ 返回" : "‹ 返回列表";
        this.FindControl<TextBlock>("DetailTitle")!.Text = hit.Title;
        this.FindControl<TextBlock>("DetailDesc")!.Text = hit.Description;

        var icon = this.FindControl<Image>("DetailIcon")!;
        icon.Source = null;
        if (!string.IsNullOrEmpty(hit.IconUrl)) _ = LoadIconAsync(icon, hit.IconUrl);

        BuildDetailChips(hit);
        BuildDetailMeta(hit);
        BuildDetailActions(hit);

        var body = this.FindControl<StackPanel>("DetailBody")!;
        body.Children.Clear();
        var status = this.FindControl<TextBlock>("DetailStatus")!;
        status.Text = $"正在读取 {hit.Title} 的版本列表…";

        _detailFiles.Clear();

        // CurseForge 的大项目（Entity Culling 就有 1022 个文件）分页拉要几秒，
        // 这里先把第一页渲染出来，剩下的版本在后台补齐，别让人对着空面板等
        void ShowPartial(List<CommunityFile> partial, int total)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested || _detailHit?.Id != hit.Id) return;
                _detailFiles.Clear();
                _detailFiles.AddRange(partial);
                BuildDetailFilters();
                RenderDetail();
                status.Text = total > partial.Count
                    ? $"已加载 {partial.Count} / {total} 个版本，正在后台补齐…（点版本行先选保存位置）"
                    : $"共 {partial.Count} 个版本文件。点版本行先选保存位置；按住 ⌥ 点可直接装进当前实例。";
            });
        }

        var files = ModCurseForge.IsCurseForge(hit.Id)
            ? await ModCurseForge.FilesAsync(hit.Id, "", "", ct, ShowPartial).ConfigureAwait(true)
            : await ModCommunity.FilesAsync(hit.Id, ct).ConfigureAwait(true);
        if (ct.IsCancellationRequested) return;
        _detailFiles.Clear();
        _detailFiles.AddRange(files);

        if (_detailFiles.Count == 0)
        {
            status.Text = "没拿到版本列表：可能网络不通，或这个项目没有发布文件。";
            return;
        }

        var ids = _detailFiles.SelectMany(f => f.RequiredProjectIds).Distinct().ToArray();
        _depTitles.Clear();
        _depHits.Clear();
        var deps = ids.Length > 0 && ids.All(ModCurseForge.IsCurseForge)
            ? await ModCurseForge.ProjectsAsync(ids, ct).ConfigureAwait(true)
            : await ModCommunity.ProjectsAsync(ids, ct).ConfigureAwait(true);
        foreach (var dep in deps)
        {
            if (dep.Id.Length == 0) continue;
            _depHits[dep.Id] = dep;
            _depTitles[dep.Id] = dep.Title;
        }
        if (ct.IsCancellationRequested) return;

        var preferred = _services.Config.SelectedVersion;
        var first = _detailFiles.FirstOrDefault(f => f.GameVersions.Contains(preferred)) ?? _detailFiles[0];
        if (first.GameVersions.Length > 0) _openGroups.Add(first.GameVersions[0]);
        _openGroups.Add("__selected");   // 「所选版本」一开始就展开，一眼看到能装的那个

        BuildDetailFilters();
        RenderDetail();
        status.Text = $"共 {_detailFiles.Count} 个版本文件。点版本行先选保存位置（默认落在当前实例的对应目录）；按住 ⌥ 点可直接装进实例。";
    }

    private void BuildDetailChips(CommunityHit hit)
    {
        var chips = this.FindControl<StackPanel>("DetailChips")!;
        chips.Children.Clear();
        var loaderNames = new HashSet<string>(hit.Loaders, StringComparer.OrdinalIgnoreCase) { "minecraft" };
        foreach (var cat in hit.Categories.Where(c => !loaderNames.Contains(c)
                                                       && !c.Equals(hit.ProjectType, StringComparison.OrdinalIgnoreCase)
                                                       && !c.Equals("datapack", StringComparison.OrdinalIgnoreCase)).Take(3))
        {
            chips.Children.Add(new Border
            {
                Background = Res("QaSurface2Brush") as IBrush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = ModCommunity.CategoryLabel(cat),
                    FontSize = 10.5,
                    Classes = { "dim" },
                },
            });
        }
    }

    private void BuildDetailMeta(CommunityHit hit)
    {
        var meta = this.FindControl<StackPanel>("DetailMeta")!;
        meta.Children.Clear();
        void Add(string text)
        {
            meta.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Classes = { "dim" },
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        var loaders = hit.Loaders.Where(l => !string.Equals(l, "minecraft", StringComparison.OrdinalIgnoreCase))
            .Select(LoaderLabel).Distinct().Take(3).ToArray();
        if (loaders.Length > 0) Add(string.Join(" / ", loaders));
        Add("↓ " + ModCommunity.Human(hit.Downloads));
        Add("↑ " + ModCommunity.Ago(hit.Updated));
        Add(ModCurseForge.IsCurseForge(hit.Id) ? "CurseForge" : "Modrinth");
    }

    private void BuildDetailActions(CommunityHit hit)
    {
        var host = this.FindControl<StackPanel>("DetailActions")!;
        host.Children.Clear();

        var webUrl = ModCurseForge.IsCurseForge(hit.Id)
            ? ModCurseForge.WebUrl(_detailKind, hit.Slug)
            : $"https://modrinth.com/{ModCommunity.ProjectType(_detailKind)}/{hit.Slug}";

        host.Children.Add(SmallAction(ModCurseForge.IsCurseForge(hit.Id) ? "CurseForge 页面" : "Modrinth 页面", () =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(webUrl) { UseShellExecute = true });
            }
            catch
            {
                // 打不开就算了
            }
        }));

        host.Children.Add(SmallAction("复制名称", async () =>
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard is { } cb) await cb.SetTextAsync(hit.Title);
            this.FindControl<TextBlock>("DetailStatus")!.Text = $"已复制名称：{hit.Title}";
        }));

        host.Children.Add(SmallAction("复制链接", async () =>
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard is { } cb) await cb.SetTextAsync(webUrl);
            this.FindControl<TextBlock>("DetailStatus")!.Text = "已复制链接到剪贴板。";
        }));
    }

    private Button SmallAction(string text, Action onClick)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = text, FontSize = 12 },
            Theme = Res("QaButton") as ControlTheme,
            Height = 28,
            Padding = new Thickness(10, 0),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>只收「26.4.1 / 26.4 / 1.21」这种点分数字版本，25w14a 之类的周快照不进筛选。</summary>
    private static bool IsMajorVersion(string v)
    {
        if (string.IsNullOrEmpty(v)) return false;
        var dot = false;
        foreach (var c in v)
        {
            if (c == '.') { dot = true; continue; }
            if (!char.IsDigit(c)) return false;
        }
        return dot;
    }

    /// <summary>版本所属的「系列」：1.21.1 → 1.21，26.4.1 → 26.X（新命名按年份分系列）。</summary>
    private static string SeriesOf(string version)
    {
        var s = MajorOf(version);
        var parts = s.Split('.');
        if (parts.Length == 0 || parts[0].Length == 0) return s;
        if (parts[0] == "1" && parts.Length >= 2) return "1." + parts[1];
        return parts[0] + ".X";
    }

    /// <summary>把 26.4-rc-2 / 26.4-snapshot-8 这类预发布并到 26.4 这一档，归组后再出筛选项。</summary>
    private static string MajorOf(string version)
    {
        var s = (version ?? "").Trim();
        var dash = s.IndexOf('-');
        if (dash > 0) s = s[..dash];
        return s.Trim();
    }

    private void BuildDetailFilters()
    {
        // 只收点分大版本（26.4.1 / 1.21.1），rc、周快照不进筛选
        var versions = _detailFiles.SelectMany(f => f.GameVersions)
            .Select(MajorOf)
            .Where(IsMajorVersion)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        versions.Sort((a, b) => VersionRank(a).CompareTo(VersionRank(b)));

        // 第一级：系列（26.X / 1.21 / 1.20 / 1.19 …）
        var series = versions
            .GroupBy(SeriesOf, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Key: g.Key, Rank: g.Min(VersionRank)))
            .OrderBy(x => x.Rank)
            .Select(x => x.Key)
            .ToList();

        var vHost = this.FindControl<WrapPanel>("DetailVersionChips")!;
        vHost.Children.Clear();
        vHost.Children.Add(DetailChip("全部版本", _detailSeries.Length == 0 && _detailVersion.Length == 0, () =>
        {
            _detailSeries = "";
            _detailVersion = "";
            _autoOpenFirst = false;
            BuildDetailFilters();
            RenderDetail();
        }));
        foreach (var key in series)
        {
            var id = key;
            vHost.Children.Add(DetailChip(id, string.Equals(_detailSeries, id, StringComparison.OrdinalIgnoreCase), () =>
            {
                _detailSeries = string.Equals(_detailSeries, id, StringComparison.OrdinalIgnoreCase) ? "" : id;
                _detailVersion = "";
                _autoOpenFirst = _detailSeries.Length > 0;
                BuildDetailFilters();
                RenderDetail();
            }));
        }

        // 第二级：选中系列后，列出这个系列里的具体版本（26.X → 26.1 26.2 …；1.21 → 1.21 1.21.1 …）
        var subHost = this.FindControl<WrapPanel>("DetailSubVersionChips")!;
        subHost.Children.Clear();
        if (_detailSeries.Length > 0)
        {
            var inSeries = versions
                .Where(v => string.Equals(SeriesOf(v), _detailSeries, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (inSeries.Count > 1)
            {
                subHost.Children.Add(DetailChip("该系列全部", _detailVersion.Length == 0, () =>
                {
                    _detailVersion = "";
                    _autoOpenFirst = true;
                    BuildDetailFilters();
                    RenderDetail();
                }));
                foreach (var v in inSeries)
                {
                    var id = v;
                    subHost.Children.Add(DetailChip(v, string.Equals(_detailVersion, id, StringComparison.OrdinalIgnoreCase), () =>
                    {
                        _detailVersion = id;
                        _autoOpenVersion = id;
                        _openGroups.Add(id);
                        BuildDetailFilters();
                        RenderDetail();
                    }));
                }
            }
        }

        var loaders = _detailFiles.SelectMany(f => f.Loaders).Where(l => l != "minecraft").Distinct().ToList();
        var lHost = this.FindControl<WrapPanel>("DetailLoaderChips")!;
        lHost.Children.Clear();
        if (loaders.Count > 1)
        {
            lHost.Children.Add(DetailChip("全部加载器", _detailLoader.Length == 0, () =>
            {
                _detailLoader = "";
                BuildDetailFilters();
                RenderDetail();
            }));
            foreach (var l in loaders)
            {
                var id = l;
                lHost.Children.Add(DetailChip(LoaderLabel(l), string.Equals(_detailLoader, id, StringComparison.OrdinalIgnoreCase), () =>
                {
                    _detailLoader = id;
                    BuildDetailFilters();
                    RenderDetail();
                }));
            }
        }
    }

    private int VersionRank(string version)
    {
        var major = MajorOf(version);
        for (var i = 0; i < _versions.Count; i++)
            if (string.Equals(MajorOf(_versions[i].Id), major, StringComparison.OrdinalIgnoreCase)) return i;
        return 1000;
    }

    private Button DetailChip(string text, bool active, Action onClick)
    {
        var b = new Button
        {
            Content = new TextBlock
            {
                Text = text,
                FontSize = 12,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Theme = Res(active ? "QaPrimaryButton" : "QaButton") as ControlTheme,
            Height = 27,
            Padding = new Thickness(11, 0),
            Margin = new Thickness(0, 0, 6, 5),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private readonly HashSet<string> _openLoaders = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaderInit;
    private string _autoOpenVersion = "";
    private bool _autoOpenFirst;

    /// <summary>展开一个大版本，并把它下面的加载器一起摊开（照 PCL：点开就是内容，不再多点一次）。</summary>
    private void OpenMajorLoaders(string major, IEnumerable<CommunityFile> items)
    {
        _openGroups.Add(major);
        foreach (var f in items)
        {
            var loader = PrimaryLoader(f);
            _openLoaders.Add(major + "|" + loader);
            _openTypes.Add(major + "|" + loader + "|" + TypeKey(f.VersionType));
        }
    }

    /// <summary>一条文件归属的加载器（多加载器时取第一个非原版的）。</summary>
    private static string PrimaryLoader(CommunityFile f)
    {
        foreach (var l in f.Loaders)
            if (!string.Equals(l, "minecraft", StringComparison.OrdinalIgnoreCase)) return l.ToLowerInvariant();
        return f.Loaders.Length > 0 ? f.Loaders[0].ToLowerInvariant() : "minecraft";
    }

    private static int LoaderRank(string id) => (id ?? "").ToLowerInvariant() switch
    {
        "fabric" => 0,
        "neoforge" => 1,
        "forge" => 2,
        "quilt" => 3,
        "liteloader" => 4,
        "rift" => 5,
        "minecraft" => 9,
        _ => 8,
    };

    private static string TypeKey(string t) => (t ?? "").ToLowerInvariant() switch
    {
        "beta" => "beta",
        "alpha" => "alpha",
        _ => "release",
    };

    private static string TypeLabel(string key) => key switch
    {
        "beta" => "测试版",
        "alpha" => "预览版",
        _ => "正式版",
    };

    /// <summary>折叠箭头（展开朝上、收起朝下）。</summary>
    private static Avalonia.Controls.Shapes.Path Chevron(bool open)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(open ? "M2 6l4 -4 4 4" : "M2 4l4 4 4 -4"),
            Width = 10,
            Height = 10,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.7,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 12, 0),
        };
        path.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty,
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("QaMutedBrush"));
        return path;
    }

    // ── 详情列表的三层结构（照 PCL：大版本 → 加载器 → 版本类型 → 文件） ──

    /// <summary>一级：大版本行（整行可点，右侧箭头，底部一条细分隔线）。</summary>
    private Control MakeMajorHeader(string major, bool open, Action onToggle)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 46 };
        grid.Children.Add(new TextBlock
        {
            Text = major,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var chev = Chevron(open);
        Grid.SetColumn(chev, 1);
        grid.Children.Add(chev);

        var row = new Button
        {
            Content = grid,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        row.Click += (_, _) => onToggle();

        var line = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = row,
        };
        line.Bind(Border.BorderBrushProperty,
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("QaLineBrush"));
        return line;
    }

    /// <summary>二级：加载器行（缩进显示「Fabric 3 个版本」）。</summary>
    private Control MakeLoaderHeader(string loader, int count, bool open, Action onToggle)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 42 };
        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(30, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var lk = (loader ?? "").ToLowerInvariant();
        if (lk is "fabric" or "forge" or "neoforge" or "optifine")
            left.Children.Add(ModIcons.Make(ModIcons.LoaderSmallFor(lk), 18, crisp: true));
        left.Children.Add(new TextBlock
        {
            Text = LoaderLabel(loader),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(new TextBlock
        {
            Text = $"{count} 个版本",
            FontSize = 11.5,
            Classes = { "dim" },
            VerticalAlignment = VerticalAlignment.Center,
        });
        grid.Children.Add(left);
        var chev = Chevron(open);
        Grid.SetColumn(chev, 1);
        grid.Children.Add(chev);

        var row = new Button
        {
            Content = grid,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        row.Click += (_, _) => onToggle();
        return row;
    }

    /// <summary>三级：版本类型行（正式版 / 测试版 / 预览版），单独可折叠。</summary>
    private static Control MakeTypeHeader(string key, int count, bool open, Action onToggle)
    {
        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(46, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = new TextBlock
        {
            Text = $"{TypeLabel(key)} ({count})",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.Bind(TextBlock.ForegroundProperty,
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(
                key == "release" ? "QaOkBrush" : "QaMutedBrush"));
        line.Children.Add(text);

        var caret = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(open ? "M1 2l4 4 4 -4" : "M2 1l4 4 -4 4"),
            Width = 7,
            Height = 7,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 0),
        };
        caret.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty,
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(
                key == "release" ? "QaOkBrush" : "QaMutedBrush"));
        line.Children.Add(caret);

        var row = new Button
        {
            Content = line,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        row.Click += (_, _) => onToggle();
        return row;
    }

    private void RenderDetail()
    {
        var body = this.FindControl<StackPanel>("DetailBody")!;
        body.Children.Clear();

        var files = _detailFiles.AsEnumerable();
        if (_detailSeries.Length > 0)
            files = files.Where(f => f.GameVersions.Any(g => string.Equals(SeriesOf(g), _detailSeries, StringComparison.OrdinalIgnoreCase)));
        if (_detailVersion.Length > 0)
            files = files.Where(f => f.GameVersions.Any(g => string.Equals(MajorOf(g), _detailVersion, StringComparison.OrdinalIgnoreCase)));
        if (_detailLoader.Length > 0)
            files = files.Where(f => f.Loaders.Contains(_detailLoader, StringComparer.OrdinalIgnoreCase));

        var list = files.ToList();
        if (list.Count == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "这个筛选下没有文件，换个版本或加载器试试。",
                Classes = { "dim" },
                Margin = new Thickness(10, 20, 0, 20),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            return;
        }

        // ── PCL 的「所选版本」：当前实例的 MC 版本 + 加载器下的**全部**文件，
        //    同一个加载器同一个游戏版本往往发了多个文件（不同构建），以前只取最新那条是 bug ──
        var instMc = ModInstance.MinecraftVersion(_services.Config);
        var instLoader = ModInstance.LoaderKind(_services.Config);
        if (instMc.Length > 0)
        {
            var bests = list
                .Where(f => f.GameVersions.Any(g =>
                    string.Equals(g, instMc, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(MajorOf(g), instMc, StringComparison.OrdinalIgnoreCase)))
                .Where(f => instLoader is "" or "none" || f.Loaders.Contains(instLoader, StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(f => f.Published)
                .ToList();
            if (bests.Count > 0)
            {
                var loaderText = instLoader is "" or "none" ? "原版" : LoaderLabel(instLoader);
                var open = _openGroups.Contains("__selected");
                var panel = new StackPanel { Spacing = 0 };
                panel.Children.Add(MakeSelectedHeader($"所选版本：{loaderText} {instMc}（{bests.Count} 个文件）", open, () =>
                {
                    if (!_openGroups.Remove("__selected")) _openGroups.Add("__selected");
                    RenderDetail();
                }));
                if (open)
                {
                    var inner = new StackPanel { Spacing = 0 };
                    foreach (var f in bests)
                    {
                        inner.Children.Add(new Border
                        {
                            Margin = new Thickness(10, 0, 10, 4),
                            Child = MakeFileRow(f),
                        });
                    }
                    panel.Children.Add(inner);
                }
                body.Children.Add(panel);
            }
        }

        // ── 必要前置资源：放在版本列表上方，跟 PCL 一样先看前置再挑文件 ──
        var depIds = list.SelectMany(f => f.RequiredProjectIds).Distinct().ToArray();
        if (depIds.Length > 0)
        {
            var cards = depIds
                .Select(id => _depHits.TryGetValue(id, out var dep) ? dep : null)
                .Where(dep => dep is not null)
                .Select(dep => dep!)
                .ToList();
            if (cards.Count > 0)
            {
                body.Children.Add(SectionLabel($"必要前置资源（{cards.Count}）"));
                foreach (var dep in cards) body.Children.Add(MakeDepCard(dep));
                body.Children.Add(new Border { Height = 8 });
            }
        }

        // 一级分组：按大版本（26.4-rc-2 / 26.4-snapshot-8 都归到 26.4）
        var groups = new List<(string Key, List<CommunityFile> Items)>();
        foreach (var f in list)
        {
            var key = _detailVersion.Length > 0
                ? _detailVersion
                : (f.GameVersions.Length > 0 && MajorOf(f.GameVersions[0]).Length > 0 ? MajorOf(f.GameVersions[0]) : "未标注版本");
            var slot = groups.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));
            if (slot.Items is null)
            {
                slot = (key, new List<CommunityFile>());
                groups.Add(slot);
            }
            slot.Items.Add(f);
        }
        groups.Sort((a, b) => VersionRank(a.Key).CompareTo(VersionRank(b.Key)));

        // 首次进来把第一个大版本的加载器都摊开，让人一眼看到文件
        if (!_loaderInit && groups.Count > 0)
        {
            _loaderInit = true;
            OpenMajorLoaders(groups[0].Key, groups[0].Items);
        }

        // 刚点了某个系列 chip：先把第一组摊开，别让人对着一排收起的行发呆
        if (_autoOpenFirst)
        {
            _autoOpenFirst = false;
            if (groups.Count > 0) OpenMajorLoaders(groups[0].Key, groups[0].Items);
        }

        // 刚点了某个版本 chip：这一次把它下面的加载器都摊开
        if (_autoOpenVersion.Length > 0)
        {
            var want = _autoOpenVersion;
            _autoOpenVersion = "";
            var grp = groups.FirstOrDefault(g => string.Equals(g.Key, want, StringComparison.OrdinalIgnoreCase));
            if (grp.Items is not null) OpenMajorLoaders(grp.Key, grp.Items);
        }

        foreach (var (major, items) in groups)
        {
            var open = _openGroups.Contains(major);
            var panel = new StackPanel { Spacing = 0 };
            var majorCopy = major;

            panel.Children.Add(MakeMajorHeader(major, open, () =>
            {
                if (_openGroups.Remove(majorCopy))
                {
                    RenderDetail();
                    return;
                }
                OpenMajorLoaders(majorCopy, items);
                RenderDetail();
            }));

            if (!open)
            {
                body.Children.Add(panel);
                continue;
            }

            // 二级分组：加载器
            var byLoader = new List<(string Loader, List<CommunityFile> Items)>();
            foreach (var f in items)
            {
                var loader = PrimaryLoader(f);
                var slot = byLoader.FirstOrDefault(g => string.Equals(g.Loader, loader, StringComparison.OrdinalIgnoreCase));
                if (slot.Items is null)
                {
                    slot = (loader, new List<CommunityFile>());
                    byLoader.Add(slot);
                }
                slot.Items.Add(f);
            }
            byLoader.Sort((a, b) => LoaderRank(a.Loader).CompareTo(LoaderRank(b.Loader)));

            foreach (var (loader, loaderFiles) in byLoader)
            {
                var lkey = major + "|" + loader;
                var lopen = _openLoaders.Contains(lkey);
                var lkeyCopy = lkey;

                panel.Children.Add(MakeLoaderHeader(loader, loaderFiles.Count, lopen, () =>
                {
                    if (_openLoaders.Remove(lkeyCopy))
                    {
                        RenderDetail();
                        return;
                    }
                    _openLoaders.Add(lkeyCopy);
                    foreach (var tf in loaderFiles) _openTypes.Add(lkeyCopy + "|" + TypeKey(tf.VersionType));
                    RenderDetail();
                }));

                if (!lopen) continue;

                // 三级分组：版本类型（正式版优先，逐组可折叠）
                foreach (var typeKey in new[] { "release", "beta", "alpha" })
                {
                    var typed = loaderFiles.Where(f => TypeKey(f.VersionType) == typeKey).ToList();
                    if (typed.Count == 0) continue;
                    var tkey = lkey + "|" + typeKey;
                    var topen = _openTypes.Contains(tkey);
                    var tkeyCopy = tkey;
                    panel.Children.Add(MakeTypeHeader(typeKey, typed.Count, topen, () =>
                    {
                        if (!_openTypes.Remove(tkeyCopy)) _openTypes.Add(tkeyCopy);
                        RenderDetail();
                    }));
                    if (!topen) continue;
                    foreach (var file in typed)
                        panel.Children.Add(new Border
                        {
                            Margin = new Thickness(34, 0, 0, 0),
                            Child = MakeFileRow(file),
                        });
                }
            }

            body.Children.Add(panel);
        }
    }

    private static Control SectionLabel(string text) => new TextBlock
    {
        Text = text,
        FontSize = 11.5,
        Classes = { "dim" },
        Margin = new Thickness(10, 10, 0, 4),
    };

    /// <summary>「所选版本」行：PCL 详情页顶部那条高亮折叠行，装的是当前实例真正能用的文件。</summary>
    private Control MakeSelectedHeader(string text, bool open, Action onToggle)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 42 };
        grid.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var chev = Chevron(open);
        Grid.SetColumn(chev, 1);
        grid.Children.Add(chev);

        var row = new Button
        {
            Content = grid,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        row.Click += (_, _) => onToggle();

        return new Border
        {
            Margin = new Thickness(4, 6, 4, 2),
            CornerRadius = new CornerRadius(8),
            Background = Res("QaSurface2Brush") as IBrush,
            BorderBrush = Res("QaLineBrush") as IBrush,
            BorderThickness = new Thickness(1),
            Child = row,
        };
    }

    /// <summary>「必要前置资源」卡片：点进去看这个前置库自己的详情。</summary>
    private Control MakeDepCard(CommunityHit dep)
    {
        var icon = new Image { Stretch = Stretch.UniformToFill };
        if (!string.IsNullOrEmpty(dep.IconUrl)) _ = LoadIconAsync(icon, dep.IconUrl);
        var iconBox = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon,
        };

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var nameLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        nameLine.Children.Add(new TextBlock
        {
            Text = dep.Title,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (dep.Loaders.Length > 0)
        {
            var loaders = dep.Loaders.Where(l => !string.Equals(l, "minecraft", StringComparison.OrdinalIgnoreCase))
                .Select(LoaderLabel).Distinct().Take(2).ToArray();
            if (loaders.Length > 0)
                nameLine.Children.Add(new TextBlock
                {
                    Text = string.Join(" / ", loaders),
                    FontSize = 10.5,
                    Classes = { "dim" },
                    VerticalAlignment = VerticalAlignment.Center,
                });
        }
        text.Children.Add(nameLine);
        if (!string.IsNullOrEmpty(dep.Description))
            text.Children.Add(new TextBlock
            {
                Text = dep.Description,
                FontSize = 11,
                Classes = { "dim" },
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });

        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M3 2l4 4-4 4"),
            Width = 8,
            Height = 8,
            Stretch = Stretch.Uniform,
            Stroke = Res("QaMutedBrush") as IBrush,
            StrokeThickness = 1.7,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(arrow, 2);
        grid.Children.Add(iconBox);
        grid.Children.Add(text);
        grid.Children.Add(arrow);

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(10, 8),
            Margin = new Thickness(6, 0, 6, 0),
            CornerRadius = new CornerRadius(7),
            Background = Res("QaSurfaceBrush") as IBrush,
            BorderBrush = Res("QaLineBrush") as IBrush,
            BorderThickness = new Thickness(1),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        row.PointerEntered += (_, _) => row.Background = Res("QaHoverBrush") as IBrush;
        row.PointerExited += (_, _) => row.Background = Res("QaSurfaceBrush") as IBrush;
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            _ = OpenDetailAsync(dep);
        };
        return row;
    }

    private Control MakeFileRow(CommunityFile file)
    {
        // 行首图标：取 PCL 素材 ReleaseTypes 的 R / B / A 标记，按 version_type 映射
        var versionIcon = ModIcons.Make(ModIcons.ReleaseTypeFor(file.VersionType), 24);

        var title = new StackPanel { Spacing = 3, Margin = new Thickness(9, 0, 0, 0) };

        // 第一行：[游戏版本] 版本名（PCL 的写法）
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        if (file.GameVersions.Length > 0)
        {
            titleLine.Children.Add(new TextBlock
            {
                Text = "[" + MajorOf(file.GameVersions[0]) + "]",
                FontSize = 12,
                Classes = { "dim" },
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        titleLine.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(file.Name) ? file.VersionNumber : file.Name,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        });
        title.Children.Add(titleLine);

        // 第二行：文件名 | 游戏版本 a、b | 下载 N 次 | 更新于 X
        var bits = new List<string> { file.FileName };
        if (file.GameVersions.Length > 0)
        {
            // 只列大版本（26.4-rc-2 / 26.4-snapshot-8 都折到 26.4），最多三个，超出用省略号
            var majors = file.GameVersions.Select(MajorOf)
                .Where(v => v.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (majors.Count > 0)
                bits.Add("游戏版本 " + string.Join("、", majors.Take(3)) + (majors.Count > 3 ? " 等" : ""));
        }
        if (file.Downloads > 0) bits.Add("下载 " + ModCommunity.Human(file.Downloads) + " 次");
        if (file.Size > 0) bits.Add(ModCommunity.Size(file.Size));
        var ago = ModCommunity.AgoLong(file.Published);
        if (ago.Length > 0) bits.Add("更新于 " + ago);
        title.Children.Add(new TextBlock
        {
            Text = string.Join("  |  ", bits),
            FontSize = 11,
            Classes = { "dim" },
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });

        if (file.RequiredProjectIds.Length > 0)
        {
            var names = file.RequiredProjectIds
                .Select(id => _depTitles.TryGetValue(id, out var n) ? n : "未知项目")
                .Distinct().Take(3);
            title.Children.Add(new TextBlock
            {
                Text = "必要前置：" + string.Join("、", names),
                FontSize = 11,
                Classes = { "dim" },
            });
        }

        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M3 2l4 4-4 4"),
            Width = 8,
            Height = 8,
            Stretch = Stretch.Uniform,
            Stroke = Res("QaMutedBrush") as IBrush,
            StrokeThickness = 1.7,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 4, 0),
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(versionIcon, 0);
        Grid.SetColumn(title, 1);
        Grid.SetColumn(arrow, 2);
        grid.Children.Add(versionIcon);
        grid.Children.Add(title);
        grid.Children.Add(arrow);

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(7),
            Background = Brushes.Transparent,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        row.PointerEntered += (_, _) => row.Background = Res("QaHoverBrush") as IBrush;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;

        var menu = new ContextMenu();
        var toInstance = new MenuItem { Header = "下载到当前实例" };
        toInstance.Click += (_, _) => _ = SaveAndDownloadAsync(file);
        var saveAs = new MenuItem { Header = "选择保存位置…" };
        saveAs.Click += (_, _) => _ = SaveAndDownloadAsync(file, true);
        menu.Items.Add(toInstance);
        menu.Items.Add(saveAs);
        row.ContextMenu = menu;

        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            // 右键（或 Ctrl+点）弹菜单：下载到实例 / 另存为
            if (props.IsRightButtonPressed) { menu.Open(row); e.Handled = true; return; }
            if (!props.IsLeftButtonPressed) return;
            // 普通点 = 先弹「选择保存位置」（跟 PCL 点版本行一样）；按住 ⌥ 点 = 不问，直接进当前实例
            var askWhere = !e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt);
            _ = SaveAndDownloadAsync(file, askWhere);
        };
        return row;
    }

    /// <summary>通知里说清楚放哪了：进了当前实例就照旧说「已放进当前实例」，另存到别处就说目录。</summary>
    private static string WhereSaved(string savedPath, string instanceDir)
    {
        try
        {
            var a = System.IO.Path.GetFullPath(System.IO.Path.GetDirectoryName(savedPath) ?? "");
            var b = System.IO.Path.GetFullPath(instanceDir).TrimEnd('/');
            if (string.Equals(a.TrimEnd('/'), b, StringComparison.OrdinalIgnoreCase))
                return "已放进当前实例";
            return "已保存到 " + ShortPath(a);
        }
        catch
        {
            return "已下载";
        }
    }

    /// <summary>浮出「另存为」卡片，用户确认后给完整路径；取消给 null。</summary>
    private Task<string?> AskSaveAsAsync(CommunityFile file, string defaultDir)
    {
        var shell = WinMain.Current;
        if (shell is null) return Task.FromResult<string?>(null);

        // macOS / Windows：直接用系统原生「保存」对话框，不再浮出自绘卡片。
        // Available=false 只在面板起不来时才发生，那种情况退回自绘卡片兜底。
        if (NativeDialogs.Supported)
        {
            var types = _detailKind == "mods" ? new[] { "jar" } : new[] { "zip" };
            var (available, picked) = NativeDialogs.SaveFile("选择保存位置", SafeName(file.FileName), defaultDir, types);
            if (available) return Task.FromResult(picked);   // picked 为 null = 用户点了取消
        }

        // 注意顺序：必须先关卡片再交结果。否则 await 的续体会在 UI 线程上就地跑起来，
        // 里面下一张卡片刚 Show 出来就被这句 Close 关掉，界面看着像「点了没反应」
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var card = new PageSaveAs();
        card.Setup(defaultDir, SafeName(file.FileName));
        card.Completed += picked =>
        {
            shell.CloseBuiltinModal();
            tcs.TrySetResult(picked);
        };
        shell.ShowBuiltinModal(card);
        return tcs.Task;
    }

    /// <summary>
    /// 点版本行（PCL 的做法）：先弹保存位置，默认落在当前实例的对应目录；
    /// 保存路径定了以后，如果这个模组还有必需前置，再浮出确认卡片问怎么装。
    /// </summary>
    private async Task SaveAndDownloadAsync(CommunityFile file, bool askWhere = true)
    {
        var status = this.FindControl<TextBlock>("DetailStatus")!;
        var dir = System.IO.Path.Combine(ModInstance.Current(_services.Config), ModCommunity.TargetDir(_detailKind));
        var savedOverwrite = false;

        // 默认跟 PCL 一样：点版本行先弹「选择保存位置」，位置默认就落在当前实例的对应目录，
        // 直接点「保存」= 存进实例；想丢桌面/下载/别处就换一下。按住 ⌥ 点这一行可以不问直接进实例。
        string path;
        try
        {
            if (askWhere)
            {
                var picked = await AskSaveAsAsync(file, dir).ConfigureAwait(true);
                if (picked is null)
                {
                    status.Text = "已取消保存。";
                    return;
                }

                var pickedDir = System.IO.Path.GetDirectoryName(picked) ?? "";
                if (SameDir(pickedDir, dir))
                {
                    // 选了「当前实例目录」就等于安装：同版本覆盖、别的版本另存
                    System.IO.Directory.CreateDirectory(dir);
                    path = InstallTarget(dir, System.IO.Path.GetFileName(picked), out savedOverwrite);
                }
                else
                {
                    path = UniquePath(picked);
                    var parent = System.IO.Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(parent)) System.IO.Directory.CreateDirectory(parent);
                }
            }
            else
            {
                System.IO.Directory.CreateDirectory(dir);
                path = InstallTarget(dir, file.FileName, out savedOverwrite);
            }
        }
        catch (Exception ex)
        {
            status.Text = "创建目录失败：" + ex.Message;
            return;
        }

        // 本体之外的前置：只对「模组/光影/资源包」这类需要依赖的东西问一次
        var depIds = file.RequiredProjectIds;
        var installDeps = false;
        if (depIds.Length > 0)
        {
            var mc = ModInstance.MinecraftVersion(_services.Config);
            var loader = ModInstance.LoaderKind(_services.Config);
            var deps = await DescribeDepsAsync(depIds, mc, loader).ConfigureAwait(true);
            if (deps.Count > 0)
            {
                status.Text = "等你确认前置安装方式…";
                var choice = await AskInstallConfirmAsync(deps).ConfigureAwait(true);
                if (choice == InstallConfirmChoice.Cancel)
                {
                    status.Text = "已取消安装。";
                    return;
                }
                installDeps = choice == InstallConfirmChoice.InstallWithDeps;
            }
        }

        status.Text = $"正在下载 {file.FileName} …";
        var job = ModDownloads.Begin(System.IO.Path.GetFileNameWithoutExtension(file.FileName),
            KindName(_detailKind), file.Size);
        var feed = new Progress<(long Done, long Total)>(t => ModDownloads.ReportBytes(job, t.Done, t.Total));
        var (ok, message) = await ModCommunity.DownloadFileAsync(file, path, default, feed).ConfigureAwait(true);
        ModDownloads.Finish(job, ok, ok ? "下载完成" : message);
        if (!ok)
        {
            status.Text = message;
            ModNotify.Error("下载失败", $"{file.FileName}：{message}");
            return;
        }

        // 世界/地图下下来是 zip，游戏不认压缩包，直接解到 saves/<地图名>/ 才能在存档列表里看到
        if (_detailKind == "world" && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            status.Text = "正在解压到存档目录…";
            var (unpacked, note) = await Task.Run(() => ExtractWorld(path, dir)).ConfigureAwait(true);
            status.Text = unpacked
                ? $"已安装到存档：{ShortPath(note)}（进游戏「单人游戏」里就能看到）"
                : $"已下载到 {ShortPath(path)}，解压失败：{note}";
            ModDownloads.Finish(job, unpacked, unpacked ? "已安装到存档" : note);
            if (unpacked) ModNotify.Success($"{file.FileName} 已安装到存档", "进游戏「单人游戏」就能看到");
            else ModNotify.Error("存档解压失败", note);
            return;
        }

        if (installDeps)
        {
            var mc = ModInstance.MinecraftVersion(_services.Config);
            var loader = ModInstance.LoaderKind(_services.Config);
            status.Text = "正在安装必需前置…";
            ModDownloads.SetStage(job, "正在安装必需前置");
            var (installed, failed) = await InstallDepsAsync(depIds, mc, loader).ConfigureAwait(true);
            var parts = new List<string>();
            if (installed.Count > 0) parts.Add($"已装前置 {installed.Count} 个");
            if (failed.Count > 0) parts.Add($"前置失败 {failed.Count} 个（{string.Join("、", failed)}）");
            status.Text = $"已保存到 {ShortPath(message)}" + (parts.Count > 0 ? "；" + string.Join("，", parts) : "");
            ModNotify.Success($"{System.IO.Path.GetFileName(message)} 下载成功！",
                parts.Count > 0 ? string.Join("，", parts) : WhereSaved(message, dir));
            return;
        }

        status.Text = $"已下载到 {ShortPath(message)}" + (savedOverwrite ? "（覆盖了同版本的旧文件）" : "");
        ModNotify.Success($"{System.IO.Path.GetFileName(message)} 下载成功！",
            savedOverwrite ? "覆盖了同版本的旧文件" : WhereSaved(message, dir));
    }

    /// <summary>
    /// 装进实例时的落盘规则（跟 PCL 一致）：目标目录里已有同名文件 = 同一个版本，直接覆盖；
    /// 版本不一样的文件名也不一样，各存一份，旧的留着不动。
    /// </summary>
    private static bool SameDir(string a, string b)
    {
        try
        {
            return string.Equals(
                System.IO.Path.GetFullPath(a).TrimEnd('/'),
                System.IO.Path.GetFullPath(b).TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string InstallTarget(string dir, string fileName, out bool overwrite)
    {
        var target = System.IO.Path.Combine(dir, SafeName(fileName));
        overwrite = System.IO.File.Exists(target);
        return target;
    }

    /// <summary>文件名里去掉路径分隔符，别让下载跑到别的目录去。</summary>
    private static string SafeName(string name)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length == 0) return "download.jar";
        foreach (var bad in System.IO.Path.GetInvalidFileNameChars()) clean = clean.Replace(bad, '_');
        clean = clean.Replace('/', '_').Replace('\\', '_');
        return clean.Length > 0 ? clean : "download.jar";
    }


    /// <summary>把前置 id 变成卡片上能显示的行（顺便挑好要下的文件）。</summary>
    private async Task<List<InstallConfirmDep>> DescribeDepsAsync(string[] depIds, string mc, string loader)
    {
        var result = new List<InstallConfirmDep>();
        var ldr = loader is "" or "none" ? "" : loader;

        foreach (var id in depIds)
        {
            _depHits.TryGetValue(id, out var hit);
            var title = hit?.Title ?? (_depTitles.TryGetValue(id, out var n) ? n : id);
            var source = ModCurseForge.IsCurseForge(id) ? "CurseForge" : "Modrinth";
            var fileName = "";
            try
            {
                if (ModCurseForge.IsCurseForge(id))
                {
                    var files = await ModCurseForge.FilesAsync(id, mc, ldr).ConfigureAwait(true);
                    var f = files.FirstOrDefault(x => x.Url is { Length: > 0 } && x.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                            ?? files.FirstOrDefault(x => x.Url is { Length: > 0 });
                    fileName = f?.FileName ?? "没有适配当前版本的下载";
                }
                else
                {
                    var picked = await ModCommunity.PickFileAsync(id, "mod", mc, ldr).ConfigureAwait(true)
                                 ?? await ModCommunity.PickFileAsync(id, "mod", mc, "").ConfigureAwait(true);
                    fileName = picked?.FileName ?? "没有适配当前版本的下载";
                }
            }
            catch
            {
                fileName = "读取文件失败";
            }
            result.Add(new InstallConfirmDep(title, source, fileName));
        }

        return result;
    }

    /// <summary>浮出 PCL 那张「安装模组前置确认」卡片，等用户点。</summary>
    private async Task<InstallConfirmChoice> AskInstallConfirmAsync(IReadOnlyList<InstallConfirmDep> deps)
    {
        var shell = WinMain.Current;
        if (shell is null) return InstallConfirmChoice.InstallWithDeps;

        var tcs = new TaskCompletionSource<InstallConfirmChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var card = new PageInstallConfirm();
        card.Setup(_detailHit?.Title ?? "这个模组", deps);
        card.Completed += choice =>
        {
            shell.CloseBuiltinModal();
            tcs.TrySetResult(choice);
        };
        shell.ShowBuiltinModal(card);
        return await tcs.Task.ConfigureAwait(true);
    }

    /// <summary>
    /// 把必需前置装到当前实例的对应目录，返回装上的和没装上的名字。
    /// 每个前置都是**独立的一条下载任务**（进度单独走），下完/失败也各弹各的通知。
    /// 落盘规则：实例里已有同名文件（= 同一个版本）就直接覆盖；版本不同则文件名也不一样，各存一份，不动旧的。
    /// </summary>
    private async Task<(List<string> Installed, List<string> Failed)> InstallDepsAsync(
        string[] depIds, string mc, string loader)
    {
        var installed = new List<string>();
        var failed = new List<string>();
        var root = ModInstance.Current(_services.Config);
        var ldr = loader is "" or "none" ? "" : loader;

        foreach (var id in depIds)
        {
            var title = _depHits.TryGetValue(id, out var hit)
                ? hit.Title
                : (_depTitles.TryGetValue(id, out var n) ? n : id);

            var kind = _depHits.TryGetValue(id, out var h2) ? ModCommunity.KindOf(h2.ProjectType) : "mods";
            if (kind.Length == 0) kind = "mods";
            var dir = System.IO.Path.Combine(root, ModCommunity.TargetDir(kind));
            System.IO.Directory.CreateDirectory(dir);

            var source = ModCurseForge.IsCurseForge(id) ? "CurseForge" : "Modrinth";
            string depUrl = "";
            var depName = "";
            long depSize = 0;
            try
            {
                if (ModCurseForge.IsCurseForge(id))
                {
                    var files = await ModCurseForge.FilesAsync(id, mc, ldr).ConfigureAwait(true);
                    var f = files.FirstOrDefault(x => x.Url is { Length: > 0 } && x.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                            ?? files.FirstOrDefault(x => x.Url is { Length: > 0 });
                    if (f is not null)
                    {
                        depUrl = f.Url;
                        depName = f.FileName;
                        depSize = f.Size;
                    }
                }
                else
                {
                    var picked = await ModCommunity.PickFileAsync(id, "mod", mc, ldr).ConfigureAwait(true)
                                 ?? await ModCommunity.PickFileAsync(id, "mod", mc, "").ConfigureAwait(true);
                    if (picked is not null)
                    {
                        depUrl = picked.Value.Url;
                        depName = picked.Value.FileName;
                    }
                }
            }
            catch
            {
                // 下面按失败处理
            }

            if (depUrl.Length == 0 || depName.Length == 0)
            {
                failed.Add(title);
                ModNotify.Error("前置没有下载到", $"{title}：没找到适配当前游戏版本的文件");
                continue;
            }

            var file = new CommunityFile("", "", "", Array.Empty<string>(), Array.Empty<string>(), depName, depUrl,
                depSize, 0, DateTime.UtcNow, Array.Empty<string>(), "release");

            // 同名（也就是同版本）就覆盖；版本不同文件名本来就不一样，直接落第二个文件，旧的留着
            var target = InstallTarget(dir, depName, out var overwrite);

            var job = ModDownloads.Begin(title, $"必需前置 · {source}", depSize);
            ModDownloads.SetStage(job, overwrite ? "正在覆盖同版本的旧文件" : "正在下载前置");
            var feed = new Progress<(long Done, long Total)>(t => ModDownloads.ReportBytes(job, t.Done, t.Total));
            var (ok, message) = await ModCommunity.DownloadFileAsync(file, target, default, feed).ConfigureAwait(true);
            ModDownloads.Finish(job, ok, ok ? "前置下载完成" : message);

            if (ok)
            {
                installed.Add(title);
                ModNotify.Success($"{depName} 下载成功！",
                    overwrite ? "作为前置装上，覆盖了同版本的旧文件" : "作为前置装上");
            }
            else
            {
                failed.Add($"{title}（{message}）");
                ModNotify.Error("前置下载失败", $"{title}：{message}");
            }
        }

        return (installed, failed);
    }

    /// <summary>把世界 zip 解成 saves/&lt;名字&gt;/，并去掉 zip 里多包的那一层同名目录。</summary>
    private static (bool Ok, string Note) ExtractWorld(string zipPath, string savesDir)
    {
        try
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(zipPath);
            var target = System.IO.Path.Combine(savesDir, name);
            if (System.IO.Directory.Exists(target)) target += " (" + DateTime.Now.ToString("HHmmss") + ")";
            System.IO.Directory.CreateDirectory(target);

            using (var zip = System.IO.Compression.ZipFile.OpenRead(zipPath))
            {
                // zip 里如果所有条目都在同一个顶层目录下，就把那一层剥掉
                var roots = zip.Entries
                    .Select(e => e.FullName.Replace('\\', '/'))
                    .Where(n => n.Contains('/'))
                    .Select(n => n[..n.IndexOf('/')])
                    .Distinct()
                    .ToArray();
                var hasRootFiles = zip.Entries.Any(e => !e.FullName.Replace('\\', '/').Contains('/'));
                var strip = roots.Length == 1 && !hasRootFiles ? roots[0] + "/" : "";

                foreach (var entry in zip.Entries)
                {
                    var rel = entry.FullName.Replace('\\', '/');
                    if (rel.Length == 0 || rel.EndsWith("/")) continue;
                    if (strip.Length > 0)
                    {
                        if (!rel.StartsWith(strip, StringComparison.Ordinal)) continue;
                        rel = rel[strip.Length..];
                    }
                    if (rel.Length == 0) continue;

                    var dest = System.IO.Path.GetFullPath(System.IO.Path.Combine(target, rel));
                    if (!dest.StartsWith(System.IO.Path.GetFullPath(target), StringComparison.Ordinal)) continue;
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
                    entry.ExtractToFile(dest, true);
                }
            }

            System.IO.File.Delete(zipPath);
            return (System.IO.File.Exists(System.IO.Path.Combine(target, "level.dat")), target);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>同名文件已存在时自动加 (2)(3)，不覆盖用户已有的 jar。</summary>
    private static string UniquePath(string path)
    {
        if (!System.IO.File.Exists(path)) return path;
        var dir = System.IO.Path.GetDirectoryName(path)!;
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var ext = System.IO.Path.GetExtension(path);
        for (var i = 2; i < 1000; i++)
        {
            var candidate = System.IO.Path.Combine(dir, $"{name} ({i}){ext}");
            if (!System.IO.File.Exists(candidate)) return candidate;
        }
        return path;
    }

    // ───────────────────────── 翻页 ─────────────────────────

    private void BuildPager()
    {
        var host = this.FindControl<StackPanel>("PagerHost")!;
        host.Children.Clear();

        var pages = (int)Math.Ceiling(_total / (double)PageSize);
        if (pages <= 1) return;

        host.Children.Add(PagerButton("‹", _page > 0, () =>
        {
            _page = Math.Max(0, _page - 1);
            _ = SearchAsync();
        }));

        var first = Math.Max(0, Math.Min(_page - 2, pages - 5));
        var last = Math.Min(pages - 1, first + 4);
        for (var i = first; i <= last; i++)
        {
            var index = i;
            var active = i == _page;
            var b = new Button
            {
                Content = (i + 1).ToString(CultureInfo.InvariantCulture),
                Theme = Res(active ? "QaPrimaryButton" : "QaButton") as ControlTheme,
                Height = 30,
                MinWidth = 34,
                Padding = new Thickness(6, 0),
            };
            b.Click += (_, _) =>
            {
                if (index == _page) return;
                _page = index;
                _ = SearchAsync();
            };
            host.Children.Add(b);
        }

        host.Children.Add(PagerButton("›", _page < pages - 1, () =>
        {
            _page = Math.Min(pages - 1, _page + 1);
            _ = SearchAsync();
        }));
    }

    private Button PagerButton(string text, bool enabled, Action action)
    {
        var b = new Button
        {
            Content = text,
            Theme = Res("QaButton") as ControlTheme,
            Height = 30,
            MinWidth = 34,
            Padding = new Thickness(6, 0),
            IsEnabled = enabled,
        };
        b.Click += (_, _) => action();
        return b;
    }
}
