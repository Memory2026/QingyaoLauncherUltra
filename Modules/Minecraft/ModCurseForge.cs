using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>
/// CurseForge 官方 API（v1）。搜整合包 / 模组 / 资源包 / 光影，列文件、拿真实下载地址。
/// 注意：批量接口 <c>POST /v1/mods/{id}/files</c> 在部分网络会被 CloudFront 403，
/// 所以这里一律走单个文件的 <c>GET /v1/mods/{id}/files/{fileId}</c> 或 <c>/download-url</c>。
/// </summary>
public static class ModCurseForge
{
    public const string Api = "https://api.curseforge.com/v1";
    public const string IdPrefix = "cf";

    /// <summary>用户提供的 CurseForge API Key（写进请求头 x-api-key）。</summary>
    public const string ApiKey = "$2a$10$OeP2/5lw0Tcp2EpJ74e22eAqDUqLCyqI2KgUSZpB3Rjc6EAwZ2NY2";

    internal static readonly HttpClient Http = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("x-api-key", ApiKey);
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Qingyao/{ModBase.AppVersion} (Avalonia)");
        return http;
    }

    /// <summary>页面里 CurseForge 条目的 Id 一律是 cf:123456，用来和 Modrinth 的短 id 区分。</summary>
    public static bool IsCurseForge(string? id) =>
        id is not null && id.StartsWith(IdPrefix + ":", StringComparison.OrdinalIgnoreCase);

    public static string WrapId(int id) => $"{IdPrefix}:{id}";

    public static string NumericId(string id) =>
        IsCurseForge(id) ? id[(IdPrefix.Length + 1)..] : id;

    public static string ProjectType(string kind) => kind switch
    {
        "mods" => "mod",
        "modpack" => "modpack",
        "resourcepack" => "resourcepack",
        "shader" => "shader",
        "datapack" => "datapack",
        "world" => "world",
        _ => "mod",
    };

    public static string WebUrl(string kind, string slug) => kind switch
    {
        "mods" => $"https://www.curseforge.com/minecraft/mc-mods/{slug}",
        "modpack" => $"https://www.curseforge.com/minecraft/modpacks/{slug}",
        "resourcepack" => $"https://www.curseforge.com/minecraft/texture-packs/{slug}",
        "shader" => $"https://www.curseforge.com/minecraft/shaders/{slug}",
        "datapack" => $"https://www.curseforge.com/minecraft/data-packs/{slug}",
        "world" => $"https://www.curseforge.com/minecraft/worlds/{slug}",
        _ => $"https://www.curseforge.com/minecraft/mc-mods/{slug}",
    };

    private static int ClassId(string kind) => kind switch
    {
        "mods" => 6,
        "modpack" => 4471,
        "resourcepack" => 12,
        "shader" => 6552,
        "datapack" => 6945,
        "world" => 17,          // Worlds（世界 / 地图 / 存档）
        _ => 6,
    };

    private static int SortField(string sort) => sort switch
    {
        "downloads" => 6,        // TotalDownloads
        "updated" => 3,          // LastUpdated
        "newest" => 11,          // ReleasedDate
        "follows" => 2,          // Popularity
        _ => 2,
    };

    private static int LoaderType(string loader) => (loader ?? "").ToLowerInvariant() switch
    {
        "forge" => 1,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        _ => 0,
    };

    private static string LoaderName(int modLoader) => modLoader switch
    {
        1 => "forge",
        4 => "fabric",
        5 => "quilt",
        6 => "neoforge",
        _ => "",
    };

    // ───────────────────────── 搜索 ─────────────────────────

    public static async Task<CommunityPage> SearchAsync(
        string kind,
        string query,
        string sort,
        string gameVersion,
        string loader,
        int index,
        int pageSize,
        CancellationToken ct = default)
    {
        var url = $"{Api}/mods/search?gameId=432&classId={ClassId(kind)}" +
                  $"&index={Math.Max(0, index)}&pageSize={Math.Clamp(pageSize, 1, 50)}" +
                  $"&sortField={SortField(sort)}&sortOrder=desc";

        if (!string.IsNullOrWhiteSpace(query)) url += "&searchFilter=" + Uri.EscapeDataString(query.Trim());
        if (!string.IsNullOrWhiteSpace(gameVersion)) url += "&gameVersion=" + Uri.EscapeDataString(gameVersion.Trim());
        var lt = LoaderType(loader);
        if (lt > 0) url += "&modLoaderType=" + lt;

        var text = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
        var node = JsonNode.Parse(text) as JsonObject;
        var data = node?["data"] as JsonArray ?? new JsonArray();
        var total = node?["pagination"]?["totalCount"]?.GetValue<int>() ?? data.Count;

        var hits = new List<CommunityHit>();
        foreach (var item in data)
        {
            if (item is not JsonObject obj) continue;
            var hit = ToHit(kind, obj);
            if (hit is not null) hits.Add(hit);
        }
        return new CommunityPage(hits, total);
    }

    private static CommunityHit? ToHit(string kind, JsonObject o)
    {
        try
        {
            var id = o["id"]?.GetValue<int>() ?? 0;
            if (id == 0) return null;

            var versions = new List<string>();
            var loaders = new List<string>();
            if (o["latestFilesIndexes"] is JsonArray files)
            {
                foreach (var f in files.OfType<JsonObject>())
                {
                    var gv = f["gameVersion"]?.ToString() ?? "";
                    if (gv.Length > 0 && !versions.Contains(gv)) versions.Add(gv);
                    var ln = LoaderName(f["modLoader"]?.GetValue<int>() ?? 0);
                    if (ln.Length > 0 && !loaders.Contains(ln)) loaders.Add(ln);
                }
            }

            var cats = new List<string>();
            if (o["categories"] is JsonArray categories)
            {
                foreach (var c in categories.OfType<JsonObject>())
                {
                    var name = c["name"]?.ToString() ?? "";
                    if (name.Length > 0 && !cats.Contains(name)) cats.Add(name);
                }
            }

            var authors = o["authors"] as JsonArray;
            var author = authors?.OfType<JsonObject>().Select(a => a["name"]?.ToString() ?? "")
                              .FirstOrDefault(s => s.Length > 0) ?? "";

            var icon = o["logo"]?["thumbnailUrl"]?.ToString()
                       ?? o["logo"]?["url"]?.ToString() ?? "";

            return new CommunityHit(
                WrapId(id),
                o["slug"]?.ToString() ?? "",
                o["name"]?.ToString() ?? "未命名",
                o["summary"]?.ToString() ?? "",
                icon,
                author,
                ProjectType(kind),
                o["downloadCount"]?.GetValue<long>() ?? 0,
                o["thumbsUpCount"]?.GetValue<long>() ?? 0,
                ParseDate(o["dateModified"]?.ToString()),
                cats.ToArray(),
                versions.ToArray(),
                loaders.ToArray());
        }
        catch
        {
            return null;
        }
    }

    private static DateTime ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return DateTime.MinValue;
        return DateTime.TryParse(text, null, System.Globalization.DateTimeStyles.AdjustToUniversal,
            out var dt) ? dt : DateTime.MinValue;
    }

    // ───────────────────────── 文件 ─────────────────────────

    /// <summary>项目 → 文件列表的短缓存（来回切详情不重复请求）。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, List<CommunityFile> Files)>
        FileCache = new(StringComparer.Ordinal);

    private static readonly TimeSpan FileCacheTtl = TimeSpan.FromMinutes(5);

    /// <summary>CF 的 CDN 直链：/files/&lt;id/1000&gt;/&lt;id%1000 补三位&gt;/&lt;文件名&gt;。跟 PCL 用同一条规则。</summary>
    public static string CdnUrl(long fileId, string fileName) =>
        $"https://edge.forgecdn.net/files/{fileId / 1000}/{fileId % 1000:000}/{Uri.EscapeDataString(fileName)}";

    /// <summary>
    /// 拿一个项目的全部文件。CF 的文件接口一页 50 个，只取第一页会把老版本的模组整段漏掉，
    /// 所以先看 <c>pagination.totalCount</c>，剩下的页并发拉回来（最多 6 页）。
    /// 顺带把「downloadUrl 为空」的文件用 fileId 直接拼 CDN 直链，不再一个个问 download-url（那是几十次请求）。
    /// </summary>
    public static async Task<List<CommunityFile>> FilesAsync(
        string projectId, string gameVersion = "", string loader = "", CancellationToken ct = default,
        Action<List<CommunityFile>, int>? partial = null)
    {
        var num = NumericId(projectId);
        var cacheKey = num + "|" + gameVersion + "|" + loader;
        if (FileCache.TryGetValue(cacheKey, out var cached) && DateTime.UtcNow - cached.At < FileCacheTtl)
            return cached.Files;

        var lt = LoaderType(loader);
        var result = new List<CommunityFile>();
        var sync = new object();

        // 反复回调给界面时要的是「当前已拿到的、排好序、去了重」的快照
        List<CommunityFile> Snapshot() => result
            .GroupBy(f => f.Id, StringComparer.Ordinal).Select(g => g.First())
            .OrderByDescending(f => f.Published)
            .ToList();

        try
        {
            var first = await FetchFilesPageAsync(num, gameVersion, lt, 0, ct).ConfigureAwait(false);
            if (first.Items is null) return result;
            foreach (var o in first.Items)
            {
                var f = ToFile(num, o);
                if (f is not null) result.Add(f);
            }

            // 页数直接按 totalCount 算（不再写死上限）：JEI 4230 条 = 85 页，Entity Culling 1022 条 = 21 页，
            // 全部拉齐；只在 2 万条（400 页）处留个安全阀，免得某个异常项目把请求打爆
            const int PageSizeCf = 50;
            const int MaxPages = 400;
            var need = (int)Math.Ceiling(first.Total / (double)PageSizeCf);
            var pages = Math.Max(1, Math.Min(MaxPages, need));

            // 第一页到手就先把内容交出去，界面立刻有东西看，剩下的页在后台补
            if (partial is not null && !ct.IsCancellationRequested)
                partial(Snapshot(), first.Total);

            if (pages > 1 && !ct.IsCancellationRequested)
            {
                // 并发 16（CF 的文件接口扛得住）：21 页的项目两轮就补完，85 页也就六轮；
                // 每补完 4 页回一次进度，界面上的「已加载 N / 总数」能走起来，又不至于重建太勤
                using var gate = new SemaphoreSlim(16);
                var done = 0;
                var rest = Enumerable.Range(1, pages - 1)
                    .Select(async i =>
                    {
                        await gate.WaitAsync(ct).ConfigureAwait(false);
                        List<JsonObject>? items = null;
                        try { (items, _) = await FetchFilesPageAsync(num, gameVersion, lt, i * PageSizeCf, ct).ConfigureAwait(false); }
                        catch { }
                        finally { gate.Release(); }

                        if (items is null) return;
                        List<CommunityFile>? shot = null;
                        lock (sync)
                        {
                            foreach (var o in items)
                            {
                                var f = ToFile(num, o);
                                if (f is not null) result.Add(f);
                            }
                            done++;
                            if (partial is not null && (done % 4 == 0 || done == pages - 1)) shot = Snapshot();
                        }
                        if (shot is not null) partial!(shot, first.Total);
                    })
                    .ToArray();
                await Task.WhenAll(rest).ConfigureAwait(false);
            }

            // 页边界可能重复带同一个文件
            result = Snapshot();
        }
        catch
        {
            return result;
        }

        if (result.Count > 0) FileCache[cacheKey] = (DateTime.UtcNow, result);
        return result;
    }

    /// <summary>取一页文件（index 偏移，一页 50），顺带把 totalCount 带回来。</summary>
    private static async Task<(List<JsonObject>? Items, int Total)> FetchFilesPageAsync(
        string num, string gameVersion, int lt, int index, CancellationToken ct)
    {
        var url = $"{Api}/mods/{num}/files?pageSize=50&index={index}";
        if (!string.IsNullOrWhiteSpace(gameVersion)) url += "&gameVersion=" + Uri.EscapeDataString(gameVersion.Trim());
        if (lt > 0) url += "&modLoaderType=" + lt;

        var text = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
        var node = JsonNode.Parse(text) as JsonObject;
        if (node?["data"] is not JsonArray data) return (null, 0);
        var total = node["pagination"]?["totalCount"]?.GetValue<int>() ?? data.Count;
        return (data.OfType<JsonObject>().ToList(), total);
    }

    private static CommunityFile? ToFile(string projectId, JsonObject o)
    {
        try
        {
            var fid = o["id"]?.GetValue<long>() ?? 0;
            if (fid == 0) return null;

            var versions = new List<string>();
            var loaders = new List<string>();
            if (o["gameVersions"] is JsonArray gvs)
            {
                foreach (var item in gvs)
                {
                    var text = item?.ToString() ?? "";
                    if (text.Length == 0) continue;
                    var lower = text.ToLowerInvariant();
                    if (lower is "fabric" or "forge" or "neoforge" or "quilt")
                    {
                        if (!loaders.Contains(lower)) loaders.Add(lower);
                    }
                    else if (char.IsDigit(text[0]))
                    {
                        if (!versions.Contains(text)) versions.Add(text);
                    }
                }
            }

            var deps = new List<string>();
            if (o["dependencies"] is JsonArray depArr)
            {
                foreach (var d in depArr.OfType<JsonObject>())
                {
                    var rel = d["relationType"]?.GetValue<int>() ?? 0;
                    var mid = d["modId"]?.GetValue<int>() ?? 0;
                    if (rel == 3 && mid > 0) deps.Add(WrapId(mid));
                }
            }

            var published = DateTime.MinValue;
            if (o["fileDate"]?.ToString() is { Length: > 0 } dateText
                && DateTimeOffset.TryParse(dateText, out var parsed))
                published = parsed.UtcDateTime;

            var type = o["releaseType"]?.GetValue<int>() ?? 1;
            var fileName = o["fileName"]?.ToString() ?? "";
            var downloadUrl = o["downloadUrl"]?.ToString() ?? "";
            if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out _))
                downloadUrl = fileName.Length > 0 ? CdnUrl(fid, fileName) : "";
            return new CommunityFile(
                fid.ToString(),
                o["displayName"]?.ToString() ?? fileName,
                o["displayName"]?.ToString() ?? "",
                versions.ToArray(),
                loaders.ToArray(),
                fileName,
                downloadUrl,
                o["fileLength"]?.GetValue<long>() ?? 0,
                o["downloadCount"]?.GetValue<long>() ?? 0,
                published,
                deps.ToArray(),
                type switch { 2 => "beta", 3 => "alpha", _ => "release" });
        }
        catch
        {
            return null;
        }
    }

    // ───────────────────────── 依赖项目 ─────────────────────────

    public static async Task<List<CommunityHit>> ProjectsAsync(
        IReadOnlyList<string> ids, CancellationToken ct = default)
    {
        var hits = new List<CommunityHit>();
        var gate = new SemaphoreSlim(4);
        var tasks = ids.Where(IsCurseForge).Distinct().Take(20).Select(async id =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var text = await Http.GetStringAsync($"{Api}/mods/{NumericId(id)}", ct).ConfigureAwait(false);
                var node = JsonNode.Parse(text) as JsonObject;
                if (node?["data"] is JsonObject obj)
                {
                    var kind = obj["classId"]?.GetValue<int>() switch
                    {
                        4471 => "modpack",
                        12 => "resourcepack",
                        6552 => "shader",
                        6945 => "datapack",
                        _ => "mods",
                    };
                    var hit = ToHit(kind, obj);
                    if (hit is not null) lock (hits) hits.Add(hit);
                }
            }
            catch
            {
                // 单个依赖拿不到就跳过
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return hits;
    }
}
