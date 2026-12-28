using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>
/// 本地模组的「身份 + 分类 + 有没有新版」，逻辑照 PCL 的 LocalResourceLoaders：
/// <para>1. jar 文件算 CurseForge 指纹（murmur2 32 位、seed 1，算前剔掉 \t \n \r 和空格）；</para>
/// <para>2. <c>POST /v1/fingerprints/432</c> 批量换 modId（顺带拿到本地这份文件在 CF 上的 fileId）；</para>
/// <para>3. <c>POST /v1/mods</c> 批量取工程（分类 + latestFilesIndexes 里当前版本/加载器的最新文件）。</para>
/// <para>
/// 有新版的判定跟 PCL 等价：本地 fileId 与目标版本最新 fileId 不相等即为旧版，
/// 这样不用下载文件、也不用再发一次 /v1/mods/files，少一次请求少一份内存。
/// </para>
/// <para>
/// 结果落在一个很小的 <c>modinfo.json</c> 里（一条模组 100 字节上下），断网时直接读它渲染；
/// jar 字节只流式扫一遍不留在内存，缓存条数也有上限，不会越跑越大。
/// </para>
/// </summary>
public static class ModCurseForgeLocal
{
    /// <summary>合并后的缓存文件名（放在 .qingyao 目录）。</summary>
    public const string CacheFileName = "modinfo.json";

    /// <summary>缓存条数上限，超了先丢最旧的（模组换版本后旧指纹也就没用了）。</summary>
    private const int MaxEntries = 600;

    /// <summary>一条模组信息：分类 + 当前实例对应的最新文件。</summary>
    public sealed class ModCat
    {
        public int ModId;
        public string Slug = "";
        /// <summary>中文分类（CurseForge 的 slug 转过来，跟 PCL 显示的一致）。</summary>
        public string[] Tags = Array.Empty<string>();
        /// <summary>本地 jar 在 CurseForge 上对应的文件 id（0 表示没识别到，不判更新）。</summary>
        public int LocalFileId;
        /// <summary>当前 MC 版本 + 加载器下最新的文件 id（0 表示该版本还没文件）。</summary>
        public int LatestFileId;
        /// <summary>最新文件的文件名（提示里显示）。</summary>
        public string LatestName = "";
        /// <summary>这份「最新文件」是按哪个 MC 版本 + 加载器算的，变了要重算。</summary>
        public string Scope = "";

        /// <summary>能不能确定「比最新版旧」：两头都识别到了且 fileId 不一样。</summary>
        public bool HasNewer => LocalFileId > 0 && LatestFileId > 0 && LocalFileId != LatestFileId;
    }

    /// <summary>jar 指纹 → 模组信息。</summary>
    public static readonly ConcurrentDictionary<uint, ModCat> ByFp = new();

    /// <summary>jar 路径|大小|修改时间 → 指纹。只在内存里，不落盘（下次进来重扫一遍，流式的很快）。</summary>
    public static readonly ConcurrentDictionary<string, uint> FileFp = new(StringComparer.Ordinal);

    /// <summary>Modrinth 兜底：工程 id → 中文分类。</summary>
    public static readonly ConcurrentDictionary<string, string[]> ModrinthCats = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Queue<uint> Order = new();
    private static readonly HashSet<uint> InFlight = new();
    private static readonly SemaphoreSlim Gate = new(1);
    private static string _path = "";

    /// <summary>CurseForge 模组分类 slug → PCL 里显示的中文名。</summary>
    private static readonly Dictionary<string, string> SlugZh = new(StringComparer.OrdinalIgnoreCase)
    {
        ["library-api"] = "支持库",
        ["performance"] = "性能优化",
        ["map-information"] = "信息显示",
        ["cosmetic"] = "装饰",
        ["decoration"] = "装饰",
        ["utility-qol"] = "实用工具",
        ["server-utility"] = "服务端实用",
        ["storage"] = "存储",
        ["technology"] = "科技",
        ["technology-processing"] = "处理",
        ["technology-player-transport"] = "玩家交通",
        ["technology-item-fluid-energy-transport"] = "物流",
        ["technology-farming"] = "农业",
        ["technology-energy"] = "能源",
        ["technology-automation"] = "自动化",
        ["technology-genetics"] = "遗传",
        ["magic"] = "魔法",
        ["adventure-rpg"] = "冒险 / RPG",
        ["world-gen"] = "世界生成",
        ["world-biomes"] = "生物群系",
        ["world-ores-resources"] = "矿物资源",
        ["world-structures"] = "结构",
        ["world-dimensions"] = "维度",
        ["world-mobs"] = "生物",
        ["armor-weapons-tools"] = "装备",
        ["mc-food"] = "食物",
        ["redstone"] = "红石",
        ["mc-miscellaneous"] = "杂项",
        ["mc-addons"] = "扩展",
        ["bug-fixes"] = "修复",
        ["education"] = "教育",
        ["skyblock"] = "空岛",
        ["horror"] = "恐怖",
        ["creativemode"] = "创造模式",
    };

    // ───────────────────────── 缓存 ─────────────────────────

    public static void Load(string path)
    {
        if (String.Equals(_path, path, StringComparison.Ordinal) && ByFp.Count > 0) return;
        _path = path;
        try
        {
            if (path.Length == 0 || !File.Exists(path)) return;
            var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (node is null) return;
            // v3 之前没存 fileId，保证下次联网时重算「最新文件」，但分类可以继续拿来用（断网也有标签）
            var legacy = (node["v"]?.GetValue<int>() ?? 0) < 4;

            if (node["m"] is JsonObject m)
            {
                foreach (var kv in m)
                {
                    if (!uint.TryParse(kv.Key, out var fp) || kv.Value is not JsonObject o) continue;
                    var cat = new ModCat
                    {
                        ModId = o["i"]?.GetValue<int>() ?? 0,
                        Slug = o["s"]?.ToString() ?? "",
                        Tags = (o["c"] as JsonArray)?.Select(v => v?.ToString() ?? "")
                            .Where(s => s.Length > 0).ToArray() ?? Array.Empty<string>(),
                        LocalFileId = o["fi"]?.GetValue<int>() ?? 0,
                        LatestFileId = o["lf"]?.GetValue<int>() ?? 0,
                        LatestName = o["lv"]?.ToString() ?? "",
                        Scope = o["sc"]?.ToString() ?? "",
                    };
                    if (cat.ModId <= 0 && cat.Tags.Length == 0) continue;
                    if (legacy) { cat.LocalFileId = 0; cat.LatestFileId = 0; cat.Scope = ""; }
                    ByFp[fp] = cat;
                    Order.Enqueue(fp);
                }
            }

            if (node["n"] is JsonObject n)
            {
                foreach (var kv in n)
                {
                    var tags = (kv.Value as JsonArray)?.Select(v => v?.ToString() ?? "")
                        .Where(s => s.Length > 0).ToArray();
                    if (tags is not null && tags.Length > 0) ModrinthCats[kv.Key] = tags;
                }
            }
        }
        catch
        {
            // 缓存坏了就当没有，重新问一遍网络
        }
    }

    public static void Save()
    {
        if (_path.Length == 0) return;
        try
        {
            var m = new JsonObject();
            // 超上限时按最近一次入库顺序保留新的那些（不额外存时间戳，省字节）
            var keep = new List<uint>();
            if (ByFp.Count > MaxEntries)
            {
                var arr = Order.ToArray();
                for (int i = arr.Length - 1; i >= 0 && keep.Count < MaxEntries; i--) keep.Add(arr[i]);
            }
            else
            {
                keep.AddRange(ByFp.Keys);
            }
            foreach (var fp in keep)
            {
                if (!ByFp.TryGetValue(fp, out var c)) continue;
                m[fp.ToString()] = new JsonObject
                {
                    ["i"] = c.ModId,
                    ["s"] = c.Slug,
                    ["c"] = new JsonArray(c.Tags.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
                    ["fi"] = c.LocalFileId,
                    ["lf"] = c.LatestFileId,
                    ["lv"] = c.LatestName,
                    ["sc"] = c.Scope,
                };
            }

            var n = new JsonObject();
            foreach (var kv in ModrinthCats)
                n[kv.Key] = new JsonArray(kv.Value.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray());

            var root = new JsonObject { ["v"] = 4, ["m"] = m, ["n"] = n };
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_path, root.ToJsonString());
        }
        catch { }
    }

    /// <summary>一个指纹对应的一条记录（没有就现建）。</summary>
    private static ModCat? Slot(uint fp, int modId = 0)
    {
        if (!ByFp.TryGetValue(fp, out var cat))
        {
            if (Order.Count >= MaxEntries) DropOldest();
            cat = new ModCat { ModId = modId };
            ByFp[fp] = cat;
            Order.Enqueue(fp);
            return cat;
        }
        if (modId > 0) cat.ModId = modId;
        return cat;
    }

    private static void DropOldest()
    {
        while (Order.Count >= MaxEntries)
        {
            var old = Order.Dequeue();
            if (!ByFp.TryGetValue(old, out var c))
            {
                if (Order.Count == 0) return;
                continue;
            }
            ByFp.TryRemove(old, out _);
            if (Order.Count == 0) return;
        }
    }

    // ───────────────────────── 指纹 ─────────────────────────

    /// <summary>CurseForge 认定的「空白」字节：\t \n \r 和空格，算指纹前要剔掉。</summary>
    private static bool IsWhitespace(byte b) => b is 0x09 or 0x0A or 0x0D or 0x20;

    /// <summary>
    /// CurseForge 的文件指纹：murmur2（32 位、seed = 1、little-endian），
    /// 输入是文件字节剔掉白空格后的序列，长度也用剔除后的长度。
    /// <para>用 8 KB 缓冲流式扫两遍，不把整个 jar 读进内存。</para>
    /// </summary>
    public static uint FingerprintFile(string file)
    {
        const uint M = 0x5bd1e995;
        const int R = 24;

        const int BufSize = 8192;
        var buffer = new byte[BufSize];

        // 第一遍：有效字节数（murmur2 的种子要带上长度）
        long len = 0;
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, BufSize, FileOptions.SequentialScan))
        {
            int read;
            while ((read = fs.Read(buffer, 0, BufSize)) > 0)
                for (int i = 0; i < read; i++) if (!IsWhitespace(buffer[i])) len++;
        }
        if (len == 0) return 0;

        uint h = 1u ^ (uint)len;
        long blocks = len / 4 * 4;
        long idx = 0;
        uint k = 0;
        int filled = 0;

        // 第二遍：按剔除空白后的 4 字节分组做 murmur2
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, BufSize, FileOptions.SequentialScan))
        {
            int read;
            while ((read = fs.Read(buffer, 0, BufSize)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    var b = buffer[i];
                    if (IsWhitespace(b)) continue;

                    k |= (uint)b << (8 * filled);
                    filled++;
                    idx++;

                    if (idx <= blocks && filled == 4)
                    {
                        uint kk = k;
                        kk *= M; kk ^= kk >> R; kk *= M;
                        h *= M; h ^= kk;
                        k = 0; filled = 0;
                    }
                }
            }
        }

        if (filled > 0)
        {
            h ^= k; h *= M;
        }

        h ^= h >> 13; h *= M; h ^= h >> 15;
        return h;
    }

    // ───────────────────────── 网络 ─────────────────────────

    /// <summary>
    /// 补齐这批 jar 的指纹、分类和「有没有新版」。<paramref name="scope"/> 是「MC 版本|加载器」，
    /// 换了实例就只重算最新文件那一段，分类还能继续用。
    /// </summary>
    public static async Task<bool> ResolveAsync(
        IReadOnlyList<(string Path, string Key)> jars,
        string scope,
        string mcVersion,
        int loaderType,
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var changed = false;

            // 步骤 1：把还没指纹的 jar 算一遍（只有新文件才算）
            foreach (var (path, key) in jars)
            {
                if (path.Length == 0 || key.Length == 0) continue;
                if (FileFp.ContainsKey(key)) continue;
                if (!File.Exists(path)) continue;
                try
                {
                    var fp = FingerprintFile(path);
                    if (fp == 0) continue;
                    FileFp[key] = fp;
                    changed = true;
                }
                catch { }
            }

            // 步骤 2：这批 jar 里还缺信息的指纹
            var pending = new List<uint>();
            foreach (var (_, key) in jars)
            {
                if (!FileFp.TryGetValue(key, out var fp)) continue;
                if (InFlight.Contains(fp)) continue;
                if (ByFp.TryGetValue(fp, out var cat) && cat.Tags.Length > 0 && cat.Scope == scope) continue;
                if (!pending.Contains(fp)) pending.Add(fp);
            }
            if (pending.Count == 0) return changed;

            foreach (var fp in pending) InFlight.Add(fp);
            try
            {
                // 步骤 3：指纹换 modId（一批最多 100 个，跟 PCL 一样带 gameId 432）
                var needId = pending.Where(fp => !ByFp.TryGetValue(fp, out var c) || c.ModId <= 0 || c.LocalFileId <= 0).ToList();
                if (needId.Count > 0)
                {
                    foreach (var chunk in needId.Chunk(100))
                    {
                        var map = await MatchAsync(chunk.ToList(), ct).ConfigureAwait(false);
                        foreach (var kv in map)
                        {
                            var cat = Slot(kv.Key, kv.Value.ModId);
                            cat.LocalFileId = kv.Value.FileId;
                            changed = true;
                        }
                    }
                }

                // 步骤 4：批量取工程详情（分类 + 当前版本/加载器的最新文件）
                var modIds = pending
                    .Select(fp => ByFp.TryGetValue(fp, out var c) ? c.ModId : 0)
                    .Where(id => id > 0)
                    .Distinct()
                    .ToList();

                if (modIds.Count > 0)
                {
                    foreach (var chunk in modIds.Chunk(100))
                    {
                        var projects = await ProjectsAsync(chunk.ToList(), mcVersion, loaderType, ct).ConfigureAwait(false);
                        foreach (var p in projects)
                        {
                            foreach (var entry in ByFp)
                            {
                                if (entry.Value.ModId != p.ModId) continue;
                                entry.Value.Tags = p.Tags;
                                entry.Value.Slug = p.Slug;
                                entry.Value.LatestFileId = p.LatestFileId;
                                entry.Value.LatestName = p.LatestName;
                                entry.Value.Scope = scope;
                            }
                            changed = true;
                        }
                    }
                }
            }
            finally
            {
                foreach (var fp in pending) InFlight.Remove(fp);
            }

            if (changed) Save();
            return changed;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>指纹 → (modId, 文件 id)。本地指纹是我们自己算的，用它的值当 key 最稳。</summary>
    private static async Task<Dictionary<uint, (int ModId, int FileId)>> MatchAsync(List<uint> fps, CancellationToken ct)
    {
        var map = new Dictionary<uint, (int ModId, int FileId)>();
        if (fps.Count == 0) return map;

        var body = new JsonObject
        {
            ["fingerprints"] = new JsonArray(fps.Select(f => (JsonNode)JsonValue.Create((long)f)!).ToArray()),
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, ModCurseForge.Api + "/fingerprints/432")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            using var resp = await ModCurseForge.Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return map;

            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var data = (JsonNode.Parse(text) as JsonObject)?["data"] as JsonObject;
            if (data?["exactMatches"] is not JsonArray matches) return map;

            foreach (var item in matches.OfType<JsonObject>())
            {
                var file = item["file"] as JsonObject;
                var modId = item["id"]?.GetValue<int>() ?? file?["modId"]?.GetValue<int>() ?? 0;
                if (modId <= 0) continue;
                var fileId = file?["id"]?.GetValue<int>() ?? 0;

                uint fp = 0;
                var fpNode = file?["fileFingerprint"] ?? file?["fingerprint"];
                if (fpNode is JsonValue fv)
                {
                    try { fp = (uint)fv.GetValue<long>(); }
                    catch { fp = 0; }
                }
                if (fp == 0) continue;
                map[fp] = (modId, fileId);
            }
        }
        catch { }
        return map;
    }

    private sealed class ProjectInfo
    {
        public int ModId;
        public string Slug = "";
        public string[] Tags = Array.Empty<string>();
        public int LatestFileId;
        public string LatestName = "";
    }

    /// <summary>批量取工程：分类 + 当前 MC 版本与本加载器下最新的那个文件。</summary>
    private static async Task<List<ProjectInfo>> ProjectsAsync(List<int> modIds, string mcVersion, int loaderType, CancellationToken ct)
    {
        var list = new List<ProjectInfo>();
        if (modIds.Count == 0) return list;

        // 跟 PCL 一样不带 gameVersion / modLoaderType 过滤：
        // 否则没有该版本的模组会被整条滤掉，连分类都拿不到
        var body = new JsonObject
        {
            ["modIds"] = new JsonArray(modIds.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, ModCurseForge.Api + "/mods")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            using var resp = await ModCurseForge.Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return list;

            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var data = (JsonNode.Parse(text) as JsonObject)?["data"] as JsonArray;
            if (data is null) return list;

            foreach (var p in data.OfType<JsonObject>())
            {
                var info = new ProjectInfo
                {
                    ModId = p["id"]?.GetValue<int>() ?? 0,
                    Slug = p["slug"]?.ToString() ?? "",
                };
                if (info.ModId <= 0) continue;

                // 分类：CurseForge 给 slug，翻成 PCL 那套中文
                var tags = new List<string>();
                if (p["categories"] is JsonArray cats)
                {
                    foreach (var c in cats.OfType<JsonObject>())
                    {
                        var slug = c["slug"]?.ToString() ?? "";
                        var name = c["name"]?.ToString() ?? "";
                        var zh = slug.Length > 0 && SlugZh.TryGetValue(slug, out var v) ? v : name;
                        if (zh.Length > 0 && !tags.Contains(zh)) tags.Add(zh);
                    }
                }
                info.Tags = tags.Take(3).ToArray();

                // 最新文件：加载器对得上、MC 版本正好是这个实例的，才拿来比（同版本取 fileId 最大的）
                if (p["latestFilesIndexes"] is JsonArray indexes)
                {
                    int best = 0;
                    string bestName = "";
                    foreach (var it in indexes.OfType<JsonObject>())
                    {
                        var gv = it["gameVersion"]?.ToString() ?? "";
                        if (mcVersion.Length > 0 && !String.Equals(gv, mcVersion, StringComparison.OrdinalIgnoreCase)) continue;
                        var ml = it["modLoader"]?.GetValue<int>() ?? 0;
                        if (loaderType > 0 && ml != loaderType) continue;
                        var fid = it["fileId"]?.GetValue<int>() ?? 0;
                        if (fid <= best) continue;
                        best = fid;
                        bestName = it["filename"]?.ToString() ?? "";
                    }
                    info.LatestFileId = best;
                    info.LatestName = bestName;
                }
                list.Add(info);
            }
        }
        catch { }
        return list;
    }
}
