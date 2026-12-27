using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>整合包里一个待下载的文件。</summary>
public sealed record ModPackFile(string Path, string Url, string FileName, string Label, long Size, string Sha1 = "")
{
    public bool Manual => Url.Length == 0;
}

/// <summary>拖进启动器的整合包，识别出来的信息。</summary>
public sealed record ModPackInfo(
    bool Ok,
    string Message,
    string Kind,
    string Name,
    string Version,
    string Author,
    string Minecraft,
    string Loader,
    string LoaderVersion,
    IReadOnlyList<ModPackFile> Files,
    string? SourceDir,
    string? TempDir,
    string? JarPath = null)
{
    public string SourceLabel => Kind switch
    {
        "curseforge" => "CurseForge 整合包",
        "modrinth" => "Modrinth 整合包",
        "twitch" => "CurseForge 整合包（旧版导出）",
        "raw" => "本地整合包压缩文件",
        "jar" => "模组文件",
        _ => "未知来源",
    };

    public string LoaderLabel => Loader switch
    {
        "fabric" => $"Fabric {LoaderVersion}",
        "forge" => $"Forge {LoaderVersion}",
        "neoforge" => $"NeoForge {LoaderVersion}",
        "quilt" => $"Quilt {LoaderVersion}",
        _ => "原版",
    };

    public int ManualCount => Files.Count(f => f.Manual);

    public static ModPackInfo Fail(string message) =>
        new(false, message, "", "", "", "", "", "", "", Array.Empty<ModPackFile>(), null, null);
}

public sealed record ModPackResult(
    bool Ok,
    string Message,
    string InstanceId,
    int Downloaded,
    int Skipped,
    IReadOnlyList<string> Notes);

/// <summary>
/// 拖拽安装：把整合包 zip / .mrpack / 单个 mod jar 认出来，装好对应的原版 + 加载器，
/// 再把整合包里的文件下到游戏目录（PCL 的“拖到启动器上就装”那一套）。
/// </summary>
public static class ModPack
{
    private const string Api = "https://api.curseforge.com/v1";

    /// <summary>CurseForge 官方 API Key（PCL 内置的是同一个，公开分发用）。</summary>
    private const string CurseForgeKey = "$2a$10$OeP2/5lw0Tcp2EpJ74e22eAqDUqLCyqI2KgUSZpB3Rjc6EAwZ2NY2";

    private static readonly HttpClient Cf = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15),
        })
        { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.Add("x-api-key", CurseForgeKey);
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Qingyao/{ModBase.AppVersion} (Avalonia)");
        return client;
    }

    // ───────────────────────── 识别 ─────────────────────────

    /// <summary>看一个拖进来的路径到底是什么：整合包、模组，还是一个目录。</summary>
    public static async Task<ModPackInfo> InspectAsync(string path, CancellationToken ct = default)
    {
        try
        {
            if (Directory.Exists(path))
                return await InspectDirAsync(path, null, ct).ConfigureAwait(false);
            if (!File.Exists(path))
                return ModPackInfo.Fail("找不到这个文件。");

            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".jar")
            {
                var name = Path.GetFileName(path);
                var size = new FileInfo(path).Length;
                var file = new ModPackFile("mods/" + name, "", name, Path.GetFileNameWithoutExtension(path), size);
                return new ModPackInfo(true, "", "jar", Path.GetFileNameWithoutExtension(path), "", "", "", "", "",
                    new[] { file }, null, null, path);
            }

            if (ext is not (".zip" or ".mrpack"))
                return ModPackInfo.Fail("只认识 .zip / .mrpack 整合包和 .jar 模组。");

            var temp = Path.Combine(Path.GetTempPath(), "qingyao-pack-" + Guid.NewGuid().ToString("N")[..10]);
            Directory.CreateDirectory(temp);
            try
            {
                ZipFile.ExtractToDirectory(path, temp, true);
            }
            catch (Exception ex)
            {
                try { Directory.Delete(temp, true); } catch { }
                return ModPackInfo.Fail($"解压失败：{ex.Message}");
            }

            var info = await InspectDirAsync(temp, temp, ct).ConfigureAwait(false);
            if (!info.Ok)
            {
                try { Directory.Delete(temp, true); } catch { }
                return info;
            }
            return info;
        }
        catch (Exception ex)
        {
            return ModPackInfo.Fail(ex.Message);
        }
    }

    private static async Task<ModPackInfo> InspectDirAsync(string dir, string? temp, CancellationToken ct)
    {
        // 有的压缩包会把内容再套一层文件夹，往下钻最多 3 层
        var root = dir;
        for (var i = 0; i < 3 && !HasPackMarker(root); i++)
        {
            var subDirs = Directory.GetDirectories(root).Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal)).ToArray();
            var files = Directory.GetFiles(root);
            if (files.Length == 0 && subDirs.Length == 1) { root = subDirs[0]; continue; }
            break;
        }

        var manifest = Path.Combine(root, "manifest.json");
        if (File.Exists(manifest))
        {
            var info = await ParseCurseForgeAsync(manifest, root, temp, "curseforge", ct).ConfigureAwait(false);
            if (info.Ok) return info;
        }

        var modrinth = Path.Combine(root, "modrinth.index.json");
        if (File.Exists(modrinth))
        {
            var info = ParseModrinth(modrinth, root, temp);
            if (info.Ok) return info;
        }

        var twitch = Path.Combine(root, "minecraftinstance.json");
        if (File.Exists(twitch))
        {
            var info = await ParseTwitchAsync(twitch, root, temp, ct).ConfigureAwait(false);
            if (info.Ok) return info;
        }

        // 没有清单，但里面有 mods / config 这类目录：按“本地整合包”直接解压安装
        var known = new[] { "mods", "config", "resourcepacks", "shaderpacks", "saves", "scripts", "defaultconfigs" };
        if (known.Any(k => Directory.Exists(Path.Combine(root, k))))
        {
            var name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar));
            var mc = TryReadMcVersion(root);
            return new ModPackInfo(true, "", "raw", string.IsNullOrWhiteSpace(name) ? "本地整合包" : name, "", "", mc, "", "",
                Array.Empty<ModPackFile>(), root, temp);
        }

        return ModPackInfo.Fail("这个压缩包不像 Minecraft 整合包：既没有 manifest.json / modrinth.index.json，也没有 mods、config 目录。");
    }

    private static bool HasPackMarker(string dir) =>
        File.Exists(Path.Combine(dir, "manifest.json"))
        || File.Exists(Path.Combine(dir, "modrinth.index.json"))
        || File.Exists(Path.Combine(dir, "minecraftinstance.json"));

    /// <summary>本地整合包里若自带 versions/&lt;id&gt;/&lt;id&gt;.json，顺手把版本号读出来。</summary>
    private static string TryReadMcVersion(string root)
    {
        try
        {
            var versions = Path.Combine(root, "versions");
            if (!Directory.Exists(versions)) return "";
            foreach (var dir in Directory.GetDirectories(versions))
            {
                var json = Path.Combine(dir, Path.GetFileName(dir) + ".json");
                if (!File.Exists(json)) continue;
                var node = JsonNode.Parse(File.ReadAllText(json))?.AsObject();
                var id = node?["id"]?.ToString();
                if (!string.IsNullOrWhiteSpace(id)) return id!;
            }
        }
        catch { }
        return "";
    }

    private static (string Loader, string Version) SplitLoader(string raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return ("", "");
        var dash = text.IndexOf('-');
        if (dash <= 0) return ("", "");
        var loader = text[..dash].ToLowerInvariant();
        var version = text[(dash + 1)..];
        return loader switch
        {
            "fabric" => ("fabric", version),
            "forge" => ("forge", version),
            "neoforge" => ("neoforge", version),
            "quilt" => ("quilt", version),
            _ => ("", ""),
        };
    }

    // ───────────────────────── CurseForge ─────────────────────────

    private static async Task<ModPackInfo> ParseCurseForgeAsync(string manifestPath, string root, string? temp, string kind, CancellationToken ct)
    {
        try
        {
            var node = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false))?.AsObject();
            if (node is null) return ModPackInfo.Fail("manifest.json 解析失败。");

            var mcNode = node["minecraft"] as JsonObject;
            var mc = mcNode?["version"]?.ToString() ?? "";
            if (mc.Length == 0) return ModPackInfo.Fail("manifest.json 里没有写 Minecraft 版本。");

            var loader = "";
            var loaderVersion = "";
            if (mcNode?["modLoaders"] is JsonArray loaders && loaders.Count > 0)
            {
                var primary = loaders.FirstOrDefault(n => (bool?)n?["primary"] == true) ?? loaders[0];
                (loader, loaderVersion) = SplitLoader(primary?["id"]?.ToString() ?? "");
            }

            var overridesName = node["overrides"]?.ToString();
            var overrides = string.IsNullOrWhiteSpace(overridesName) ? Path.Combine(root, "overrides") : Path.Combine(root, overridesName!);
            if (!Directory.Exists(overrides)) overrides = Path.Combine(root, "overrides");
            if (!Directory.Exists(overrides)) overrides = "";

            var files = await CurseForgeFilesAsync(node["files"] as JsonArray, ct).ConfigureAwait(false);

            return new ModPackInfo(true, "", kind,
                node["name"]?.ToString() ?? "未命名整合包",
                node["version"]?.ToString() ?? "",
                node["author"]?.ToString() ?? "",
                mc, loader, loaderVersion, files,
                overrides.Length > 0 ? overrides : null, temp);
        }
        catch (Exception ex)
        {
            return ModPackInfo.Fail($"读 manifest.json 出错：{ex.Message}");
        }
    }

    /// <summary>
    /// 拿每个文件的下载地址。CurseForge 的批量 POST 接口在部分网络下被 CDN 拒（403），
    /// 所以逐文件走 /mods/{id}/files/{fileId}，作者关掉第三方下载时再试 download-url。
    /// </summary>
    private static async Task<List<ModPackFile>> CurseForgeFilesAsync(JsonArray? files, CancellationToken ct)
    {
        if (files is null) return new List<ModPackFile>();

        var jobs = new List<(int ProjectId, int FileId)>();
        foreach (var item in files)
        {
            var pid = (int?)item?["projectID"];
            var fid = (int?)item?["fileID"];
            if (pid is null || fid is null) continue;
            jobs.Add((pid.Value, fid.Value));
        }
        if (jobs.Count == 0) return new List<ModPackFile>();

        var results = new ModPackFile?[jobs.Count];
        var gate = new SemaphoreSlim(4);
        var tasks = jobs.Select(async (job, index) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                results[index] = await CurseForgeFileAsync(job.ProjectId, job.FileId, ct).ConfigureAwait(false);
            }
            catch
            {
                results[index] = new ModPackFile("", "", "", $"项目 {job.ProjectId} / 文件 {job.FileId}", 0);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);

        return results.Where(r => r is not null).Select(r => r!).ToList();
    }

    private static async Task<ModPackFile> CurseForgeFileAsync(int projectId, int fileId, CancellationToken ct)
    {
        var fallback = new ModPackFile("", "", "", $"项目 {projectId} / 文件 {fileId}", 0);
        var text = await Cf.GetStringAsync($"{Api}/mods/{projectId}/files/{fileId}", ct).ConfigureAwait(false);
        var node = JsonNode.Parse(text)?["data"] as JsonObject;
        if (node is null) return fallback;

        var fileName = node["fileName"]?.ToString() ?? "";
        var label = node["displayName"]?.ToString() ?? fileName;
        var size = (long?)node["fileLength"] ?? 0;
        var url = node["downloadUrl"]?.ToString() ?? "";

        if (url.Length == 0)
        {
            try
            {
                var urlText = await Cf.GetStringAsync($"{Api}/mods/{projectId}/files/{fileId}/download-url", ct).ConfigureAwait(false);
                url = JsonNode.Parse(urlText)?["data"]?.ToString() ?? "";
            }
            catch
            {
                // 拿不到就留空，安装时会列进“需手动下载”
            }
        }

        if (fileName.Length == 0)
            return fallback with { Label = label.Length > 0 ? label : fallback.Label };
        return new ModPackFile(url.Length > 0 ? "mods/" + fileName : "", url, fileName, label, size);
    }

    // ───────────────────────── Modrinth ─────────────────────────

    private static ModPackInfo ParseModrinth(string indexPath, string root, string? temp)
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(indexPath))?.AsObject();
            if (node is null) return ModPackInfo.Fail("modrinth.index.json 解析失败。");

            var deps = node["dependencies"] as JsonObject;
            var mc = deps?["minecraft"]?.ToString() ?? "";
            var loader = "";
            var loaderVersion = "";
            foreach (var key in new[] { "fabric-loader", "forge", "neoforge", "quilt-loader" })
            {
                var v = deps?[key]?.ToString();
                if (string.IsNullOrWhiteSpace(v)) continue;
                loader = key.Replace("-loader", "", StringComparison.Ordinal);
                loaderVersion = v!;
                break;
            }

            var files = new List<ModPackFile>();
            if (node["files"] is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    var path = item?["path"]?.ToString() ?? "";
                    var url = (item?["downloads"] as JsonArray)?.FirstOrDefault()?.ToString() ?? "";
                    var sha1 = item?["hashes"]?["sha1"]?.ToString() ?? "";
                    var size = (long?)item?["fileSize"] ?? 0;
                    if (path.Length == 0) continue;
                    var name = Path.GetFileName(path);
                    files.Add(new ModPackFile(path, url, name, name, size, sha1));
                }
            }

            var overrides = Path.Combine(root, "overrides");
            var clientOverrides = Path.Combine(root, "client-overrides");
            if (!Directory.Exists(overrides)) overrides = clientOverrides;

            return new ModPackInfo(true, "", "modrinth",
                node["name"]?.ToString() ?? "未命名整合包",
                node["versionId"]?.ToString() ?? "",
                "",
                mc, loader, loaderVersion, files,
                Directory.Exists(overrides) ? overrides : null, temp);
        }
        catch (Exception ex)
        {
            return ModPackInfo.Fail($"读 modrinth.index.json 出错：{ex.Message}");
        }
    }

    // ───────────────────────── Twitch（旧版导出） ─────────────────────────

    private static async Task<ModPackInfo> ParseTwitchAsync(string path, string root, string? temp, CancellationToken ct)
    {
        try
        {
            var node = JsonNode.Parse(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false))?.AsObject();
            if (node is null) return ModPackInfo.Fail("minecraftinstance.json 解析失败。");

            var baseLoader = node["baseModLoader"] as JsonObject;
            var mc = baseLoader?["minecraftVersion"]?.ToString() ?? "";
            var loader = "";
            var loaderVersion = "";
            var forge = baseLoader?["forgeVersion"]?.ToString();
            var fabric = baseLoader?["fabricLoaderVersion"]?.ToString();
            if (!string.IsNullOrWhiteSpace(fabric)) { loader = "fabric"; loaderVersion = fabric!; }
            else if (!string.IsNullOrWhiteSpace(forge)) { loader = "forge"; loaderVersion = forge!; }

            var files = new List<ModPackFile>();
            if (node["installedMods"] is JsonArray mods)
            {
                foreach (var item in mods)
                {
                    var fileName = item?["fileName"]?.ToString() ?? "";
                    var pid = (int?)item?["projectID"];
                    var fid = (int?)item?["fileID"];
                    if (fileName.Length == 0 || pid is null || fid is null) continue;
                    files.Add(new ModPackFile("", "", fileName, item?["name"]?.ToString() ?? fileName, 0));
                    files[^1] = files[^1] with { Label = $"{pid}/{fid}|{files[^1].Label}" };
                }
            }

            // 复用手动项的解析：把 pid/fid 交给 CurseForge 批量接口
            var resolved = new List<ModPackFile>();
            foreach (var item in files)
            {
                var parts = item.Label.Split('|', 2);
                var ids = parts[0].Split('/');
                var label = parts.Length > 1 ? parts[1] : item.FileName;
                if (ids.Length == 2 && int.TryParse(ids[0], out var pid) && int.TryParse(ids[1], out var fid))
                {
                    var arr = new JsonArray { new JsonObject { ["projectID"] = pid, ["fileID"] = fid } };
                    var fetched = await CurseForgeFilesAsync(arr, ct).ConfigureAwait(false);
                    if (fetched.Count > 0) { resolved.Add(fetched[0] with { Label = label }); continue; }
                }
                resolved.Add(item with { Label = label });
            }

            var overrides = Path.Combine(root, "overrides");
            return new ModPackInfo(true, "", "twitch",
                node["name"]?.ToString() ?? "未命名整合包",
                "", "",
                mc, loader, loaderVersion, resolved,
                Directory.Exists(overrides) ? overrides : null, temp);
        }
        catch (Exception ex)
        {
            return ModPackInfo.Fail($"读 minecraftinstance.json 出错：{ex.Message}");
        }
    }

    // ───────────────────────── 安装 ─────────────────────────

    public static async Task<ModPackResult> InstallAsync(
        ModPackInfo pack,
        string instanceName,
        string gameRoot,
        IProgress<InstallProgress>? progress,
        CancellationToken ct = default,
        string? currentVersionId = null)
    {
        var notes = new List<string>();
        try
        {
            Directory.CreateDirectory(gameRoot);
            var versionsDir = Path.Combine(gameRoot, "versions");
            Directory.CreateDirectory(versionsDir);

            // 单个模组：直接丢进当前版本自己的 mods（版本隔离）
            if (pack.Kind == "jar")
            {
                if (pack.JarPath is null || !File.Exists(pack.JarPath))
                    return new ModPackResult(false, "这个 jar 找不到了。", "", 0, 0, notes);
                var name = Path.GetFileName(pack.JarPath);
                var jarDir = Path.Combine(ModInstance.Dir(gameRoot, currentVersionId), "mods");
                Directory.CreateDirectory(jarDir);
                var target = Path.Combine(jarDir, name);
                progress?.Report(new InstallProgress("模组", 0, 1, name, 0, 0, $"正在放进 mods：{name}"));
                File.Copy(pack.JarPath, target, true);
                return new ModPackResult(true, $"{name} 已放进 mods 目录。", "", 1, 0, notes);
            }

            var safeName = SafeName(instanceName);
            if (safeName.Length == 0) safeName = SafeName(pack.Name);
            if (safeName.Length == 0) safeName = "整合包";
            if (Directory.Exists(Path.Combine(versionsDir, safeName)))
                return new ModPackResult(false, $"已经有叫「{safeName}」的实例了，改个名字再装。", "", 0, 0, notes);

            var mc = pack.Minecraft;
            if (mc.Length == 0)
                return new ModPackResult(false, "这个整合包没写要哪个 Minecraft 版本，装不了。", "", 0, 0, notes);

            var services = ModServices.Shared;

            // 1. 原版
            if (!File.Exists(Path.Combine(versionsDir, mc, mc + ".json")))
            {
                progress?.Report(new InstallProgress("原版", 0, 1, mc, 0, 0, $"先装原版 {mc}…"));
                await services.Installer.InstallAsync(mc, gameRoot, progress, ct).ConfigureAwait(false);
            }

            // 2. 加载器
            var baseId = mc;
            if (pack.Loader.Length > 0 && pack.LoaderVersion.Length > 0)
            {
                var http = services.Http;
                LoaderInstallResult result = pack.Loader switch
                {
                    "fabric" => await ModLoaders.InstallFabricAsync(http, mc, pack.LoaderVersion, gameRoot, progress, ct).ConfigureAwait(false),
                    "forge" => await ModLoaders.InstallForgeAsync(http, mc, pack.LoaderVersion, gameRoot, FindJava(gameRoot), progress, ct).ConfigureAwait(false),
                    "neoforge" => await ModLoaders.InstallNeoForgeAsync(http, mc, pack.LoaderVersion, "", gameRoot, FindJava(gameRoot), progress, ct).ConfigureAwait(false),
                    _ => new LoaderInstallResult(false, "", $"整合包要的 {pack.Loader} 还没接。"),
                };
                if (!result.Ok)
                    return new ModPackResult(false, $"加载器没装成：{result.Message}", "", 0, 0, notes);
                if (result.VersionId.Length > 0) baseId = result.VersionId;
            }

            // 3. 按整合包名字建实例目录（复制一份，原来的加载器实例留着不动）
            var finalId = CloneInstance(gameRoot, baseId, safeName);

            // 4. 覆盖文件（config / resourcepacks / 自带 mods 等）——铺进这个版本自己的目录
            var instanceDir = Path.Combine(versionsDir, finalId);
            Directory.CreateDirectory(instanceDir);
            Directory.CreateDirectory(Path.Combine(instanceDir, "mods"));
            if (pack.SourceDir is not null && Directory.Exists(pack.SourceDir))
            {
                progress?.Report(new InstallProgress("解压覆盖文件", 0, 1, "", 0, 0, "正在把整合包自带的配置和资源铺进版本目录…"));
                var copied = CopyTree(pack.SourceDir, instanceDir, 0);
                notes.Add($"自带文件 {copied} 个已铺好");
            }

            // 5. 下文件
            var pending = pack.Files.Where(f => !f.Manual && f.Path.Length > 0 && f.Url.Length > 0).ToList();
            var downloaded = 0;
            var skipped = 0;
            var failed = new List<string>();

            if (pending.Count > 0)
            {
                progress?.Report(new InstallProgress("整合包文件", 0, pending.Count, "", 0, 0, $"准备下载 {pending.Count} 个文件…"));
                var done = 0;
                var gate = new SemaphoreSlim(4);
                var tasks = pending.Select(async file =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var target = Path.Combine(instanceDir, file.Path.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        if (File.Exists(target) && (file.Size <= 0 || new FileInfo(target).Length == file.Size))
                        {
                            Interlocked.Increment(ref skipped);
                            return;
                        }
                        await DownloadToAsync(file.Url, target, ct).ConfigureAwait(false);
                        Interlocked.Increment(ref downloaded);
                    }
                    catch (Exception ex)
                    {
                        lock (failed) failed.Add($"{file.FileName}：{ex.Message}");
                    }
                    finally
                    {
                        var now = Interlocked.Increment(ref done);
                        progress?.Report(new InstallProgress("整合包文件", now, pending.Count, file.FileName, 0, 0,
                            $"正在下载 {file.FileName}（{now}/{pending.Count}）"));
                        gate.Release();
                    }
                }).ToList();
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            // 同一个 mod 的不同文件名（CurseForge 与 Modrinth 命名不一样）会重复加载，把旧的挪进 mods/.backup
            var deduped = DedupMods(instanceDir);
            if (deduped.Count > 0)
                notes.Add($"mods 里有 {deduped.Count} 个重复模组已挪进 mods/.backup：{string.Join("、", deduped.Take(5))}");

            foreach (var item in pack.Files.Where(f => f.Manual))
                failed.Add($"{item.Label}（作者关闭了第三方下载）");

            var summary = $"{finalId} 装好了";
            if (downloaded > 0) summary += $"，下载 {downloaded} 个文件";
            if (skipped > 0) summary += $"，{skipped} 个已存在跳过";
            if (failed.Count > 0) summary += $"，{failed.Count} 个没下成";
            summary += "。";

            return new ModPackResult(true, summary, finalId, downloaded, skipped, failed.Count > 0 ? failed : notes);
        }
        catch (Exception ex)
        {
            return new ModPackResult(false, $"安装失败：{ex.Message}", "", 0, 0, notes);
        }
    }

    private static string? FindJava(string gameRoot)
    {
        try
        {
            var cfg = ModServices.Shared.Config;
            var runtimes = ModJava.Detect(gameRoot, cfg.JavaPath);
            var best = ModJava.PickBest(runtimes, 17) ?? runtimes.FirstOrDefault();
            return best?.ExePath;
        }
        catch
        {
            return null;
        }
    }

    private static async Task DownloadToAsync(string url, string target, CancellationToken ct)
    {
        var part = target + ".part";
        using (var resp = await Cf.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            await using var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            await input.CopyToAsync(output, ct).ConfigureAwait(false);
        }
        if (File.Exists(target)) File.Delete(target);
        File.Move(part, target);
    }

    /// <summary>把整合包里的文件铺进游戏目录；返回复制的文件数。</summary>
    private static int CopyTree(string from, string to, int depth)
    {
        if (depth > 24) return 0;
        var count = 0;
        try
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from))
            {
                var name = Path.GetFileName(file);
                if (depth == 0 && (name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)
                                   || name.Equals("modrinth.index.json", StringComparison.OrdinalIgnoreCase)
                                   || name.Equals("minecraftinstance.json", StringComparison.OrdinalIgnoreCase)))
                    continue;
                var target = Path.Combine(to, name);
                try
                {
                    File.Copy(file, target, true);
                    count++;
                }
                catch { }
            }
            foreach (var dir in Directory.GetDirectories(from))
                count += CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)), depth + 1);
        }
        catch { }
        return count;
    }

    /// <summary>
    /// 用加载器版本复制出一份独立实例（目录名、json 文件名、json 里的 id 一起换成实例名）。
    /// 复制而不是改名：同一个加载器版本可能同时被别的基础实例用着，搬走会把它们弄丢。
    /// </summary>
    private static string CloneInstance(string gameRoot, string fromId, string toName)
    {
        if (string.IsNullOrWhiteSpace(fromId) || string.IsNullOrWhiteSpace(toName)) return fromId;
        if (string.Equals(fromId, toName, StringComparison.Ordinal)) return fromId;

        var versions = Path.Combine(gameRoot, "versions");
        var src = Path.Combine(versions, fromId);
        var dst = Path.Combine(versions, toName);
        if (!Directory.Exists(src) || Directory.Exists(dst)) return fromId;

        try
        {
            CopyDir(src, dst);

            var srcJson = Path.Combine(dst, fromId + ".json");
            var dstJson = Path.Combine(dst, toName + ".json");
            if (File.Exists(srcJson))
            {
                var text = File.ReadAllText(srcJson);
                try
                {
                    var node = JsonNode.Parse(text)!.AsObject();
                    node["id"] = toName;
                    text = node.ToJsonString();
                }
                catch { }
                File.WriteAllText(dstJson, text);
                if (!string.Equals(srcJson, dstJson, StringComparison.OrdinalIgnoreCase)) File.Delete(srcJson);
            }

            var srcJar = Path.Combine(dst, fromId + ".jar");
            if (File.Exists(srcJar)) File.Move(srcJar, Path.Combine(dst, toName + ".jar"));

            return toName;
        }
        catch
        {
            try { if (Directory.Exists(dst)) Directory.Delete(dst, true); } catch { }
            return fromId;
        }
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(from))
            CopyDir(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    /// <summary>
    /// mods 目录里同一个 mod（fabric.mod.json 的 id 相同）出现多份时，只留最新的那份，
    /// 其余挪进 mods/.backup —— 两份 Fabric API 同时加载会直接把游戏搞崩。
    /// </summary>
    private static List<string> DedupMods(string gameRoot)
    {
        var moved = new List<string>();
        var mods = Path.Combine(gameRoot, "mods");
        if (!Directory.Exists(mods)) return moved;

        var backup = Path.Combine(mods, ".backup");
        var keep = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var jar in Directory.GetFiles(mods, "*.jar").OrderBy(f => File.GetLastWriteTimeUtc(f)))
        {
            var id = ReadModId(jar);
            if (id.Length == 0) continue;
            if (keep.TryGetValue(id, out var older))
            {
                try
                {
                    Directory.CreateDirectory(backup);
                    File.Move(older, Path.Combine(backup, Path.GetFileName(older)), true);
                    moved.Add(Path.GetFileName(older));
                }
                catch
                {
                    continue;
                }
            }
            keep[id] = jar;
        }
        return moved;
    }

    /// <summary>从 jar 里读 mod id（Fabric 看 fabric.mod.json，Forge/NeoForge 看 mods.toml）。</summary>
    private static string ReadModId(string jarPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            var fabric = zip.GetEntry("fabric.mod.json");
            if (fabric is not null)
            {
                using var stream = fabric.Open();
                var node = JsonNode.Parse(stream);
                var id = node?["id"]?.ToString();
                if (!string.IsNullOrWhiteSpace(id)) return id!;
            }

            var toml = zip.GetEntry("META-INF/mods.toml") ?? zip.GetEntry("META-INF/neoforge.mods.toml");
            if (toml is not null)
            {
                using var stream = toml.Open();
                using var reader = new StreamReader(stream);
                var text = reader.ReadToEnd();
                var match = System.Text.RegularExpressions.Regex.Match(text, "(?m)^\\s*modId\\s*=\\s*[\"']([^\"']+)[\"']");
                if (match.Success) return match.Groups[1].Value;
            }
        }
        catch
        {
            // jar 坏了或者不是模组就跳过
        }
        return "";
    }

    /// <summary>实例名去掉文件系统不认的字符（PCL 对实例名的要求一样）。</summary>
    public static string SafeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder();
        foreach (var ch in name.Trim())
            builder.Append(invalid.Contains(ch) ? '_' : ch);
        var text = builder.ToString().Trim().TrimEnd('.');
        if (text.Length > 60) text = text[..60];
        return text;
    }

    /// <summary>释放识别阶段解出来的临时目录。</summary>
    public static void Cleanup(ModPackInfo pack)
    {
        if (string.IsNullOrWhiteSpace(pack.TempDir)) return;
        try { Directory.Delete(pack.TempDir!, true); } catch { }
    }
}
