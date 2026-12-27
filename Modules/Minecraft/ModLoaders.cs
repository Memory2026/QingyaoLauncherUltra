using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

public sealed record LoaderVersion(string Label, string Key, string Extra = "");

public sealed record LoaderInstallResult(bool Ok, string VersionId, string Message);

/// <summary>
/// 加载器（Forge / NeoForge / Fabric / OptiFine）的版本清单与安装。
/// 清单优先走 BMCLAPI 镜像（国内直连稳），Forge 走官方 maven 的 metadata。
/// 安装方式：Fabric 直接拼版本 json + 下依赖库；Forge / NeoForge 跑官方 installer（--installClient）；
/// OptiFine 官方没有静默安装，只把安装器下载到游戏目录。
/// </summary>
public static class ModLoaders
{
    public const string BmclApi = "https://bmclapi2.bangbang93.com";

    // ───────────────── 版本清单 ─────────────────

    public static async Task<List<LoaderVersion>> NeoForgeAsync(HttpClient http, string mc, CancellationToken ct = default)
    {
        try
        {
            var json = await http.GetStringAsync($"{BmclApi}/neoforge/list/{Uri.EscapeDataString(mc)}", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray()
                .Select(e => new LoaderVersion(
                    e.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "",
                    e.TryGetProperty("version", out var v2) ? v2.GetString() ?? "" : "",
                    e.TryGetProperty("installerPath", out var p) ? p.GetString() ?? "" : ""))
                .Where(x => x.Key.Length > 0)
                .OrderByDescending(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<LoaderVersion>();
        }
    }

    public static async Task<List<LoaderVersion>> OptiFineAsync(HttpClient http, string mc, CancellationToken ct = default)
    {
        try
        {
            var json = await http.GetStringAsync($"{BmclApi}/optifine/{Uri.EscapeDataString(mc)}", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray()
                .Select(e =>
                {
                    var type = e.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                    var patch = e.TryGetProperty("patch", out var p) ? p.GetString() ?? "" : "";
                    var file = e.TryGetProperty("filename", out var f) ? f.GetString() ?? "" : "";
                    return new LoaderVersion($"{type}_{patch}", $"{type}/{patch}", file);
                })
                .Where(x => x.Key != "/")
                .OrderByDescending(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<LoaderVersion>();
        }
    }

    /// <summary>
    /// Forge 版本：官方 maven-metadata 最新；镜像的同一条元数据可能落后一两个版本。
    /// 选镜像时两边并行拉、按版本号合并去重（既有最新版，又能在官方连不上时兜底）。
    /// </summary>
    public static async Task<List<LoaderVersion>> ForgeAsync(HttpClient http, string mc, CancellationToken ct = default)
    {
        const string official = "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";
        var mirror = ModMirror.BmclApi + "/maven/net/minecraftforge/forge/maven-metadata.xml";

        static async Task<List<LoaderVersion>> Fetch(HttpClient http, string url, string mc, CancellationToken ct)
        {
            try
            {
                var xml = await http.GetStringAsync(url, ct).ConfigureAwait(false);
                return System.Text.RegularExpressions.Regex.Matches(xml, "<version>([^<]+)</version>")
                    .Select(m => m.Groups[1].Value)
                    .Where(v => v.StartsWith(mc + "-", StringComparison.OrdinalIgnoreCase))
                    .Select(v => v[(mc.Length + 1)..])
                    .Distinct()
                    .OrderByDescending(v => v, StringComparer.Ordinal)
                    .Take(10)
                    .Select(v => new LoaderVersion(v, v))
                    .ToList();
            }
            catch
            {
                return new List<LoaderVersion>();
            }
        }

        List<LoaderVersion> list;
        if (ModMirror.IsMirror)
        {
            var both = await Task.WhenAll(Fetch(http, official, mc, ct), Fetch(http, mirror, mc, ct)).ConfigureAwait(false);
            list = both.SelectMany(x => x)
                .GroupBy(v => v.Key)
                .Select(g => g.First())
                .OrderByDescending(v => v.Key, StringComparer.Ordinal)
                .Take(10)
                .ToList();
        }
        else
        {
            list = await Fetch(http, official, mc, ct).ConfigureAwait(false);
            if (list.Count == 0) list = await Fetch(http, mirror, mc, ct).ConfigureAwait(false);
        }

        return list;
    }

    public static async Task<List<LoaderVersion>> FabricAsync(HttpClient http, CancellationToken ct = default)
    {
        try
        {
            var json = await http.GetStringAsync(ModMirror.Url("https://meta.fabricmc.net/v2/versions/loader"), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateArray()
                .Select(e => e.GetProperty("version").GetString() ?? "")
                .Where(v => v.Length > 0)
                .Take(6)
                .Select(v => new LoaderVersion(v, v))
                .ToList();
        }
        catch
        {
            return new List<LoaderVersion>();
        }
    }

    // ───────────────── 安装 ─────────────────

    /// <summary>Fabric：把 profile json 落成版本文件，再把依赖库补齐（不用 java）。</summary>
    public static async Task<LoaderInstallResult> InstallFabricAsync(
        HttpClient http, string mc, string loader, string gameRoot,
        IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new InstallProgress("Fabric", 0, 3, "读取 profile", 0, 0, "正在获取 Fabric 安装描述…"));

        string json;
        try
        {
            json = await http.GetStringAsync(ModMirror.Url($"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(mc)}/{Uri.EscapeDataString(loader)}/profile/json"), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new LoaderInstallResult(false, "", $"拿不到 Fabric 安装描述：{ex.Message}");
        }

        var node = JsonNode.Parse(json)?.AsObject();
        var id = node?["id"]?.ToString();
        if (node is null || string.IsNullOrWhiteSpace(id))
            return new LoaderInstallResult(false, "", "Fabric 返回的安装描述不完整。");

        var dir = Path.Combine(gameRoot, "versions", id);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, id + ".json"), node.ToJsonString(), ct).ConfigureAwait(false);

        var libs = node["libraries"] as JsonArray ?? new JsonArray();
        var index = 0;
        foreach (var item in libs)
        {
            index++;
            var name = item?["name"]?.ToString();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var baseUrl = item?["url"]?.ToString();
            if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = "https://maven.fabricmc.net/";
            baseUrl = ModMirror.Url(baseUrl);
            if (!baseUrl.EndsWith("/")) baseUrl += "/";
            var parts = name.Split(':');
            if (parts.Length < 3) continue;
            var group = parts[0];
            var artifact = parts[1];
            var version = parts[2];
            var relative = $"{group.Replace('.', '/')}/{artifact}/{version}/{artifact}-{version}.jar";
            var target = Path.Combine(gameRoot, "libraries", relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(target) && new FileInfo(target).Length > 0) continue;
            progress?.Report(new InstallProgress("Fabric 依赖", index, libs.Count, artifact, 0, 0, $"正在下载 {artifact}-{version}.jar"));
            try
            {
                await DownloadAsync(http, baseUrl + relative, target, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new LoaderInstallResult(false, id, $"下载依赖 {artifact} 失败：{ex.Message}");
            }
        }

        progress?.Report(new InstallProgress("Fabric", 3, 3, "完成", 0, 0, "Fabric 已装好。"));
        return new LoaderInstallResult(true, id, $"Fabric {loader} 已装到 {id}。");
    }

    /// <summary>Forge：下载官方 installer 并跑 --installClient。</summary>
    public static async Task<LoaderInstallResult> InstallForgeAsync(
        HttpClient http, string mc, string version, string gameRoot, string? javaPath,
        IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        var id = $"{mc}-forge-{version}";
        var installer = Path.Combine(Path.GetTempPath(), $"forge-{mc}-{version}-installer.jar");
        var urls = new[]
        {
            $"{BmclApi}/maven/net/minecraftforge/forge/{mc}-{version}/forge-{mc}-{version}-installer.jar",
            $"https://maven.minecraftforge.net/net/minecraftforge/forge/{mc}-{version}/forge-{mc}-{version}-installer.jar",
        };
        progress?.Report(new InstallProgress("Forge", 1, 10, "下载安装器", 0, 0, "正在下载 Forge 安装器…"));
        var ok = await TryDownloadAnyAsync(http, urls, installer, ct).ConfigureAwait(false);
        if (!ok) return new LoaderInstallResult(false, id, "Forge 安装器下载失败。");

        return await RunInstallerAsync(javaPath, installer, gameRoot, id, "Forge", progress, ct).ConfigureAwait(false);
    }

    /// <summary>NeoForge：同样用官方 installer，地址走 BMCLAPI 镜像。</summary>
    public static async Task<LoaderInstallResult> InstallNeoForgeAsync(
        HttpClient http, string mc, string version, string installerPath, string gameRoot, string? javaPath,
        IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        var id = $"neoforge-{version}";
        var installer = Path.Combine(Path.GetTempPath(), $"neoforge-{version}-installer.jar");
        var urls = new List<string>();
        if (!string.IsNullOrWhiteSpace(installerPath)) urls.Add(BmclApi + installerPath);
        urls.Add($"{BmclApi}/maven/net/neoforged/neoforge/{version}/neoforge-{version}-installer.jar");
        urls.Add($"https://maven.neoforged.net/releases/net/neoforged/neoforge/{version}/neoforge-{version}-installer.jar");

        progress?.Report(new InstallProgress("NeoForge", 1, 10, "下载安装器", 0, 0, "正在下载 NeoForge 安装器…"));
        var ok = await TryDownloadAnyAsync(http, urls.ToArray(), installer, ct).ConfigureAwait(false);
        if (!ok) return new LoaderInstallResult(false, id, "NeoForge 安装器下载失败。");

        return await RunInstallerAsync(javaPath, installer, gameRoot, id, "NeoForge", progress, ct).ConfigureAwait(false);
    }

    /// <summary>OptiFine：官方安装器是图形界面，这里把安装器下载到游戏目录。</summary>
    public static async Task<LoaderInstallResult> DownloadOptiFineAsync(
        HttpClient http, string mc, string key, string gameRoot,
        IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        var label = key.Replace('/', '_');
        var target = Path.Combine(gameRoot, $"OptiFine_{mc}_{label}.jar");
        progress?.Report(new InstallProgress("OptiFine", 1, 3, "下载安装器", 0, 0, "正在下载 OptiFine 安装器…"));
        var ok = await TryDownloadAnyAsync(http, new[]
        {
            $"{BmclApi}/optifine/{mc}/{key}",
            $"https://optifine.net/adloadx?f=OptiFine_{mc}_{label}.jar",
        }, target, ct).ConfigureAwait(false);
        if (!ok) return new LoaderInstallResult(false, "", "OptiFine 安装器下载失败。");
        progress?.Report(new InstallProgress("OptiFine", 3, 3, "完成", 0, 0, "OptiFine 安装器已下载。"));
        return new LoaderInstallResult(true, "", $"OptiFine 安装器已下载到 {Path.GetFileName(target)}（在游戏目录里）。OptiFine 官方安装器只有图形界面，双击它点 Install 即可。");
    }

    // ───────────────── 内部工具 ─────────────────

    /// <summary>安装器需要一个最小的 launcher_profiles.json，缺了就补一个。</summary>
    private static void EnsureLauncherProfiles(string gameRoot)
    {
        try
        {
            var file = Path.Combine(gameRoot, "launcher_profiles.json");
            if (File.Exists(file)) return;
            Directory.CreateDirectory(gameRoot);
            File.WriteAllText(file, "{\"profiles\":{},\"settings\":{},\"version\":3}");
        }
        catch
        {
            // 写不了就让安装器自己报错
        }
    }

    private static async Task<LoaderInstallResult> RunInstallerAsync(
        string? javaPath, string installer, string gameRoot, string expectedId, string label,
        IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(javaPath) || !File.Exists(javaPath))
            return new LoaderInstallResult(false, expectedId, $"没找到可用的 Java，{label} 安装器跑不起来。");

        progress?.Report(new InstallProgress(label, 3, 10, "运行安装器", 0, 0, "正在运行官方安装器…"));
        try
        {
            // Forge / NeoForge 的安装器要求游戏目录里有 launcher_profiles.json，
            // 否则会直接报 "There is no Minecraft launcher profile" 后退出
            EnsureLauncherProfiles(gameRoot);

            var psi = new ProcessStartInfo(javaPath)
            {
                WorkingDirectory = gameRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-jar");
            psi.ArgumentList.Add(installer);
            psi.ArgumentList.Add("--installClient");
            psi.ArgumentList.Add(gameRoot);

            using var process = new Process { StartInfo = psi };
            var log = new StringBuilder();
            process.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) log.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) log.AppendLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(ct).ConfigureAwait(false);

            progress?.Report(new InstallProgress(label, 9, 10, "校验结果", 0, 0, "正在确认安装结果…"));
            var versions = Path.Combine(gameRoot, "versions");
            var key = label == "Forge" ? "forge-" : "neoforge-";
            var hit = Directory.Exists(versions)
                ? Directory.EnumerateDirectories(versions)
                    .Select(Path.GetFileName)
                    .Where(n => !string.IsNullOrEmpty(n) && n!.Contains(key, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault()
                : null;

            if (process.ExitCode == 0 && hit is not null)
            {
                progress?.Report(new InstallProgress(label, 10, 10, "完成", 0, 0, $"{label} 已装好。"));
                return new LoaderInstallResult(true, hit, $"{label} 已安装为 {hit}。");
            }

            var tail = log.ToString().Trim();
            if (tail.Length > 300) tail = tail[^300..];
            return new LoaderInstallResult(false, hit ?? expectedId,
                $"{label} 安装器退出码 {process.ExitCode}，没找到装好的版本。{tail}");
        }
        catch (Exception ex)
        {
            return new LoaderInstallResult(false, expectedId, $"{label} 安装出错：{ex.Message}");
        }
    }

    private static async Task<bool> TryDownloadAnyAsync(HttpClient http, string[] urls, string target, CancellationToken ct)
    {
        foreach (var url in urls)
        {
            try
            {
                await DownloadAsync(http, url, target, ct).ConfigureAwait(false);
                if (File.Exists(target) && new FileInfo(target).Length > 1024) return true;
            }
            catch
            {
                // 换下一个源
            }
        }
        return false;
    }

    private static async Task DownloadAsync(HttpClient http, string url, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var tmp = target + ".part";
        using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            await using var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output = File.Create(tmp);
            await input.CopyToAsync(output, ct).ConfigureAwait(false);
        }
        if (File.Exists(target)) File.Delete(target);
        File.Move(tmp, target);
    }
}
