using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace Qingyao;

/// <summary>歌曲 / 收藏条目（字段跟 Muonium Server 的 JSON 对齐，duration 是毫秒）。</summary>
public sealed class MusicTrack
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Artist { get; init; } = "";
    public long DurationMs { get; init; }
    public string Source { get; init; } = "";
    public string Cover { get; init; } = "";
}

public sealed class MusicChart
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Cover { get; init; } = "";
    public int Count { get; init; }
}

public sealed class LyricLine
{
    public double Time { get; init; }
    public string Text { get; init; } = "";
    public string Translation { get; init; } = "";
}

/// <summary>
/// Muonium 音乐后端的 C# 门面：
///   1) 把内置的 Muonium（Music/muonium，Java 版搜索/取流 + 音频桥）播种到启动器数据目录；
///   2) 用本机 Java 21+ 拉起 app.Server(18391) 与 app.QingyaoBridge(18392)；
///   3) 给「音乐」页提供搜索 / 榜单 / 歌词 / 收藏接口、封面缓存，以及队列与播放控制。
/// 页面销毁后播放依然继续，因为状态和轮询都放在这里。
/// </summary>
public sealed class ModMuonium
{
    public static ModMuonium Shared { get; } = new();

    public const int ServerPort = 18391;
    public const int BridgePort = 18392;
    private const string ServerBase = "http://127.0.0.1:18391";
    private const string BridgeBase = "http://127.0.0.1:18392";

    private readonly HttpClient _http = ModServices.Shared.Http;
    private readonly object _gate = new();
    private readonly StringBuilder _javaLog = new();
    private readonly object _startLock = new();
    private Task<(bool Ok, string Message)>? _startTask;
    private Action<string>? _progress;

    private Process? _serverProc;
    private Process? _bridgeProc;
    private readonly List<MusicTrack> _queue = new();
    private readonly HashSet<long> _favoriteIds = new();
    private IReadOnlyList<MusicTrack> _favorites = Array.Empty<MusicTrack>();
    private readonly Timer _pollTimer;
    private int _polling;
    private string _lastNotifiedError = "";

    private readonly Dictionary<string, (Bitmap? Bitmap, DateTime At)> _coverCache = new();
    private readonly SemaphoreSlim _coverGate = new(4);

    private ModMuonium()
    {
        _pollTimer = new Timer(_ => _ = PollOnceAsync(), null, Timeout.Infinite, Timeout.Infinite);

        var cfg = ModServices.Shared.Config;
        Mode = cfg.Text("order", "music", "mode") is "order" or "repeat" or "shuffle"
            ? cfg.Text("order", "music", "mode")
            : "order";
        Quality = cfg.Text("HIGHER", "music", "quality") is "STANDARD" or "HIGHER" or "EXHIGH"
            ? cfg.Text("HIGHER", "music", "quality")
            : "HIGHER";
        Volume = Math.Clamp(cfg.Number(70, "music", "volume"), 0, 100) / 100.0;
    }

    // ───────────────────────── 路径与资料 ─────────────────────────

    /// <summary>随启动器一起发布的内置 Muonium（classes / libs / web）。</summary>
    public static string AppDir => Path.Combine(AppContext.BaseDirectory, "Music", "muonium");

    /// <summary>运行期数据目录（配置、收藏、缓存、下载的播放文件都在这里，不污染安装目录）。</summary>
    public static string DataRoot => Path.Combine(ModBase.DataDir, "muonium");

    public static string ServerDataDir => Path.Combine(DataRoot, "data");

    public static string ServerLogPath => Path.Combine(ModBase.LogsDir, "music.log");

    private void Report(string message)
    {
        try { _progress?.Invoke(message); } catch { /* UI 回调失败不影响启动 */ }
    }

    private void AppendJavaLog(string prefix, string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_javaLog)
        {
            _javaLog.Append('[').Append(prefix).Append("] ").AppendLine(line);
            if (_javaLog.Length > 8000) _javaLog.Remove(0, _javaLog.Length - 6000);
        }
        try
        {
            Directory.CreateDirectory(ModBase.LogsDir);
            File.AppendAllText(ServerLogPath, $"{DateTime.Now:HH:mm:ss} [{prefix}] {line}\n");
        }
        catch { /* 日志失败不影响播放 */ }
    }

    private string RecentJavaErrors()
    {
        lock (_javaLog)
        {
            var lines = _javaLog.ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Where(l => !l.Contains("ready:", StringComparison.OrdinalIgnoreCase))
                .TakeLast(4)
                .ToArray();
            return string.Join("\n", lines);
        }
    }

    // ───────────────────────── 后端启动 ─────────────────────────

    /// <summary>首次运行时把内置的登录凭据样本、收藏、背景图播种到数据目录（已存在的不覆盖）。</summary>
    public static void EnsureSeeded()
    {
        try
        {
            var data = ServerDataDir;
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(Path.Combine(data, "cache"));
            Directory.CreateDirectory(Path.Combine(data, "playback"));
            Directory.CreateDirectory(Path.Combine(DataRoot, "config", "muonium"));

            CopyIfMissing(Path.Combine(AppDir, "config", "muonium", "kugou_auth.json"),
                Path.Combine(DataRoot, "config", "muonium", "kugou_auth.json"));
            CopyIfMissing(Path.Combine(AppDir, "data", "favorites.json"),
                Path.Combine(data, "favorites.json"));
            CopyIfMissing(Path.Combine(AppDir, "data", "bg.dat"),
                Path.Combine(data, "bg.dat"));
            CopyIfMissing(Path.Combine(AppDir, "data", "bg.mime"),
                Path.Combine(data, "bg.mime"));
        }
        catch
        {
            // 播种失败不阻止启动，服务端会自己创建空文件
        }
    }

    private static void CopyIfMissing(string from, string to)
    {
        if (File.Exists(to) || !File.Exists(from)) return;
        var dir = Path.GetDirectoryName(to);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.Copy(from, to, overwrite: false);
    }

    private static bool Bundled()
    {
        return File.Exists(Path.Combine(AppDir, "classes", "app", "Server.class"))
               && File.Exists(Path.Combine(AppDir, "classes", "app", "QingyaoBridge.class"));
    }

    /// <summary>找到能跑 Muonium 的 Java（要求 21 及以上）。</summary>
    public static JavaRuntime? FindJava()
    {
        var cfg = ModServices.Shared.Config;
        var list = ModJava.Detect(cfg.GameRoot, cfg.JavaPath);
        return list.FirstOrDefault(r => r.Major >= 21);
    }

    /// <summary>后端就绪（端口都在监听且打包资源齐全）。</summary>
    public bool IsReady { get; private set; }

    public Task<(bool Ok, string Message)> EnsureStartedAsync(Action<string>? progress = null)
    {
        Task<(bool Ok, string Message)> task;
        lock (_startLock)
        {
            if (progress is not null) _progress = progress;
            _startTask ??= StartCoreAsync();
            task = _startTask;
        }

        // 失败后允许下次重试
        return AwaitAndResetOnFailureAsync(task);
    }

    private async Task<(bool Ok, string Message)> AwaitAndResetOnFailureAsync(Task<(bool Ok, string Message)> task)
    {
        var result = await task.ConfigureAwait(false);
        if (!result.Ok)
        {
            lock (_startLock)
            {
                if (ReferenceEquals(_startTask, task)) _startTask = null;
            }
        }
        return result;
    }

    public void ResetStartState()
    {
        lock (_startLock) _startTask = null;
        IsReady = false;
    }

    private async Task<(bool Ok, string Message)> StartCoreAsync()
    {
        try
        {
            if (!Bundled())
                return (false, ModLang.T("music.err.bundled"));

            Report(ModLang.T("music.start.seed"));
            EnsureSeeded();

            if (await BothReadyAsync().ConfigureAwait(false))
            {
                IsReady = true;
                return (true, "");
            }

            Report(ModLang.T("music.start.java"));
            var java = FindJava();
            if (java is null) return (false, "NEED_JAVA");

            Report(ModLang.F("music.start.services", java.Major));
            await StartProcessesAsync(java.ExePath).ConfigureAwait(false);

            Report(ModLang.T("music.start.wait"));
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                if (await BothReadyAsync().ConfigureAwait(false))
                {
                    IsReady = true;
                    return (true, "");
                }
                var exited = (_serverProc is { HasExited: true }) || (_bridgeProc is { HasExited: true });
                if (exited && await BothReadyAsync().ConfigureAwait(false) == false)
                {
                    // 可能需要更久兜底一次，别因为单个进程退出立刻误报（端口连接失败才会走到这）
                    if (_serverProc is { HasExited: true } || _bridgeProc is { HasExited: true })
                    {
                        await Task.Delay(800).ConfigureAwait(false);
                        if (await BothReadyAsync().ConfigureAwait(false))
                        {
                            IsReady = true;
                            return (true, "");
                        }
                        var detail = RecentJavaErrors();
                        return (false, string.IsNullOrWhiteSpace(detail)
                            ? ModLang.T("music.err.exited")
                            : ModLang.T("music.err.exited") + "\n" + detail);
                    }
                }
                await Task.Delay(250).ConfigureAwait(false);
            }

            return (false, ModLang.T("music.err.timeout"));
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static string ClassPath()
    {
        var sep = Path.DirectorySeparatorChar;
        return string.Join(Path.PathSeparator, new[]
        {
            Path.Combine(AppDir, "classes"),
            Path.Combine(AppDir, "libs") + sep + "*",
            Path.Combine(AppDir, "libs", "inline") + sep + "*",
            Path.Combine(AppDir, "libs", "kotlin") + sep + "*",
        });
    }

    private async Task StartProcessesAsync(string javaExe)
    {
        var cp = ClassPath();
        var web = Path.Combine(AppDir, "web");
        var data = ServerDataDir;
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(data);

        if (!await PortOpenAsync(ServerPort).ConfigureAwait(false))
        {
            _serverProc = Spawn(javaExe, new[]
            {
                $"-Dmuonium.web={web}",
                $"-Dmuonium.data={data}",
                "-Dfile.encoding=UTF-8",
                "-cp", cp, "app.Server",
            }, "server");
        }

        if (!await PortOpenAsync(BridgePort).ConfigureAwait(false))
        {
            _bridgeProc = Spawn(javaExe, new[]
            {
                $"-Dmuonium.data={data}",
                "-Dfile.encoding=UTF-8",
                "-cp", cp, "app.QingyaoBridge",
            }, "bridge");
        }
    }

    private Process? Spawn(string javaExe, string[] args, string name)
    {
        try
        {
            var psi = new ProcessStartInfo(javaExe)
            {
                WorkingDirectory = DataRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment.Remove("JAVA_TOOL_OPTIONS");
            psi.Environment.Remove("_JAVA_OPTIONS");
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => AppendJavaLog(name, e.Data);
            proc.ErrorDataReceived += (_, e) => AppendJavaLog(name, e.Data);
            if (!proc.Start()) return null;
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            return proc;
        }
        catch (Exception ex)
        {
            AppendJavaLog(name, "启动失败：" + ex.Message);
            return null;
        }
    }

    private static async Task<bool> PortOpenAsync(int port)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(450);
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> BothReadyAsync()
    {
        if (!await PortOpenAsync(ServerPort).ConfigureAwait(false)) return false;
        return await PortOpenAsync(BridgePort).ConfigureAwait(false);
    }

    /// <summary>退出启动器时调用：停止播放并结束由本进程拉起的 Java 服务（复用的外部服务不动）。</summary>
    public void Shutdown()
    {
        try { _pollTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        try { _http.GetAsync(BridgeBase + "/stop").Wait(400); } catch { }
        SavePrefs();

        foreach (var proc in new[] { _bridgeProc, _serverProc })
        {
            try
            {
                if (proc is { HasExited: false }) proc.Kill(entireProcessTree: true);
            }
            catch { /* 退出阶段尽力而为 */ }
        }
    }

    public void SavePrefs()
    {
        try
        {
            var cfg = ModServices.Shared.Config;
            cfg.SetText(Mode, "music", "mode");
            cfg.SetText(Quality, "music", "quality");
            cfg.SetNumber((int)Math.Round(Volume * 100), "music", "volume");
            cfg.Save();
        }
        catch { /* 配置保存失败不影响播放 */ }
    }

    // ───────────────────────── HTTP 小工具 ─────────────────────────

    private async Task<string> GetTextAsync(string url, int timeoutSeconds = 20)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using var resp = await _http.GetAsync(url, cts.Token).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new IOException(ErrorOf(text, (int)resp.StatusCode));
        return text;
    }

    private static string ErrorOf(string body, int status)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var err))
                return err.GetString() ?? $"HTTP {status}";
        }
        catch { /* 不是 JSON */ }
        return $"HTTP {status}";
    }

    private static string Str(JsonElement e, string name)
    {
        return e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString() ?? "",
                JsonValueKind.Number => v.ToString(),
                _ => "",
            }
            : "";
    }

    private static long Long(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return (long)d;
        return long.TryParse(v.ToString(), out var p) ? p : 0;
    }

    private static double Dbl(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        return double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : 0;
    }

    private static MusicTrack ParseTrack(JsonElement e) => new()
    {
        Id = Long(e, "id"),
        Name = Str(e, "name"),
        Artist = Str(e, "artist"),
        DurationMs = Long(e, "duration"),
        Source = Str(e, "source"),
        Cover = Str(e, "cover"),
    };

    private static List<MusicTrack> ParseTracks(string json)
    {
        var list = new List<MusicTrack>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var t = ParseTrack(e);
            if (t.Id > 0) list.Add(t);
        }
        return list;
    }

    // ───────────────────────── 搜索 / 榜单 / 歌词 / 收藏 ─────────────────────────

    public async Task<List<MusicTrack>> SearchAsync(string keyword)
    {
        keyword = keyword.Trim();
        if (keyword.Length == 0) return new List<MusicTrack>();
        return ParseTracks(await GetTextAsync($"{ServerBase}/api/search?kw={Uri.EscapeDataString(keyword)}", 25)
            .ConfigureAwait(false));
    }

    public async Task<List<string>> HotAsync()
    {
        var list = new List<string>();
        var json = await GetTextAsync($"{ServerBase}/api/hot", 15).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.String) continue;
            var s = e.GetString();
            if (!string.IsNullOrWhiteSpace(s)) list.Add(s!);
        }
        return list;
    }

    public async Task<List<MusicChart>> ChartsAsync()
    {
        var list = new List<MusicChart>();
        var json = await GetTextAsync($"{ServerBase}/api/charts", 15).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var c = new MusicChart
            {
                Id = Long(e, "id"),
                Name = Str(e, "name"),
                Cover = Str(e, "cover"),
                Count = (int)Long(e, "count"),
            };
            if (c.Id > 0) list.Add(c);
        }
        return list;
    }

    public async Task<List<MusicTrack>> ChartTracksAsync(long playlistId)
    {
        return ParseTracks(await GetTextAsync($"{ServerBase}/api/chart?pid={playlistId}", 25).ConfigureAwait(false));
    }

    public async Task<(string Lyric, string Tlyric)> LyricAsync(long id)
    {
        var json = await GetTextAsync($"{ServerBase}/api/lyric?id={id}", 15).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return ("", "");
        return (Str(doc.RootElement, "lyric"), Str(doc.RootElement, "tlyric"));
    }

    public IReadOnlyList<MusicTrack> Favorites
    {
        get { lock (_gate) return _favorites; }
    }

    public bool IsFavorite(long id)
    {
        lock (_gate) return _favoriteIds.Contains(id);
    }

    public event Action? FavoritesChanged;

    private void SetFavorites(List<MusicTrack> list)
    {
        lock (_gate)
        {
            _favorites = list;
            _favoriteIds.Clear();
            foreach (var t in list) _favoriteIds.Add(t.Id);
        }
        try { FavoritesChanged?.Invoke(); } catch { }
    }

    public async Task LoadFavoritesAsync()
    {
        var json = await GetTextAsync($"{ServerBase}/api/favorites", 10).ConfigureAwait(false);
        SetFavorites(ParseTracks(json));
    }

    public async Task<bool> ToggleFavoriteAsync(MusicTrack track)
    {
        var fav = !IsFavorite(track.Id);
        var body = JsonSerializer.Serialize(new
        {
            id = track.Id,
            name = track.Name,
            artist = track.Artist,
            duration = track.DurationMs,
            source = track.Source,
            cover = track.Cover,
            fav,
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{ServerBase}/api/favorites", content, cts.Token).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new IOException(ErrorOf(text, (int)resp.StatusCode));
        SetFavorites(ParseTracks(text));
        return fav;
    }

    // ───────────────────────── 封面 ─────────────────────────

    public static string CoverProxyUrl(string cover, int size = 120)
    {
        if (string.IsNullOrWhiteSpace(cover)) return "";
        var url = cover;
        if (size != 120)
            url = Regex.Replace(url, @"param=\d+y\d+", $"param={size}y{size}");
        return $"{ServerBase}/api/cover?url={Uri.EscapeDataString(url)}";
    }

    /// <summary>经本地服务代理下载封面并缓存（网易云图床带防盗链，浏览器外直接取会被 403）。</summary>
    public async Task<Bitmap?> LoadCoverAsync(string cover, int size = 120)
    {
        if (string.IsNullOrWhiteSpace(cover)) return null;
        var key = $"{size}|{cover}";
        lock (_coverCache)
        {
            if (_coverCache.TryGetValue(key, out var hit))
            {
                if (hit.Bitmap is not null) return hit.Bitmap;
                if ((DateTime.UtcNow - hit.At).TotalSeconds < 25) return null;
            }
        }

        await _coverGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_coverCache)
            {
                if (_coverCache.TryGetValue(key, out var again) && again.Bitmap is not null)
                    return again.Bitmap;
            }
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var bytes = await _http.GetByteArrayAsync(CoverProxyUrl(cover, size), cts.Token).ConfigureAwait(false);
            using var ms = new MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            lock (_coverCache)
            {
                if (_coverCache.Count > 320) _coverCache.Clear();
                _coverCache[key] = (bmp, DateTime.UtcNow);
            }
            return bmp;
        }
        catch
        {
            lock (_coverCache) _coverCache[key] = (null, DateTime.UtcNow);
            return null;
        }
        finally
        {
            _coverGate.Release();
        }
    }

    // ───────────────────────── 歌词解析 ─────────────────────────

    private static readonly Regex LrcTag = new(@"\[(\d{1,2}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);

    /// <summary>解析 LRC（兼容 tlyric 翻译行），返回按时间排序的歌词行；没有时间轴的 JSON 行会被忽略。</summary>
    public static List<LyricLine> ParseLyrics(string main, string trans)
    {
        var lines = new List<(double Time, string Text)>();
        foreach (var raw in (main ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var matches = LrcTag.Matches(line);
            if (matches.Count == 0) continue;
            var text = LrcTag.Replace(line, "").Trim();
            if (text.Length == 0) continue;
            foreach (Match m in matches)
            {
                var min = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var sec = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                double frac = 0;
                if (m.Groups[3].Success)
                {
                    var digits = m.Groups[3].Value.PadRight(3, '0');
                    frac = double.Parse(digits, CultureInfo.InvariantCulture) / 1000.0;
                }
                lines.Add((min * 60 + sec + frac, text));
            }
        }
        lines.Sort((a, b) => a.Time.CompareTo(b.Time));

        var transLines = new List<(double Time, string Text)>();
        foreach (var raw in (trans ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var matches = LrcTag.Matches(line);
            if (matches.Count == 0) continue;
            var text = LrcTag.Replace(line, "").Trim();
            if (text.Length == 0) continue;
            foreach (Match m in matches)
            {
                var min = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var sec = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                double frac = 0;
                if (m.Groups[3].Success)
                {
                    var digits = m.Groups[3].Value.PadRight(3, '0');
                    frac = double.Parse(digits, CultureInfo.InvariantCulture) / 1000.0;
                }
                transLines.Add((min * 60 + sec + frac, text));
            }
        }

        var result = new List<LyricLine>(lines.Count);
        foreach (var (time, text) in lines)
        {
            var tr = transLines.FirstOrDefault(t => Math.Abs(t.Time - time) < 0.5);
            result.Add(new LyricLine { Time = time, Text = text, Translation = tr.Text ?? "" });
        }
        return result;
    }

    // ───────────────────────── 播放状态 / 队列 ─────────────────────────

    private string _mode = "order";
    private string _quality = "HIGHER";
    private double _volume = 0.7;
    private string _playerState = "idle";
    private double _positionSeconds;
    private double _durationSeconds;
    private string _lastError = "";
    private int _queueIndex = -1;

    /// <summary>播放模式：order 顺序循环 / repeat 单曲循环 / shuffle 随机。</summary>
    public string Mode
    {
        get { lock (_gate) return _mode; }
        private set { lock (_gate) _mode = value; }
    }

    /// <summary>音质：STANDARD / HIGHER / EXHIGH。</summary>
    public string Quality
    {
        get { lock (_gate) return _quality; }
        private set { lock (_gate) _quality = value; }
    }

    public double Volume
    {
        get { lock (_gate) return _volume; }
        private set { lock (_gate) _volume = value; }
    }

    /// <summary>idle / loading / playing / paused / ended / error。</summary>
    public string PlayerState
    {
        get { lock (_gate) return _playerState; }
    }

    public double PositionSeconds
    {
        get { lock (_gate) return _positionSeconds; }
    }

    public double DurationSeconds
    {
        get { lock (_gate) return _durationSeconds; }
    }

    public string LastError
    {
        get { lock (_gate) return _lastError; }
    }

    public int QueueIndex
    {
        get { lock (_gate) return _queueIndex; }
    }

    public MusicTrack? Current
    {
        get
        {
            lock (_gate)
                return _queueIndex >= 0 && _queueIndex < _queue.Count ? _queue[_queueIndex] : null;
        }
    }

    public IReadOnlyList<MusicTrack> QueueSnapshot()
    {
        lock (_gate) return _queue.ToArray();
    }

    public event Action? PlaybackChanged;
    public event Action? QueueChanged;

    private void RaisePlayback()
    {
        try { PlaybackChanged?.Invoke(); } catch { }
    }

    private void RaiseQueue()
    {
        try { QueueChanged?.Invoke(); } catch { }
    }

    private async Task BridgeCallAsync(string path, int timeoutSeconds = 4)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using var resp = await _http.GetAsync(BridgeBase + path, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    public async Task PlayQueueAsync(IReadOnlyList<MusicTrack> tracks, int index)
    {
        if (tracks.Count == 0) return;
        index = Math.Clamp(index, 0, tracks.Count - 1);
        MusicTrack track;
        lock (_gate)
        {
            _queue.Clear();
            _queue.AddRange(tracks);
            _queueIndex = index;
            track = _queue[index];
        }
        RaiseQueue();
        await StartTrackAsync(track).ConfigureAwait(false);
    }

    public async Task<bool> EnqueueAsync(MusicTrack track)
    {
        bool added;
        bool startNow = false;
        lock (_gate)
        {
            added = !_queue.Any(t => t.Id == track.Id);
            if (added)
            {
                _queue.Add(track);
                if (_queueIndex < 0)
                {
                    _queueIndex = 0;
                    startNow = true;
                }
            }
        }
        if (!added) return false;
        RaiseQueue();
        if (startNow) await StartTrackAsync(track).ConfigureAwait(false);
        return true;
    }

    public async Task RemoveFromQueueAsync(int index)
    {
        bool stop = false;
        lock (_gate)
        {
            if (index < 0 || index >= _queue.Count) return;
            if (index == _queueIndex)
            {
                _queue.RemoveAt(index);
                _queueIndex = -1;
                _playerState = "idle";
                _positionSeconds = 0;
                _durationSeconds = 0;
                stop = true;
            }
            else
            {
                _queue.RemoveAt(index);
                if (index < _queueIndex) _queueIndex--;
            }
        }
        RaiseQueue();
        if (stop)
        {
            try { await BridgeCallAsync("/stop").ConfigureAwait(false); } catch { /* 忽略 */ }
            _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
            RaisePlayback();
        }
    }

    private async Task StartTrackAsync(MusicTrack track)
    {
        lock (_gate)
        {
            _playerState = "loading";
            _positionSeconds = 0;
            _durationSeconds = track.DurationMs > 0 ? track.DurationMs / 1000.0 : 0;
            _lastError = "";
        }
        RaisePlayback();
        try
        {
            var quality = Quality;
            await BridgeCallAsync($"/play?id={track.Id}&quality={Uri.EscapeDataString(quality)}", 5).ConfigureAwait(false);
            _pollTimer.Change(250, 500);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _playerState = "error";
                _lastError = ex.Message;
            }
            RaisePlayback();
        }
    }

    public async Task TogglePlayPauseAsync()
    {
        string state;
        MusicTrack? cur;
        lock (_gate)
        {
            state = _playerState;
            cur = _queueIndex >= 0 && _queueIndex < _queue.Count ? _queue[_queueIndex] : null;
        }

        if (state == "playing")
        {
            lock (_gate) _playerState = "paused";
            RaisePlayback();
            try { await BridgeCallAsync("/pause").ConfigureAwait(false); } catch { /* 轮询会纠正 */ }
            _pollTimer.Change(300, 600);
        }
        else if (state == "paused")
        {
            lock (_gate) _playerState = "playing";
            RaisePlayback();
            try { await BridgeCallAsync("/resume").ConfigureAwait(false); } catch { /* 轮询会纠正 */ }
            _pollTimer.Change(250, 500);
        }
        else if (state == "loading")
        {
            // 正在取流，忽略这次点击
        }
        else if (cur is not null)
        {
            await StartTrackAsync(cur).ConfigureAwait(false);
        }
    }

    public async Task NextAsync(bool manual = true)
    {
        MusicTrack? next = null;
        lock (_gate)
        {
            if (_queue.Count == 0) return;
            int idx;
            if (Mode == "shuffle" && _queue.Count > 1)
            {
                do { idx = Random.Shared.Next(_queue.Count); } while (idx == _queueIndex);
            }
            else
            {
                idx = (_queueIndex + 1) % _queue.Count;
            }
            _queueIndex = idx;
            next = _queue[idx];
        }
        RaiseQueue();
        if (next is not null) await StartTrackAsync(next).ConfigureAwait(false);
    }

    public async Task PrevAsync()
    {
        if (PositionSeconds > 3 && PlayerState is "playing" or "paused")
        {
            await SeekAsync(0).ConfigureAwait(false);
            return;
        }
        MusicTrack? prev = null;
        lock (_gate)
        {
            if (_queue.Count == 0) return;
            var idx = (_queueIndex - 1 + _queue.Count) % _queue.Count;
            _queueIndex = idx;
            prev = _queue[idx];
        }
        RaiseQueue();
        if (prev is not null) await StartTrackAsync(prev).ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        lock (_gate)
        {
            _playerState = "idle";
            _positionSeconds = 0;
            _durationSeconds = 0;
        }
        _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
        RaisePlayback();
        try { await BridgeCallAsync("/stop").ConfigureAwait(false); } catch { /* 忽略 */ }
    }

    public async Task SeekAsync(double seconds)
    {
        var dur = DurationSeconds;
        if (dur > 0) seconds = Math.Clamp(seconds, 0, dur);
        seconds = Math.Max(0, seconds);
        lock (_gate) _positionSeconds = seconds;
        RaisePlayback();
        try
        {
            var ms = (long)Math.Round(seconds * 1000);
            await BridgeCallAsync($"/seek?ms={ms.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);
        }
        catch { /* 忽略 */ }
    }

    public async Task SetVolumeAsync(double volume)
    {
        volume = Math.Clamp(volume, 0, 1);
        Volume = volume;
        try
        {
            var v = volume.ToString("0.###", CultureInfo.InvariantCulture);
            await BridgeCallAsync($"/volume?v={v}").ConfigureAwait(false);
        }
        catch { /* 忽略 */ }
        RaisePlayback();
    }

    public void CycleMode()
    {
        var next = Mode switch
        {
            "order" => "repeat",
            "repeat" => "shuffle",
            _ => "order",
        };
        Mode = next;
        SavePrefs();
        RaisePlayback();
    }

    public async Task CycleQualityAsync()
    {
        var next = Quality switch
        {
            "STANDARD" => "HIGHER",
            "HIGHER" => "EXHIGH",
            _ => "STANDARD",
        };
        Quality = next;
        SavePrefs();
        RaisePlayback();
        if (PlayerState is "playing" or "paused" or "ended")
        {
            var cur = Current;
            if (cur is not null) await StartTrackAsync(cur).ConfigureAwait(false);
        }
    }

    private async Task PollOnceAsync()
    {
        if (Interlocked.Exchange(ref _polling, 1) == 1) return;
        try
        {
            var text = await GetTextAsync(BridgeBase + "/status", 3).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var state = Str(root, "state");
            var pos = Dbl(root, "pos");
            var dur = Dbl(root, "duration");
            var err = Str(root, "error");
            var changed = false;
            lock (_gate)
            {
                if (state.Length == 0) state = _playerState;
                if (state != _playerState)
                {
                    changed = true;
                    if (state is "idle" or "ended" or "error")
                        _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
                }
                if (Math.Abs(pos - _positionSeconds) > 0.01) changed = true;
                if (dur > 0 && Math.Abs(dur - _durationSeconds) > 0.01)
                {
                    _durationSeconds = dur;
                    changed = true;
                }
                _playerState = state;
                _positionSeconds = pos;
                if (err.Length > 0) _lastError = err;
            }
            if (changed) RaisePlayback();

            if (state == "ended")
            {
                await AdvanceOnEndedAsync().ConfigureAwait(false);
            }
            else if (state == "error" && err.Length > 0)
            {
                var key = $"{Long(root, "id")}|{err}";
                if (_lastNotifiedError != key)
                {
                    _lastNotifiedError = key;
                    ModNotify.Warning(ModLang.T("music.toast.playFail"), err);
                }
            }
        }
        catch
        {
            // 瞬时网络错误：下一轮再试
        }
        finally
        {
            Interlocked.Exchange(ref _polling, 0);
        }
    }

    private async Task AdvanceOnEndedAsync()
    {
        MusicTrack? next = null;
        lock (_gate)
        {
            if (_queue.Count == 0)
            {
                _playerState = "idle";
                return;
            }
            int idx;
            if (Mode == "repeat")
            {
                idx = _queueIndex;
            }
            else if (Mode == "shuffle" && _queue.Count > 1)
            {
                do { idx = Random.Shared.Next(_queue.Count); } while (idx == _queueIndex);
            }
            else
            {
                idx = (_queueIndex + 1) % _queue.Count;
            }
            _queueIndex = idx;
            next = _queue[idx];
        }
        RaiseQueue();
        if (next is not null) await StartTrackAsync(next).ConfigureAwait(false);
    }

    public static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) seconds = 0;
        var total = (int)Math.Floor(seconds);
        var m = total / 60;
        var s = total % 60;
        return $"{m}:{s:00}";
    }

    public static string ModeLabel(string mode) => mode switch
    {
        "repeat" => ModLang.T("music.mode.repeat"),
        "shuffle" => ModLang.T("music.mode.shuffle"),
        _ => ModLang.T("music.mode.order"),
    };
}
