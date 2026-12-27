using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
namespace Qingyao;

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
        // 正在下载的文件已读字节（多文件并发时累加），用来显示阶段内的实时进度
        var inflight = new ConcurrentDictionary<DownloadTask, long>();
        long lastPush = 0;

        long BytesNow()
        {
            var sum = Interlocked.Read(ref bytesDone);
            foreach (var pair in inflight) sum += pair.Value;
            return sum;
        }

        void Report(string message)
        {
            progress?.Report(new InstallProgress(stage, Volatile.Read(ref done), total, current,
                BytesNow(), bytesTotal, message));
        }

        void Push()
        {
            var now = Environment.TickCount64;
            var previous = Interlocked.Exchange(ref lastPush, now);
            if (now - previous < 110) return;
            Report("下载中");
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

                inflight[task] = 0;
                var ok = await DownloadWithRetryAsync(task, ct, read =>
                {
                    inflight[task] = read;
                    Push();
                }).ConfigureAwait(false);
                inflight.TryRemove(task, out _);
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

    private async Task<bool> DownloadWithRetryAsync(
        DownloadTask task,
        CancellationToken ct,
        Action<long>? onBytes = null)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(task.TargetPath)!);
                var tmp = task.TargetPath + ".part";
                using (var response = await _http.GetAsync(ModMirror.Url(task.Url), HttpCompletionOption.ResponseHeadersRead, ct)
                           .ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    await using var src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None,
                                     1 << 16, useAsync: true))
                    {
                        // 自己读块，才能边下边报字节进度
                        var buffer = new byte[1 << 16];
                        long read = 0;
                        int n;
                        while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                            read += n;
                            onBytes?.Invoke(read);
                        }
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
public sealed class ModVersionInstaller
{
    private readonly HttpClient _http;
    private readonly ModVersion _repo;
    private readonly Downloader _downloader;

    public ModVersionInstaller(HttpClient http, ModVersion repo)
    {
        _http = http;
        _repo = repo;
        _downloader = new Downloader(http);
    }

    /// <summary>PCL 原版安装的九步，名字和顺序照抄 PCL 任务管理里那九行。</summary>
    public static readonly string[] InstallSteps =
    {
        "下载原版 Json 文件",
        "下载核心 Jar 文件",
        "安装游戏",
        "分析缺失支持库文件",
        "下载支持库文件",
        "下载资源文件索引",
        "分析缺失资源文件",
        "下载资源文件",
        "删除忽略标识",
    };

    public async Task<VersionDetail> InstallAsync(
        string versionId,
        string gameRoot,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        var (versionsDir, librariesDir, assetsDir, _) = ModVersion.Dirs(gameRoot);
        Directory.CreateDirectory(versionsDir);
        Directory.CreateDirectory(librariesDir);
        Directory.CreateDirectory(assetsDir);

        var versionDir = Path.Combine(versionsDir, versionId);
        Directory.CreateDirectory(versionDir);

        // 安装中的标记文件，最后一步「删除忽略标识」会把它清掉
        var installMark = Path.Combine(versionDir, ".qingyao-installing");
        try { await File.WriteAllTextAsync(installMark, DateTime.Now.ToString("O"), ct).ConfigureAwait(false); }
        catch { /* 写不了标记不影响安装 */ }

        // ---------- 1. 下载原版 Json 文件 ----------
        progress?.Report(new InstallProgress(InstallSteps[0], 0, 1, versionId, 0, 0, "读取版本清单"));
        var (versions, _, _) = await _repo.GetManifestAsync().ConfigureAwait(false);
        var entry = versions.FirstOrDefault(v => v.Id == versionId)
                    ?? throw new InvalidOperationException($"官方清单里找不到版本 {versionId}。");

        var jsonPath = Path.Combine(versionDir, versionId + ".json");
        if (!File.Exists(jsonPath))
        {
            var json = await _http.GetStringAsync(ModMirror.Url(entry.Url), ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(jsonPath, json, ct).ConfigureAwait(false);
        }
        progress?.Report(new InstallProgress(InstallSteps[0], 1, 1, versionId, 0, 0, "版本清单就绪"));

        var detail = await _repo.LoadDetailAsync(gameRoot, versionId).ConfigureAwait(false);
        var features = new FeatureSet();

        // ---------- 2. 下载核心 Jar 文件 ----------
        var jarTasks = new List<DownloadTask>();
        if (detail.Client is not null)
        {
            var jarPath = string.IsNullOrEmpty(detail.Client.Path)
                ? Path.Combine(versionDir, versionId + ".jar")
                : Path.Combine(versionsDir, detail.VersionDirName, Path.GetFileName(detail.Client.Path));
            jarTasks.Add(new DownloadTask(detail.Client.Url, jarPath, detail.Client.Sha1, detail.Client.Size,
                $"{versionId}.jar"));
        }
        if (jarTasks.Count > 0)
            await _downloader.RunAsync(jarTasks, progress, InstallSteps[1], 4, ct).ConfigureAwait(false);
        else
            progress?.Report(new InstallProgress(InstallSteps[1], 1, 1, "", 0, 0, "该版本没有独立核心 jar"));

        // ---------- 3. 安装游戏 ----------
        progress?.Report(new InstallProgress(InstallSteps[2], 0, 1, "", 0, 0, "写入实例目录"));
        Directory.CreateDirectory(versionDir);
        var instanceJson = Path.Combine(versionDir, versionId + ".json");
        if (!File.Exists(instanceJson))
            throw new IOException($"版本文件写入失败：{instanceJson}");
        progress?.Report(new InstallProgress(InstallSteps[2], 1, 1, "", 0, 0, "实例目录就绪"));

        // ---------- 4. 分析缺失支持库文件 ----------
        progress?.Report(new InstallProgress(InstallSteps[3], 0, 1, "", 0, 0, "分析支持库"));
        var libTasks = new List<DownloadTask>();
        foreach (var lib in detail.Libraries)
        {
            if (!RuleEvaluator.Allowed(lib.Rules, features)) continue;
            if (lib.Artifact is not null)
            {
                var rel = string.IsNullOrEmpty(lib.Artifact.Path)
                    ? Path.Combine(lib.MavenPath)
                    : lib.Artifact.Path.Replace('/', Path.DirectorySeparatorChar);
                libTasks.Add(new DownloadTask(lib.Artifact.Url, Path.Combine(librariesDir, rel),
                    lib.Artifact.Sha1, lib.Artifact.Size, Path.GetFileName(rel)));
            }
            else
            {
                var maven = lib.MavenPath;
                if (maven.Length == 4)
                {
                    var url = $"https://libraries.minecraft.net/{maven[0]}/{maven[1]}/{maven[2]}/{maven[3]}";
                    libTasks.Add(new DownloadTask(url, Path.Combine(librariesDir, Path.Combine(maven)),
                        "", 0, maven[3]));
                }
            }

            // 老式 natives（1.8 及更早）
            var classifier = LegacyNativesClassifier(lib);
            if (classifier is not null && lib.Classifiers is not null &&
                lib.Classifiers.TryGetValue(classifier, out var nativesArtifact))
            {
                libTasks.Add(new DownloadTask(nativesArtifact.Url,
                    Path.Combine(librariesDir, nativesArtifact.Path.Replace('/', Path.DirectorySeparatorChar)),
                    nativesArtifact.Sha1, nativesArtifact.Size, Path.GetFileName(nativesArtifact.Path)));
            }
        }
        progress?.Report(new InstallProgress(InstallSteps[3], 1, 1, "",
            libTasks.Sum(t => Math.Max(0, t.Size)), libTasks.Sum(t => Math.Max(0, t.Size)),
            $"缺少 {libTasks.Count} 个支持库文件"));

        // ---------- 5. 下载支持库文件 ----------
        if (libTasks.Count > 0)
            await _downloader.RunAsync(libTasks, progress, InstallSteps[4], 8, ct).ConfigureAwait(false);
        else
            progress?.Report(new InstallProgress(InstallSteps[4], 1, 1, "", 0, 0, "支持库已齐全"));

        // ---------- 6. 下载资源文件索引 ----------
        progress?.Report(new InstallProgress(InstallSteps[5], 0, 1, "", 0, 0, "获取资源索引地址"));
        var indexTasks = new List<DownloadTask>();
        if (!string.IsNullOrEmpty(detail.AssetsIndexUrl))
        {
            var indexPath = Path.Combine(assetsDir, "indexes", detail.AssetsIndexId + ".json");
            indexTasks.Add(new DownloadTask(detail.AssetsIndexUrl, indexPath, detail.AssetsIndexSha1, 0,
                $"assets/{detail.AssetsIndexId}.json"));
        }

        // 日志配置顺带在这一步拿下（很小，没必要单开一步）
        if (detail.Logging is { FileUrl.Length: > 0 } logging)
        {
            var logPath = Path.Combine(assetsDir, "log_configs", logging.FileId);
            indexTasks.Add(new DownloadTask(logging.FileUrl, logPath, logging.FileSha1, 0, logging.FileId));
        }
        if (indexTasks.Count > 0)
            await _downloader.RunAsync(indexTasks, progress, InstallSteps[5], 4, ct).ConfigureAwait(false);
        else
            progress?.Report(new InstallProgress(InstallSteps[5], 1, 1, "", 0, 0, "该版本没有资源索引"));

        // ---------- 7. 分析缺失资源文件（得等索引下完） ----------
        progress?.Report(new InstallProgress(InstallSteps[6], 0, 1, "", 0, 0, "分析资源文件"));
        var objectTasks = BuildAssetTasks(assetsDir, detail.AssetsIndexId);
        progress?.Report(new InstallProgress(InstallSteps[6], 1, 1, "",
            objectTasks.Sum(t => Math.Max(0, t.Size)), objectTasks.Sum(t => Math.Max(0, t.Size)),
            $"缺少 {objectTasks.Count} 个资源文件"));
        // ---------- 8. 下载资源文件 ----------
        if (objectTasks.Count > 0)
        {
            await _downloader.RunAsync(objectTasks, progress, InstallSteps[7], 16, ct).ConfigureAwait(false);
        }
        else
        {
            progress?.Report(new InstallProgress(InstallSteps[7], 1, 1, "", 0, 0, "资源文件已齐全"));
        }

        // ---------- 9. 删除忽略标识（顺手把老式 natives 解开） ----------
        progress?.Report(new InstallProgress(InstallSteps[8], 0, 1, "", 0, 0, "清理安装标记"));
        ExtractLegacyNatives(detail, gameRoot, features);
        try { File.Delete(installMark); } catch { /* 标记残留也无所谓 */ }
        progress?.Report(new InstallProgress(InstallSteps[8], 1, 1, "", 0, 0, "安装标记已清理"));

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
        var (versionsDir, librariesDir, _, _) = ModVersion.Dirs(gameRoot);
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
