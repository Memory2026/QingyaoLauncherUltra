using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>社区资源里的一条项目（Modrinth 搜索结果）。</summary>
public sealed record CommunityHit(
    string Id,
    string Slug,
    string Title,
    string Description,
    string IconUrl,
    string Author,
    string ProjectType,
    long Downloads,
    long Follows,
    DateTime Updated,
    string[] Categories,
    string[] Versions,
    string[] Loaders);

/// <summary>一页搜索结果。</summary>
public sealed record CommunityPage(IReadOnlyList<CommunityHit> Hits, int Total);

/// <summary>项目下的一个具体文件版本（详情页版本列表里的一行）。</summary>
public sealed record CommunityFile(
    string Id,
    string Name,
    string VersionNumber,
    string[] GameVersions,
    string[] Loaders,
    string FileName,
    string Url,
    long Size,
    long Downloads,
    DateTime Published,
    string[] RequiredProjectIds,
    string VersionType);

/// <summary>Modrinth 的分类标签（也用来当加载器筛选项）。</summary>
public sealed record CommunityTag(string Name, string ProjectType);

/// <summary>
/// 社区资源：统一走 Modrinth v2 API 搜模组 / 整合包 / 数据包 / 资源包 / 光影包，
/// 并按当前游戏版本 + 加载器挑文件，下载到对应的本机目录。
/// </summary>
public static class ModCommunity
{
    public const string Api = "https://api.modrinth.com/v2";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Qingyao/{ModBase.AppVersion} (Avalonia)");
        return http;
    }

    /// <summary>侧栏分类 key → Modrinth project_type。</summary>
    public static string ProjectType(string kind) => kind switch
    {
        "mods" => "mod",
        "modpack" => "modpack",
        "datapack" => "datapack",
        "resourcepack" => "resourcepack",
        "shader" => "shader",
        "world" => "mod",      // Modrinth 没有世界分类，全部源下会跳过它
        _ => "mod",
    };

    /// <summary>下载落地的子目录。</summary>
    public static string TargetDir(string kind) => kind switch
    {
        "mods" => "mods",
        "modpack" => "modpacks",
        "datapack" => "datapacks",
        "resourcepack" => "resourcepacks",
        "shader" => "shaderpacks",
        "world" => "saves",    // 世界/地图就是一份存档，直接落进 saves
        _ => "mods",
    };

    /// <summary>排序方式：界面上的中文名 → Modrinth index。</summary>
    public static readonly (string Id, string Label)[] Sorts =
    {
        ("relevance", "相关度"),
        ("downloads", "下载量"),
        ("follows", "关注数"),
        ("updated", "最近更新"),
        ("newest", "最新发布"),
    };

    /// <summary>加载器筛选项（按分类给不同的可选值；空 id 表示「任意」）。</summary>
    public static (string Id, string Label)[] Loaders(string kind) => kind switch
    {
        "mods" or "modpack" => new[]
        {
            ("", "任意加载器"), ("fabric", "Fabric"), ("forge", "Forge"),
            ("neoforge", "NeoForge"), ("quilt", "Quilt"),
        },
        "shader" => new[] { ("", "任意加载器"), ("iris", "Iris"), ("optifine", "OptiFine") },
        _ => new[] { ("", "任意加载器") },
    };

    // 常用分类的中文名（Modrinth 只给英文 slug，界面上给个能看懂的说法）
    private static readonly Dictionary<string, string> CategoryZh = new(StringComparer.OrdinalIgnoreCase)
    {
        ["adventure"] = "冒险", ["cursed"] = "诡异", ["decoration"] = "装饰",
        ["economy"] = "经济", ["equipment"] = "装备", ["food"] = "食物",
        ["game-mechanics"] = "游戏机制", ["library"] = "支持库", ["magic"] = "魔法",
        ["optimization"] = "性能优化", ["storage"] = "存储", ["technology"] = "科技",
        ["transportation"] = "运输", ["utility"] = "实用", ["worldgen"] = "世界生成",
        ["minigame"] = "小游戏", ["mobs"] = "生物", ["tweaks"] = "调整",
        ["client"] = "客户端", ["server"] = "服务端", ["challenging"] = "硬核",
        ["combat"] = "战斗", ["kitchen-sink"] = "全家桶", ["lightweight"] = "轻量整合",
        ["multiplayer"] = "多人", ["quests"] = "任务线", ["hardcore"] = "硬核",
        ["realistic"] = "写实", ["simplistic"] = "简洁", ["themed"] = "主题",
        ["fonts"] = "字体", ["gui"] = "界面", ["audio"] = "音效", ["blocks"] = "方块",
        ["entities"] = "实体", ["environment"] = "环境", ["core-shaders"] = "核心光影",
        ["fantasy"] = "幻想风", ["cartoon"] = "卡通", ["vanilla-like"] = "原版风",
        ["pbr"] = "PBR", ["high"] = "高清", ["medium"] = "中清", ["low"] = "低清",
        ["potato"] = "低配可用", ["8x-"] = "8x", ["16x"] = "16x", ["32x"] = "32x",
        ["48x"] = "48x", ["64x"] = "64x", ["128x"] = "128x", ["256x"] = "256x",
        ["512x+"] = "512x+", ["screenshot"] = "截图", ["modded"] = "模组相关",
        ["datapack"] = "数据包", ["fabric"] = "Fabric", ["forge"] = "Forge",
        ["neoforge"] = "NeoForge", ["quilt"] = "Quilt", ["iris"] = "Iris",
        ["optifine"] = "OptiFine", ["canvas"] = "Canvas", ["vanilla"] = "原版",
        ["reflections"] = "反射", ["shadows"] = "阴影", ["blooming"] = "泛光",
        ["atmosphere"] = "氛围", ["bloom"] = "泛光", ["colored-lighting"] = "彩色光照",
        ["foliage"] = "植被", ["path-tracing"] = "路径追踪", ["ssao"] = "环境光遮蔽",
        ["screenshots"] = "截图", ["social"] = "社交", ["folia"] = "Folia",
        ["bukkit"] = "Bukkit", ["spigot"] = "Spigot", ["paper"] = "Paper",
        ["purpur"] = "Purpur", ["sponge"] = "Sponge", ["bta-babric"] = "BTA Fabric",
        ["legacy-fabric"] = "旧版 Fabric", ["forge"] = "Forge",
        ["items"] = "物品", ["locale"] = "语言", ["models"] = "模型",
        ["management"] = "管理", ["optimization"] = "性能优化",
        ["audio"] = "音效", ["core"] = "核心", ["gui"] = "界面",
    };

    public static string CategoryLabel(string slug) =>
        CategoryZh.TryGetValue(slug, out var zh) ? zh : slug;

    /// <summary>搜索接口不返回 loaders，加载器信息混在 categories 里，这里按名字识别。</summary>
    private static readonly HashSet<string> LoaderSlugs = new(StringComparer.OrdinalIgnoreCase)
    {
        "fabric", "forge", "neoforge", "quilt", "liteloader", "rift", "iris", "optifine", "modloader", "risugami",
    };

    public static string[] LoadersOf(string[] categories) =>
        categories.Where(c => LoaderSlugs.Contains(c)).ToArray();

    /// <summary>拉某个分类下的全部标签，供「标签」下拉用。</summary>
    public static async Task<List<CommunityTag>> TagsAsync(string projectType, CancellationToken ct = default)
    {
        try
        {
            var json = await Http.GetStringAsync($"{Api}/tag/category", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray()
                .Select(e => new CommunityTag(
                    e.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                    e.TryGetProperty("project_type", out var p) ? p.GetString() ?? "" : ""))
                .Where(t => t.Name.Length > 0 && t.ProjectType == projectType)
                .ToList();
        }
        catch
        {
            return new List<CommunityTag>();
        }
    }

    private static string Facets(string projectType, string version, string category, string loader)
    {
        var groups = new List<string> { $"[\"project_type:{projectType}\"]" };
        if (version.Length > 0) groups.Add($"[\"versions:{version}\"]");
        if (category.Length > 0) groups.Add($"[\"categories:{category}\"]");
        if (loader.Length > 0) groups.Add($"[\"categories:{loader}\"]");
        return "[" + string.Join(",", groups) + "]";
    }

    public static async Task<CommunityPage> SearchAsync(
        string kind, string query, string sortId, string version, string category, string loader,
        int offset, int limit, CancellationToken ct = default)
    {
        var projectType = ProjectType(kind);
        var index = Sorts.Any(s => s.Id == sortId) ? sortId : "relevance";
        // 空关键词 + 相关度排序时 Modrinth 会按相关度乱跳，换成下载量更稳
        if (index == "relevance" && string.IsNullOrWhiteSpace(query)) index = "downloads";

        var url = new StringBuilder($"{Api}/search?limit={limit}&offset={Math.Max(0, offset)}&index={index}");
        url.Append("&query=").Append(Uri.EscapeDataString(query ?? ""));
        url.Append("&facets=").Append(Uri.EscapeDataString(Facets(projectType, version, category, loader)));

        try
        {
            var json = await Http.GetStringAsync(url.ToString(), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var total = root.TryGetProperty("total_hits", out var th) ? th.GetInt32() : 0;
            var hits = new List<CommunityHit>();
            if (root.TryGetProperty("hits", out var arr))
            {
                foreach (var e in arr.EnumerateArray())
                {
                    hits.Add(ParseHit(e));
                }
            }
            return new CommunityPage(hits, total);
        }
        catch (Exception)
        {
            return new CommunityPage(Array.Empty<CommunityHit>(), -1);
        }
    }

    private static CommunityHit ParseHit(JsonElement e)
    {
        static string[] StrArr(JsonElement e, string name) =>
            e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s.Length > 0).ToArray()
                : Array.Empty<string>();

        DateTime.TryParse(e.TryGetProperty("date_modified", out var dm) ? dm.GetString() : null,
            CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var updated);

        var cats = StrArr(e, "categories");
        var loaders0 = StrArr(e, "loaders");
        return new CommunityHit(
            Id: e.TryGetProperty("project_id", out var id) ? id.GetString() ?? "" : "",
            Slug: e.TryGetProperty("slug", out var sl) ? sl.GetString() ?? "" : "",
            Title: e.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
            Description: e.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
            IconUrl: e.TryGetProperty("icon_url", out var ic) ? ic.GetString() ?? "" : "",
            Author: e.TryGetProperty("author", out var au) ? au.GetString() ?? "" : "",
            ProjectType: e.TryGetProperty("project_type", out var pt) ? pt.GetString() ?? "" : "",
            Downloads: e.TryGetProperty("downloads", out var dl) ? dl.GetInt64() : 0,
            Follows: e.TryGetProperty("follows", out var fo) ? fo.GetInt64() : 0,
            Updated: updated,
            Categories: cats,
            Versions: StrArr(e, "versions"),
            Loaders: loaders0.Length > 0 ? loaders0 : LoadersOf(cats));
    }

    /// <summary>项目 → 文件列表的短缓存（来回切详情不重复请求）。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, List<CommunityFile> Files)>
        FileCache = new(StringComparer.Ordinal);

    private static readonly TimeSpan FileCacheTtl = TimeSpan.FromMinutes(5);

    /// <summary>拉一个项目的全部文件版本（PCL 的「版本列表」）。</summary>
    public static async Task<List<CommunityFile>> FilesAsync(string projectId, CancellationToken ct = default)
    {
        if (FileCache.TryGetValue(projectId, out var cached) && DateTime.UtcNow - cached.At < FileCacheTtl)
            return cached.Files;
        try
        {
            var json = await Http.GetStringAsync($"{Api}/project/{projectId}/version", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return new List<CommunityFile>();

            var list = new List<CommunityFile>();
            foreach (var v in doc.RootElement.EnumerateArray())
            {
                JsonElement? chosen = null;
                if (v.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
                {
                    foreach (var f in files.EnumerateArray())
                    {
                        if (f.TryGetProperty("primary", out var pr) && pr.ValueKind == JsonValueKind.True)
                        {
                            chosen = f;
                            break;
                        }
                        chosen ??= f;
                    }
                }
                if (chosen is null) continue;

                var url = chosen.Value.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                var fileName = chosen.Value.TryGetProperty("filename", out var fn) ? fn.GetString() ?? "" : "";
                if (url.Length == 0) continue;

                var deps = new List<string>();
                if (v.TryGetProperty("dependencies", out var d) && d.ValueKind == JsonValueKind.Array)
                {
                    foreach (var dep in d.EnumerateArray())
                    {
                        var type = dep.TryGetProperty("dependency_type", out var dt) ? dt.GetString() ?? "" : "";
                        if (type != "required") continue;
                        if (dep.TryGetProperty("project_id", out var pid) && pid.GetString() is { Length: > 0 } idn)
                            deps.Add(idn);
                    }
                }

                DateTime.TryParse(v.TryGetProperty("date_published", out var dp) ? dp.GetString() : null,
                    CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var published);

                list.Add(new CommunityFile(
                    Id: v.TryGetProperty("id", out var vid) ? vid.GetString() ?? "" : "",
                    Name: v.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : fileName,
                    VersionNumber: v.TryGetProperty("version_number", out var vn) ? vn.GetString() ?? "" : "",
                    GameVersions: StrArray(v, "game_versions"),
                    Loaders: StrArray(v, "loaders"),
                    FileName: fileName.Length > 0 ? fileName : Path.GetFileName(new Uri(url).AbsolutePath),
                    Url: url,
                    Size: chosen.Value.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var szv) ? szv : 0,
                    Downloads: v.TryGetProperty("downloads", out var dls) && dls.TryGetInt64(out var dlv) ? dlv : 0,
                    Published: published,
                    RequiredProjectIds: deps.ToArray(),
                    VersionType: v.TryGetProperty("version_type", out var vt) ? vt.GetString() ?? "release" : "release"));
            }

            list.Sort((a, b) => b.Published.CompareTo(a.Published));
            if (list.Count > 0) FileCache[projectId] = (DateTime.UtcNow, list);
            return list;
        }
        catch
        {
            return new List<CommunityFile>();
        }
    }

    private static string[] StrArray(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray()
            : Array.Empty<string>();

    /// <summary>批量取项目完整信息（详情页「必要前置资源」卡片用）。</summary>
    public static async Task<List<CommunityHit>> ProjectsAsync(
        IEnumerable<string> ids, CancellationToken ct = default)
    {
        var list = ids.Where(i => i.Length > 0).Distinct().Take(30).ToArray();
        if (list.Length == 0) return new List<CommunityHit>();

        try
        {
            var body = "[" + string.Join(",", list.Select(i => $"\"{i}\"")) + "]";
            var url = $"{Api}/projects?ids={Uri.EscapeDataString(body)}";
            var json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return new List<CommunityHit>();

            var result = new List<CommunityHit>();
            foreach (var p in doc.RootElement.EnumerateArray()) result.Add(ParseProject(p));
            return result;
        }
        catch
        {
            return new List<CommunityHit>();
        }
    }

    private static CommunityHit ParseProject(JsonElement p)
    {
        DateTime.TryParse(p.TryGetProperty("updated", out var up) ? up.GetString() : null,
            CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var updated);

        var cats = StrArray(p, "categories");
        var loaders1 = StrArray(p, "loaders");
        return new CommunityHit(
            Id: p.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
            Slug: p.TryGetProperty("slug", out var sl) ? sl.GetString() ?? "" : "",
            Title: p.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
            Description: p.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
            IconUrl: p.TryGetProperty("icon_url", out var ic) ? ic.GetString() ?? "" : "",
            Author: "",
            ProjectType: p.TryGetProperty("project_type", out var pt) ? pt.GetString() ?? "" : "",
            Downloads: p.TryGetProperty("downloads", out var dl) && dl.TryGetInt64(out var dlv) ? dlv : 0,
            Follows: p.TryGetProperty("follows", out var fo) && fo.TryGetInt64(out var fov) ? fov : 0,
            Updated: updated,
            Categories: cats,
            Versions: StrArray(p, "versions"),
            Loaders: loaders1.Length > 0 ? loaders1 : LoadersOf(cats));
    }

    /// <summary>Modrinth 的 project_type → 下载页侧栏的分类 key。</summary>
    public static string KindOf(string projectType) => projectType switch
    {
        "mod" => "mods",
        "modpack" => "modpack",
        "datapack" => "datapack",
        "resourcepack" => "resourcepack",
        "shader" => "shader",
        _ => "",
    };

    /// <summary>批量查项目名（详情页「必要前置资源」用）。</summary>
    public static async Task<Dictionary<string, string>> ProjectTitlesAsync(
        IEnumerable<string> ids, CancellationToken ct = default)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var list = ids.Where(i => i.Length > 0).Distinct().Take(30).ToArray();
        if (list.Length == 0) return map;

        try
        {
            var body = "[" + string.Join(",", list.Select(i => $"\"{i}\"")) + "]";
            var url = $"{Api}/projects?ids={Uri.EscapeDataString(body)}";
            var json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return map;
            foreach (var p in doc.RootElement.EnumerateArray())
            {
                var id = p.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                var title = p.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                if (id.Length > 0 && title.Length > 0) map[id] = title;
            }
        }
        catch
        {
            // 查不到就只显示 id
        }

        return map;
    }

    /// <summary>把指定文件下载到用户选定的完整路径。</summary>
    public static async Task<(bool Ok, string Message)> DownloadFileAsync(
        CommunityFile file, string targetPath, CancellationToken ct = default,
        IProgress<(long Done, long Total)>? progress = null)
    {
        try
        {
            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // CurseForge 有些文件不给 downloadUrl（作者关了第三方下载），
            // 这里先把相对地址补全，实在没有就明说，别把 Http 的原生异常抛出去
            var url = (file.Url ?? "").Trim();
            if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
            else if (url.StartsWith("/", StringComparison.Ordinal)) url = "https://mediafilez.forgecdn.net" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return (false, "这个文件没有可用的下载地址（作者可能关掉了第三方下载），点上面的「CurseForge 页面」可以手动下。");
            }

            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? file.Size;
            var tmp = targetPath + ".part";
            await using (var src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                if (progress is null)
                {
                    await src.CopyToAsync(dst, ct).ConfigureAwait(false);
                }
                else
                {
                    // 按块读，顺手把已下载字节喂给右下角的下载面板
                    var buffer = new byte[1 << 16];
                    long done = 0;
                    var last = DateTime.UtcNow;
                    int read;
                    while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        done += read;
                        if ((DateTime.UtcNow - last).TotalMilliseconds >= 120)
                        {
                            progress.Report((done, total));
                            last = DateTime.UtcNow;
                        }
                    }
                    progress.Report((done, total));
                }
            }
            File.Move(tmp, targetPath, overwrite: true);
            return (true, targetPath);
        }
        catch (Exception ex)
        {
            return (false, $"下载失败：{ex.Message}");
        }
    }

    /// <summary>字节数 → 12.3 MB。</summary>
    public static string Size(long bytes)
    {
        if (bytes <= 0) return "";
        string[] units = { "B", "KB", "MB", "GB" };
        var v = (double)bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return v.ToString(v >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + units[i];
    }

    /// <summary>下载 Fabric API（Modrinth 的 fabric-api 项目）到 mods 目录，返回落地文件名。</summary>
    public static async Task<(bool Ok, string Message)> DownloadFabricApiAsync(
        string gameVersion, string versionNumber, string gameRoot, CancellationToken ct = default)
    {
        try
        {
            var url = $"{Api}/project/fabric-api/version" +
                      $"?game_versions={Uri.EscapeDataString($"[\"{gameVersion}\"]")}" +
                      $"&loaders={Uri.EscapeDataString("[\"fabric\"]")}";
            var json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return (false, "Modrinth 没返回版本列表。");

            JsonElement? picked = null;
            foreach (var v in doc.RootElement.EnumerateArray())
            {
                var number = v.TryGetProperty("version_number", out var n) ? n.GetString() ?? "" : "";
                if (string.Equals(number, versionNumber, StringComparison.OrdinalIgnoreCase))
                {
                    picked = v;
                    break;
                }
            }
            if (picked is null)
            {
                foreach (var v in doc.RootElement.EnumerateArray()) { picked = v; break; }
            }
            if (picked is null) return (false, $"{gameVersion} 没有可用的 Fabric API。");

            if (!picked.Value.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
                return (false, "这个 Fabric API 版本没有文件。");

            JsonElement? chosen = null;
            foreach (var f in files.EnumerateArray())
            {
                if (f.TryGetProperty("primary", out var pr) && pr.ValueKind == JsonValueKind.True) { chosen = f; break; }
                chosen ??= f;
            }
            if (chosen is null) return (false, "这个 Fabric API 版本没有文件。");

            var fileUrl = chosen.Value.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
            if (fileUrl.Length == 0) return (false, "拿不到下载地址。");
            var fileName = chosen.Value.TryGetProperty("filename", out var fn) ? fn.GetString() ?? "" : "";
            if (fileName.Length == 0) fileName = Path.GetFileName(new Uri(fileUrl).AbsolutePath);

            var dir = Path.Combine(gameRoot, "mods");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, fileName);

            // mods 里同名的旧 Fabric API（同项目其它版本）先挪进 .backup，避免两个版本同时加载把游戏搞崩
            try
            {
                var backup = Path.Combine(dir, ".backup");
                foreach (var old in Directory.EnumerateFiles(dir, "fabric-api-*.jar")
                             .Concat(Directory.EnumerateFiles(dir, "fabric_api-*.jar"))
                             .Concat(Directory.EnumerateFiles(dir, "fabric-api*.jar")))
                {
                    if (string.Equals(Path.GetFileName(old), fileName, StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(backup);
                    File.Move(old, Path.Combine(backup, Path.GetFileName(old)), overwrite: true);
                }
            }
            catch
            {
                // 挪不动就算了，不影响这次安装
            }

            using var resp = await Http.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var tmp = target + ".part";
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }
            File.Move(tmp, target, overwrite: true);
            return (true, fileName);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>按游戏版本 + 加载器挑一个文件；挑不到就退回该项目的最新文件。</summary>
    public static async Task<(string Url, string FileName)?> PickFileAsync(
        string projectId, string kind, string gameVersion, string loader, CancellationToken ct = default)
    {
        var type = ProjectType(kind);
        var tries = new List<string>();

        var query = new List<string>();
        if (gameVersion.Length > 0 && type is "mod" or "modpack" or "resourcepack" or "shader" or "datapack")
            query.Add($"game_versions={Uri.EscapeDataString($"[\"{gameVersion}\"]")}");
        if (loader.Length > 0 && type is "mod" or "modpack")
            query.Add($"loaders={Uri.EscapeDataString($"[\"{loader}\"]")}");

        tries.Add($"{Api}/project/{projectId}/version" + (query.Count > 0 ? "?" + string.Join("&", query) : ""));
        if (query.Count > 0) tries.Add($"{Api}/project/{projectId}/version");

        foreach (var url in tries)
        {
            try
            {
                var json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var v in doc.RootElement.EnumerateArray())
                {
                    if (!v.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) continue;
                    JsonElement? chosen = null;
                    foreach (var f in files.EnumerateArray())
                    {
                        if (f.TryGetProperty("primary", out var pr) && pr.ValueKind == JsonValueKind.True)
                        {
                            chosen = f;
                            break;
                        }
                        chosen ??= f;
                    }
                    if (chosen is null) continue;
                    var u = chosen.Value.TryGetProperty("url", out var f2) ? f2.GetString() ?? "" : "";
                    var n = chosen.Value.TryGetProperty("filename", out var f3) ? f3.GetString() ?? "" : "";
                    if (u.Length > 0) return (u, n.Length > 0 ? n : Path.GetFileName(new Uri(u).AbsolutePath));
                }
            }
            catch
            {
                // 换下一个请求
            }
        }

        return null;
    }

    /// <summary>下载到对应目录，返回落地路径。</summary>
    public static async Task<(bool Ok, string Message)> DownloadAsync(
        CommunityHit hit, string kind, string gameVersion, string loader, string gameRoot, CancellationToken ct = default)
    {
        var picked = await PickFileAsync(hit.Id, kind, gameVersion, loader, ct).ConfigureAwait(false);
        if (picked is null) return (false, "这个项目没有可下载的文件。");

        var dir = Path.Combine(gameRoot, TargetDir(kind));
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            return (false, $"建目录失败：{ex.Message}");
        }

        var target = Path.Combine(dir, picked.Value.FileName);
        try
        {
            using var response = await Http.GetAsync(picked.Value.Url, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var tmp = target + ".part";
            await using (var src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }
            File.Move(tmp, target, overwrite: true);
            return (true, target);
        }
        catch (Exception ex)
        {
            return (false, $"下载失败：{ex.Message}");
        }
    }

    // ───────────────── 展示用格式化 ─────────────────

    /// <summary>3.08 亿 / 7,679 万 / 1.2 万 这种中文计数法。</summary>
    public static string Human(long n)
    {
        if (n >= 100_000_000) return (n / 100_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "亿";
        if (n >= 10_000) return (n / 10_000.0).ToString(n >= 1_000_000 ? "0" : "0.#", CultureInfo.InvariantCulture) + "万";
        return n.ToString("#,0", CultureInfo.InvariantCulture);
    }

    public static string Ago(DateTime utc)
    {
        if (utc == default) return "";
        var span = DateTime.UtcNow - utc;
        if (span.TotalMinutes < 60) return $"{Math.Max(1, (int)span.TotalMinutes)} 分钟前";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} 小时前";
        if (span.TotalDays < 30) return $"{(int)span.TotalDays} 天前";
        if (span.TotalDays < 365) return $"{(int)(span.TotalDays / 30)} 个月前";
        return $"{(int)(span.TotalDays / 365)} 年前";
    }

    /// <summary>PCL 版本行那种长写法：4 天，6 小时前 / 1 周，1 天前。</summary>
    public static string AgoLong(DateTime utc)
    {
        if (utc == default) return "";
        var span = DateTime.UtcNow - utc;
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} 分钟前";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} 小时，{(int)span.Minutes} 分钟前";
        if (span.TotalDays < 7) return $"{(int)span.TotalDays} 天，{(int)span.Hours} 小时前";
        if (span.TotalDays < 30)
        {
            var weeks = (int)(span.TotalDays / 7);
            var days = (int)(span.TotalDays % 7);
            return days > 0 ? $"{weeks} 周，{days} 天前" : $"{weeks} 周前";
        }
        if (span.TotalDays < 365) return $"{(int)(span.TotalDays / 30)} 个月，{(int)(span.TotalDays % 30)} 天前";
        return $"{(int)(span.TotalDays / 365)} 年，{(int)((span.TotalDays % 365) / 30)} 个月前";
    }
}
