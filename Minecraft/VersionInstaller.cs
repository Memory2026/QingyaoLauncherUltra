using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Qingyao.Core;

namespace Qingyao.Minecraft;

public sealed record DownloadTask(string Url, string TargetPath, string Sha1, long Size, string Label);

public sealed record InstallProgress(
    string Stage,
    int Done,
    int Total,
    string Current,
    long BytesDone,
    long BytesTotal,
    string Message)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);
}

/// <summary>带并发上限、失败重试、按文件跳过的下载执行器。</summary>
public sealed class Downloader
{
    private readonly HttpClient _http;

    public Downloader(HttpClient http) => _http = http;

    public async Task RunAsync(
        IReadOnlyList<DownloadTask> tasks,
        IProgress<InstallProgress>? progress,
        string stage,
        int concurrency,
        CancellationToken ct)
    {
        var total = tasks.Count;
        var done = 0;
        long bytesDone = 0;
        var bytesTotal = tasks.Sum(t => Math.Max(0, t.Size));
        var current = "";
        var gate = new SemaphoreSlim(Math.Max(1, concurrency));
        var failures = new ConcurrentBag<string>();

        void Report(string message)
        {
            progress?.Report(new InstallProgress(stage, Volatile.Read(ref done), total, current,
                Interlocked.Read(ref bytesDone), bytesTotal, message));
        }

        Report("准备下载");

        var workers = tasks.Select(async task =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                current = task.Label;
                if (IsUpToDate(task))
                {
                    Interlocked.Increment(ref done);
                    Interlocked.Add(ref bytesDone, Math.Max(0, task.Size));
                    Report("跳过已存在文件");
                    return;
                }

                var ok = await DownloadWithRetryAsync(task, ct).ConfigureAwait(false);
                if (!ok)
                {
                    failures.Add(task.Label);
                    return;
                }

                Interlocked.Increment(ref done);
                Interlocked.Add(ref bytesDone, Math.Max(0, task.Size));
                Report("下载中");
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(workers).ConfigureAwait(false);

        if (failures.Count > 0)
        {
            var sample = string.Join("、", failures.Take(4));
            throw new IOException($"{failures.Count} 个文件下载失败：{sample}{(failures.Count > 4 ? " 等" : "")}");
        }

        Report("下载完成");
    }

    private static bool IsUpToDate(DownloadTask task)
    {
        if (!File.Exists(task.TargetPath)) return false;
        var info = new FileInfo(task.TargetPath);
        if (task.Size > 0 && info.Length != task.Size) return false;
        if (task.Size <= 0 && info.Length == 0) return false;
        return true;
    }

    private async Task<bool> DownloadWithRetryAsync(DownloadTask task, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(task.TargetPath)!);
                var tmp = task.TargetPath + ".part";
                using (var response = await _http.GetAsync(task.Url, HttpCompletionOption.ResponseHeadersRead, ct)
                           .ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    await using var src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None,
                                     1 << 16, useAsync: true))
                    {
                        await src.CopyToAsync(dst, ct).ConfigureAwait(false);
                    }
                }

                if (!string.IsNullOrEmpty(task.Sha1) && !Sha1Matches(tmp, task.Sha1))
                {
                    try { File.Delete(tmp); } catch { }
                    continue;
                }

                File.Move(tmp, task.TargetPath, overwrite: true);
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
            }
        }

        return false;
    }

    private static bool Sha1Matches(string path, string expected)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(SHA1.HashData(stream)).ToLowerInvariant();
            return hash == expected.ToLowerInvariant();
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>原版版本安装：版本 json、客户端 jar、依赖库、资源索引与资源对象、日志配置、老式 natives 解压。</summary>
public sealed class VersionInstaller
{
    private readonly HttpClient _http;
    private readonly VersionRepository _repo;
    private readonly Downloader _downloader;

    public VersionInstaller(HttpClient http, VersionRepository repo)
    {
        _http = http;
        _repo = repo;
        _downloader = new Downloader(http);
    }

    public async Task<VersionDetail> InstallAsync(
        string versionId,
        string gameRoot,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        var (versionsDir, librariesDir, assetsDir, _) = VersionRepository.Dirs(gameRoot);
        Directory.CreateDirectory(versionsDir);
        Directory.CreateDirectory(librariesDir);
        Directory.CreateDirectory(assetsDir);

        progress?.Report(new InstallProgress("准备", 0, 1, "", 0, 0, "读取版本清单"));
        var (versions, _, _) = await _repo.GetManifestAsync().ConfigureAwait(false);
        var entry = versions.FirstOrDefault(v => v.Id == versionId)
                    ?? throw new InvalidOperationException($"官方清单里找不到版本 {versionId}。");

        var versionDir = Path.Combine(versionsDir, versionId);
        Directory.CreateDirectory(versionDir);
        var jsonPath = Path.Combine(versionDir, versionId + ".json");
        if (!File.Exists(jsonPath))
        {
            var json = await _http.GetStringAsync(entry.Url, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(jsonPath, json, ct).ConfigureAwait(false);
        }

        var detail = await _repo.LoadDetailAsync(gameRoot, versionId).ConfigureAwait(false);
        var features = new FeatureSet();

        var tasks = new List<DownloadTask>();

        // 1. 客户端 jar
        if (detail.Client is not null)
        {
            var jarPath = string.IsNullOrEmpty(detail.Client.Path)
                ? Path.Combine(versionDir, versionId + ".jar")
                : Path.Combine(versionsDir, detail.VersionDirName, Path.GetFileName(detail.Client.Path));
            tasks.Add(new DownloadTask(detail.Client.Url, jarPath, detail.Client.Sha1, detail.Client.Size,
                $"{versionId}.jar"));
        }

        // 2. 依赖库（含现代 natives jar）
        foreach (var lib in detail.Libraries)
        {
            if (!RuleEvaluator.Allowed(lib.Rules, features)) continue;
            if (lib.Artifact is not null)
            {
                var rel = string.IsNullOrEmpty(lib.Artifact.Path)
                    ? Path.Combine(lib.MavenPath)
                    : lib.Artifact.Path.Replace('/', Path.DirectorySeparatorChar);
                tasks.Add(new DownloadTask(lib.Artifact.Url, Path.Combine(librariesDir, rel),
                    lib.Artifact.Sha1, lib.Artifact.Size, Path.GetFileName(rel)));
            }
            else
            {
                var maven = lib.MavenPath;
                if (maven.Length == 4)
                {
                    var url = $"https://libraries.minecraft.net/{maven[0]}/{maven[1]}/{maven[2]}/{maven[3]}";
                    tasks.Add(new DownloadTask(url, Path.Combine(librariesDir, Path.Combine(maven)),
                        "", 0, maven[3]));
                }
            }

            // 老式 natives（1.8 及更早）
            var classifier = LegacyNativesClassifier(lib);
            if (classifier is not null && lib.Classifiers is not null &&
                lib.Classifiers.TryGetValue(classifier, out var nativesArtifact))
            {
                tasks.Add(new DownloadTask(nativesArtifact.Url,
                    Path.Combine(librariesDir, nativesArtifact.Path.Replace('/', Path.DirectorySeparatorChar)),
                    nativesArtifact.Sha1, nativesArtifact.Size, Path.GetFileName(nativesArtifact.Path)));
            }
        }

        // 3. 资源索引
        if (!string.IsNullOrEmpty(detail.AssetsIndexUrl))
        {
            var indexPath = Path.Combine(assetsDir, "indexes", detail.AssetsIndexId + ".json");
            tasks.Add(new DownloadTask(detail.AssetsIndexUrl, indexPath, detail.AssetsIndexSha1, 0,
                $"assets/{detail.AssetsIndexId}.json"));
        }

        // 4. 日志配置
        if (detail.Logging is { FileUrl.Length: > 0 } logging)
        {
            var logPath = Path.Combine(assetsDir, "log_configs", logging.FileId);
            tasks.Add(new DownloadTask(logging.FileUrl, logPath, logging.FileSha1, 0, logging.FileId));
        }

        // 先跑一批：小文件 + 库
        await _downloader.RunAsync(tasks, progress, "下载依赖", 8, ct).ConfigureAwait(false);

        // 5. 资源对象（依赖索引文件，必须后下）
        var objectTasks = BuildAssetTasks(assetsDir, detail.AssetsIndexId);
        if (objectTasks.Count > 0)
        {
            await _downloader.RunAsync(objectTasks, progress, "下载资源", 16, ct).ConfigureAwait(false);
        }

        // 6. 老式 natives 解压
        ExtractLegacyNatives(detail, gameRoot, features);

        progress?.Report(new InstallProgress("完成", 1, 1, "", 0, 0, $"版本 {versionId} 安装完成"));
        return detail;
    }

    private static string? LegacyNativesClassifier(LibraryEntry lib)
    {
        if (lib.Natives is null || lib.Natives.Count == 0) return null;
        var osKey = RuleEvaluator.OsName == "osx" ? "osx" : RuleEvaluator.OsName;
        if (!lib.Natives.TryGetValue(osKey, out var classifier)) return null;
        return classifier.Replace("${arch}", RuleEvaluator.ArchName == "arm64" ? "arm64" : "64");
    }

    private static List<DownloadTask> BuildAssetTasks(string assetsDir, string indexId)
    {
        var tasks = new List<DownloadTask>();
        var indexPath = Path.Combine(assetsDir, "indexes", indexId + ".json");
        if (!File.Exists(indexPath)) return tasks;
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(indexPath)) as System.Text.Json.Nodes.JsonObject;
            if (node?["objects"] is not System.Text.Json.Nodes.JsonObject objects) return tasks;
            foreach (var kv in objects)
            {
                if (kv.Value is not System.Text.Json.Nodes.JsonObject obj) continue;
                var hash = obj["hash"]?.ToString() ?? "";
                var size = obj["size"]?.GetValue<long>() ?? 0;
                if (hash.Length < 2) continue;
                var target = Path.Combine(assetsDir, "objects", hash[..2], hash);
                tasks.Add(new DownloadTask(
                    $"https://resources.download.minecraft.net/{hash[..2]}/{hash}",
                    target, hash, size, kv.Key));
            }
        }
        catch
        {
            // 索引坏了就跳过资源下载，让后续启动报出更具体的问题
        }

        return tasks;
    }

    private static void ExtractLegacyNatives(VersionDetail detail, string gameRoot, FeatureSet features)
    {
        var (versionsDir, librariesDir, _, _) = VersionRepository.Dirs(gameRoot);
        var nativesDir = Path.Combine(versionsDir, detail.VersionDirName, "natives");
        foreach (var lib in detail.Libraries)
        {
            if (!RuleEvaluator.Allowed(lib.Rules, features)) continue;
            var classifier = LegacyNativesClassifier(lib);
            if (classifier is null || lib.Classifiers is null) continue;
            if (!lib.Classifiers.TryGetValue(classifier, out var artifact)) continue;
            var jar = Path.Combine(librariesDir, artifact.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(jar)) continue;
            try
            {
                Directory.CreateDirectory(nativesDir);
                using var zip = System.IO.Compression.ZipFile.OpenRead(jar);
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.StartsWith("META-INF", StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry.FullName.EndsWith('/')) continue;
                    if (entry.Name.EndsWith(".sha1", StringComparison.OrdinalIgnoreCase)) continue;
                    var target = Path.Combine(nativesDir, Path.GetFileName(entry.FullName));
                    System.IO.Compression.ZipFileExtensions.ExtractToFile(entry, target, overwrite: true);
                }
            }
            catch
            {
                // 解压失败由启动阶段暴露（缺 dylib 会明确报错）
            }
        }
    }
}
