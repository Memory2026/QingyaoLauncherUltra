using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>
/// PCL 同款「多线程下载」：把一个文件按 1 MiB 切块，多条连接各带 Range 请求同时拉，
/// 下完按偏移写进同一个文件。服务器不支持 Range（返回 200）时自动退回单连接，
/// 所以对任何站点都不会下坏。
///
/// 线程数读设置 · 管理 · 游戏下载里的「每个文件线程数」（download.max_threads_per_file），
/// 限速读「下载限速」（download.speed_limit_mb）——这两个以前只写不读，现在真的生效了。
/// </summary>
public static class ModNet
{
    private const int ChunkSize = 1 << 20;
    private const long SegmentThreshold = 4L << 20;

    private static ModConfig Cfg => ModServices.Shared.Config;

    /// <summary>单个文件最多开几条连接（1–32）。</summary>
    public static int FileThreads =>
        Math.Clamp(Cfg.Number(4, "download", "max_threads_per_file"), 1, 32);

    /// <summary>限速，0 表示不限（MB/s）。</summary>
    public static int SpeedLimitMb =>
        Math.Clamp(Cfg.Number(0, "download", "speed_limit_mb"), 0, 50);

    /// <summary>
    /// 把 url 下到 targetPath。先下到 .part，成功后再改名，失败不会留下半截文件。
    /// progress 报的是（已下载，总大小），总大小未知时 second 传 0。
    /// </summary>
    public static async Task SaveAsync(
        HttpClient http, string url, string targetPath,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tmp = targetPath + ".part";
        try
        {
            var segmented = await SaveSegmentedAsync(http, url, tmp, progress, ct).ConfigureAwait(false);
            if (!segmented) await SaveSingleAsync(http, url, tmp, progress, ct).ConfigureAwait(false);

            if (File.Exists(targetPath)) File.Delete(targetPath);
            File.Move(tmp, targetPath);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>先探一下支不支持 Range；支持就分块并发下。返回 false 表示退回单连接。</summary>
    private static async Task<bool> SaveSegmentedAsync(
        HttpClient http, string url, string path,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        long total;
        try
        {
            using var probe = new HttpRequestMessage(HttpMethod.Get, url);
            probe.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await http.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (resp.StatusCode != HttpStatusCode.PartialContent) return false;
            total = resp.Content.Headers.ContentRange?.Length ?? 0;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }

        if (total < SegmentThreshold) return false;

        var chunks = (int)Math.Ceiling((double)total / ChunkSize);
        var threads = Math.Min(FileThreads, chunks);
        if (threads <= 1) return false;

        // 先把文件长度占好位，再交给各 worker 各自开自己的句柄写自己那段，
        // 这样 memcpy 不会互相踩（共用一个 FileStream 时 Seek 和写之间会被别的线程插进来）。
        using (var init = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite,
                   1 << 16, useAsync: true))
            init.SetLength(total);

        var gate = new RateGate(SpeedLimitMb);
        var done = 0L;
        var watch = Stopwatch.StartNew();
        var lastReport = 0L;
        var reportLock = new object();

        // 相邻的块打包给一个 worker，块越小 worker 越不容易互相等
        var perWorker = (int)Math.Ceiling((double)chunks / threads);
        var tasks = new List<Task>(threads);
        for (var w = 0; w < threads; w++)
        {
            var firstChunk = w * perWorker;
            var lastChunk = Math.Min(chunks, firstChunk + perWorker) - 1;
            if (firstChunk > lastChunk) break;

            var from = (long)firstChunk * ChunkSize;
            var to = Math.Min(total, (long)(lastChunk + 1) * ChunkSize) - 1;

            tasks.Add(Task.Run(async () =>
            {
                await FetchRangeAsync(http, url, path, from, to, async n =>
                {
                    await gate.AddAsync(n, ct).ConfigureAwait(false);
                    var current = Interlocked.Add(ref done, n);
                    if (progress is null) return;
                    if (watch.ElapsedMilliseconds - lastReport < 120) return;
                    lock (reportLock)
                    {
                        if (watch.ElapsedMilliseconds - lastReport < 120) return;
                        lastReport = watch.ElapsedMilliseconds;
                    }
                    progress.Report((current, total));
                }, ct).ConfigureAwait(false);
            }, ct));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        progress?.Report((total, total));
        return true;
    }

    /// <summary>拉一个字节区间（含重试），写进文件的对应偏移。每个 worker 用自己的文件句柄。</summary>
    private static async Task FetchRangeAsync(
        HttpClient http, string url, string path, long from, long to,
        Func<int, Task> onBytes, CancellationToken ct)
    {
        var cursor = from;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite,
            1 << 16, useAsync: true);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Range = new RangeHeaderValue(cursor, to);
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.PartialContent &&
                    resp.StatusCode != HttpStatusCode.OK)
                    throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");

                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
                try
                {
                    while (cursor <= to)
                    {
                        var want = (int)Math.Min(buffer.Length, to - cursor + 1);
                        var read = await stream.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                        if (read <= 0) break;
                        file.Seek(cursor, SeekOrigin.Begin);
                        await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        cursor += read;
                        await onBytes(read).ConfigureAwait(false);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                if (cursor > to) return;
                throw new IOException("连接提前断开");
            }
            catch (OperationCanceledException) { throw; }
            catch when (attempt < 4)
            {
                await Task.Delay(300 * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>服务器不支持 Range，或者文件太小：老老实实一条连接拉完。</summary>
    private static async Task SaveSingleAsync(
        HttpClient http, string url, string path,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength ?? 0;
        var gate = new RateGate(SpeedLimitMb);
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
            1 << 16, useAsync: true);

        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            long done = 0;
            var watch = Stopwatch.StartNew();
            long lastReport = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n;
                await gate.AddAsync(n, ct).ConfigureAwait(false);
                if (progress is not null && watch.ElapsedMilliseconds - lastReport >= 120)
                {
                    lastReport = watch.ElapsedMilliseconds;
                    progress.Report((done, total));
                }
            }
            progress?.Report((done, total));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>按 MB/s 限速的简单闸门；0 表示不限。</summary>
    private sealed class RateGate
    {
        private readonly long _bytesPerSecond;
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private long _bytes;

        public RateGate(int limitMb) => _bytesPerSecond = Math.Max(0, limitMb) * 1024L * 1024L;

        public async Task AddAsync(int bytes, CancellationToken ct)
        {
            if (_bytesPerSecond <= 0) return;
            var written = Interlocked.Add(ref _bytes, bytes);
            var shouldTakeMs = written * 1000.0 / _bytesPerSecond;
            var delay = shouldTakeMs - _watch.ElapsedMilliseconds;
            if (delay > 1) await Task.Delay(TimeSpan.FromMilliseconds(delay), ct).ConfigureAwait(false);
        }
    }
}
