using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>一条模组前置声明：谁要的、要哪个 modId、什么版本范围。</summary>
public sealed record ModDepInfo(string ModId, string OwnerId, string Range);

/// <summary>前置检查结果：缺哪些、扫了多少个 jar。</summary>
public sealed record ModDepCheck(IReadOnlyList<ModDepInfo> Missing, int ModCount);

/// <summary>
/// 实例模组前置检查：读每个 mod jar 的 fabric.mod.json（包括 fabric-api 那种把子模块
/// 塞在 META-INF/jars/ 里的），收集 id / provides，再看 depends 里有没有装不上的前置。
/// PCL 启动前也做这件事——缺前置 Fabric 会直接崩，所以这里先补装，补不上再讲清楚缺什么。
/// </summary>
public static class ModModDeps
{
    /// <summary>游戏与加载器自己就有的东西，不需要下载。</summary>
    private static readonly HashSet<string> Builtin = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "java", "fabricloader", "fabric-loader", "forge", "neoforge", "quilt_loader",
    };

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            $"{ModBase.AppName}/{ModBase.AppVersion} (mod dependency check)");
        return http;
    }

    /// <summary>扫一遍 mods 目录，返回缺失的前置。</summary>
    public static ModDepCheck Scan(string modsDir)
    {
        var provided = new HashSet<string>(Builtin, StringComparer.OrdinalIgnoreCase);
        var deps = new List<ModDepInfo>();
        if (!Directory.Exists(modsDir)) return new ModDepCheck(Array.Empty<ModDepInfo>(), 0);

        string[] jars;
        try
        {
            jars = Directory.GetFiles(modsDir, "*.jar");
        }
        catch
        {
            return new ModDepCheck(Array.Empty<ModDepInfo>(), 0);
        }

        foreach (var jar in jars)
        {
            try
            {
                using var zip = ZipFile.OpenRead(jar);
                ReadMeta(zip, provided, deps);

                // fabric-api 这种伞形包：子模块在 META-INF/jars/*.jar 里各带一份 fabric.mod.json
                foreach (var entry in zip.Entries.Where(e =>
                             e.FullName.StartsWith("META-INF/jars/", StringComparison.OrdinalIgnoreCase) &&
                             e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        using var ms = new MemoryStream();
                        using (var src = entry.Open()) src.CopyTo(ms);
                        ms.Position = 0;
                        using var inner = new ZipArchive(ms, ZipArchiveMode.Read);
                        ReadMeta(inner, provided, deps);
                    }
                    catch
                    {
                        // 嵌套 jar 坏了就跳过
                    }
                }
            }
            catch
            {
                // 不是 zip / 读不了就跳过
            }
        }

        var missing = deps
            .Where(d => !provided.Contains(d.ModId))
            .GroupBy(d => d.ModId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        return new ModDepCheck(missing, jars.Length);
    }

    private static void ReadMeta(ZipArchive zip, HashSet<string> provided, List<ModDepInfo> deps)
    {
        var entry = zip.GetEntry("fabric.mod.json");
        if (entry is null) return;

        JsonObject? obj;
        try
        {
            using var ms = new MemoryStream();
            using (var s = entry.Open()) s.CopyTo(ms);
            obj = JsonNode.Parse(ms.ToArray()) as JsonObject;
        }
        catch
        {
            return;
        }
        if (obj is null) return;

        var id = obj["id"]?.ToString() ?? "";
        if (id.Length > 0) provided.Add(id);

        if (obj["provides"] is JsonArray provides)
        {
            foreach (var p in provides)
            {
                var pid = p is JsonValue pv ? pv.ToString() : (p as JsonObject)?["id"]?.ToString();
                if (!string.IsNullOrWhiteSpace(pid)) provided.Add(pid!);
            }
        }

        if (obj["depends"] is not JsonObject depends) return;
        foreach (var kv in depends)
        {
            if (Builtin.Contains(kv.Key)) continue;
            deps.Add(new ModDepInfo(kv.Key, id, kv.Value?.ToString() ?? ""));
        }
    }

    /// <summary>
    /// 按 modId 去 Modrinth（找不到再试 CurseForge）把前置装进实例 mods。
    /// 返回装上的和没装上的 modId。
    /// </summary>
    public static async Task<(List<string> Installed, List<string> Failed)> AutoInstallAsync(
        IReadOnlyList<ModDepInfo> missing, string modsDir, string gameVersion, string loader,
        CancellationToken ct = default)
    {
        var installed = new List<string>();
        var failed = new List<string>();
        if (missing.Count == 0) return (installed, failed);

        try
        {
            Directory.CreateDirectory(modsDir);
        }
        catch
        {
            return (installed, missing.Select(m => m.ModId).ToList());
        }

        foreach (var dep in missing)
        {
            ct.ThrowIfCancellationRequested();
            var ok = await TryInstallAsync(dep.ModId, modsDir, gameVersion, loader, ct).ConfigureAwait(false);
            if (ok) installed.Add(dep.ModId);
            else failed.Add(dep.ModId);
        }

        return (installed, failed);
    }

    /// <summary>把「谁需要什么」拼成人能看的一句话。</summary>
    public static string Describe(IReadOnlyList<ModDepInfo> missing)
    {
        var parts = missing
            .Select(m => m.OwnerId.Length > 0 ? $"{m.ModId}（{m.OwnerId} 需要）" : m.ModId)
            .Distinct()
            .Take(3)
            .ToList();
        var text = string.Join("、", parts);
        return missing.Count > parts.Count ? $"{text} 等 {missing.Count} 个前置" : text;
    }

    private static string Normalize(string? s) =>
        (s ?? "").Replace("-", "").Replace("_", "").Replace(" ", "").ToLowerInvariant();

    private static async Task<bool> TryInstallAsync(
        string modId, string modsDir, string gameVersion, string loader, CancellationToken ct)
    {
        // 1) Modrinth：modId 常常和项目 slug 不是一回事（mezz_config → mezzconfig），
        //    带下划线的词 Modrinth 搜不到，所以要挨个变体试一遍
        try
        {
            var norm = Normalize(modId);
            var queries = new List<string> { modId };
            var spaced = modId.Replace('_', ' ').Replace('-', ' ').Trim();
            if (spaced != modId && spaced.Length > 0) queries.Add(spaced);
            var joined = modId.Replace("_", "").Replace("-", "").Replace(" ", "");
            if (joined != modId && joined.Length > 0) queries.Add(joined);

            CommunityHit? hit = null;
            foreach (var q in queries)
            {
                foreach (var version in new[] { gameVersion, "" })
                {
                    var page = await ModCommunity.SearchAsync("mod", q, "relevance", version, "", loader, 0, 10, ct)
                        .ConfigureAwait(false);
                    var cands = page.Hits.Where(h => h.Id.Length > 0).ToList();
                    if (cands.Count == 0) continue;
                    hit = cands.FirstOrDefault(h => Normalize(h.Slug) == norm)
                          ?? cands.FirstOrDefault(h => Normalize(h.Title) == norm);
                    // 变体全试完仍然没有同名项目时，退到最相关的那个
                    if (hit is null && q == queries[^1] && version.Length == 0) hit = cands[0];
                    if (hit is not null) break;
                }
                if (hit is not null) break;
            }

            if (hit is not null)
            {
                var picked = await ModCommunity.PickFileAsync(hit.Id, "mod", gameVersion, loader, ct)
                    .ConfigureAwait(false)
                    ?? await ModCommunity.PickFileAsync(hit.Id, "mod", gameVersion, "", ct).ConfigureAwait(false);
                if (picked is not null && await DownloadToAsync(picked.Value.Url, picked.Value.FileName, modsDir, ct)
                        .ConfigureAwait(false))
                    return true;
            }
        }
        catch
        {
            // 落到 CurseForge
        }

        // 2) CurseForge 兜底
        try
        {
            var page = await ModCurseForge.SearchAsync("mod", modId, "relevance", gameVersion, loader, 0, 10, ct)
                .ConfigureAwait(false);
            var hit = page.Hits.FirstOrDefault();
            if (hit is null) return false;

            var files = await ModCurseForge.FilesAsync(hit.Id, gameVersion, loader, ct).ConfigureAwait(false);
            var file = files.FirstOrDefault(f => f.Url is { Length: > 0 } && f.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                       ?? files.FirstOrDefault(f => f.Url is { Length: > 0 });
            if (file?.Url is not { Length: > 0 } url) return false;
            var name = file.FileName is { Length: > 0 } fn ? fn : Path.GetFileName(new Uri(url).AbsolutePath);
            return await DownloadToAsync(url, name, modsDir, ct).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> DownloadToAsync(string url, string fileName, string dir, CancellationToken ct)
    {
        try
        {
            var safeName = string.IsNullOrWhiteSpace(fileName) ? "dependency.jar" : fileName;
            var target = UniquePath(Path.Combine(dir, safeName));
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var tmp = target + ".part";
            await using (var src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }
            File.Move(tmp, target, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; i < 100; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return path;
    }
}
