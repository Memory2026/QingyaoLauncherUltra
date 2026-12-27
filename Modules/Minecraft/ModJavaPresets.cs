using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>
/// 启动器自带的 Java 预设：Java 8 / 21 / 25。
/// 点「安装」就从 Adoptium（没有的走 Azul Zulu）拉一份对应大版本的 Java 运行时解到 &lt;游戏根&gt;/runtime/qingyao-java-N，
/// 之后 ModJava.Detect 会自动把它扫进 Java 列表，按版本要求自动挑。
/// </summary>
public sealed record JavaPreset(int Feature, string Title, string NoteKey);

public static class ModJavaPresets
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(20) };

    public static IReadOnlyList<JavaPreset> All { get; } = new[]
    {
        new JavaPreset(8, "Java 8", "java.preset.use8"),
        new JavaPreset(21, "Java 21", "java.preset.use21"),
        new JavaPreset(25, "Java 25", "java.preset.use25"),
    };

    private static void Trace(string text)
    {
        try
        {
            File.AppendAllText("/tmp/qa-java.log", $"{DateTime.Now:HH:mm:ss} {text}\n");
        }
        catch { /* 日志失败不影响安装 */ }
    }

    public static string Root(ModConfig cfg) => Path.Combine(cfg.GameRoot, "runtime");

    public static string Dir(ModConfig cfg, int feature) => Path.Combine(Root(cfg), $"qingyao-java-{feature}");

    /// <summary>这个预设装过就返回它的 java 路径，没装返回 null。</summary>
    public static string? Installed(ModConfig cfg, int feature)
    {
        var dir = Dir(cfg, feature);
        if (!Directory.Exists(dir)) return null;
        return FindExe(dir);
    }

    private static string FindExe(string root)
    {
        var exe = OperatingSystem.IsWindows() ? "java.exe" : "java";
        try
        {
            return Directory.EnumerateFiles(root, exe, SearchOption.AllDirectories)
                .Where(p => string.Equals(Path.GetFileName(Path.GetDirectoryName(p)), "bin", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Length)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>下载并解压某个预设。progress 里给的是人话状态，失败返回原因。</summary>
    public static async Task<(bool Ok, string Message, string? Exe)> InstallAsync(ModConfig cfg, JavaPreset preset, Action<string> progress)
    {
        var os = OperatingSystem.IsMacOS() ? "mac" : OperatingSystem.IsWindows() ? "windows" : "linux";
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "aarch64",
            Architecture.X64 => "x64",
            Architecture.Arm => "arm",
            _ => "x64",
        };
        try
        {
            Trace($"query feature={preset.Feature} os={os} arch={arch}");
            progress(ModLang.T("java.preset.query"));
            var (link, version) = await ResolveAsync(preset.Feature, os, arch);
            if (link.Length == 0) return (false, ModLang.F("java.preset.nopkg", preset.Title), null);

            var tmp = Path.Combine(Path.GetTempPath(),
                "qingyao-jdk-" + Guid.NewGuid().ToString("N")[..8] + Path.GetExtension(new Uri(link).AbsolutePath));
            Trace("link=" + link);
            progress(ModLang.F("java.preset.downloading", preset.Title));
            await DownloadAsync(link, tmp, pct => progress(ModLang.F("java.preset.progress", preset.Title, pct)));

            Trace("download done, tmp=" + tmp + " size=" + (File.Exists(tmp) ? new FileInfo(tmp).Length.ToString() : "?"));
            progress(ModLang.T("java.preset.extract"));
            var dir = Dir(cfg, preset.Feature);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            if (tmp.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                ZipFile.ExtractToDirectory(tmp, dir);
            else
                ExtractTarGz(tmp, dir);
            try { File.Delete(tmp); } catch { }

            var exe = FindExe(dir);
            Trace("extracted, exe=" + (exe ?? "null"));
            if (exe is null) return (false, ModLang.T("java.preset.noexe"), null);
            progress(ModLang.F("java.preset.installed", preset.Title, version));
            return (true, ModLang.F("java.preset.installed", preset.Title, version), exe);
        }
        catch (Exception ex)
        {
            Trace("FAILED " + ex);
            return (false, ModLang.F("java.preset.failed", ex.Message), null);
        }
    }

    /// <summary>先找 JRE（跑游戏够用、包小一半），没有再退到 JDK。</summary>
    private static async Task<(string Link, string Version)> ResolveAsync(int feature, string os, string arch)
    {
        foreach (var kind in new[] { "jre", "jdk" })
        {
            var api = $"https://api.adoptium.net/v3/assets/latest/{feature}/hotspot"
                      + $"?architecture={arch}&image_type={kind}&os={os}&vendor=eclipse";
            try
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(api));
                var first = doc.RootElement.EnumerateArray().FirstOrDefault();
                if (first.ValueKind != JsonValueKind.Object) continue;
                var package = first.GetProperty("binary").GetProperty("package");
                var link = package.GetProperty("link").GetString() ?? "";
                var version = first.GetProperty("version").GetProperty("semver").GetString() ?? "";
                if (link.Length > 0) return (link, version);
            }
            catch { /* 这个类型没有就换下一个 */ }
        }

        // Adoptium 缺的（比如苹果芯 Mac 上的 Java 8）走 Azul Zulu。
        var azulOs = os switch { "mac" => "macos", "windows" => "windows", _ => "linux" };
        var azulArch = arch == "aarch64" ? "aarch64" : "x64";
        var azulType = os == "windows" ? "zip" : "tar.gz";
        foreach (var kind in new[] { "jre", "jdk" })
        {
            var api = "https://api.azul.com/metadata/v1/zulu/packages/"
                      + $"?java_version={feature}&os={azulOs}&arch={azulArch}"
                      + $"&java_package_type={kind}&archive_type={azulType}"
                      + "&latest=true&release_status=ga&availability_types=CA";
            try
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(api));
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var name = item.GetProperty("name").GetString() ?? "";
                    var url = item.GetProperty("download_url").GetString() ?? "";
                    if (url.Length == 0 || name.Contains("-fx-")) continue;
                    var version = item.TryGetProperty("java_version", out var jv)
                        ? string.Join(".", jv.EnumerateArray().Select(x => x.GetInt32()))
                        : "";
                    return (url, version);
                }
            }
            catch { /* 换下一个类型 */ }
        }
        return ("", "");
    }

    private static async Task DownloadAsync(string url, string dest, Action<int> progress)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? 0;
        await using var source = await resp.Content.ReadAsStreamAsync();
        await using var target = File.Create(dest);
        var buffer = new byte[81920];
        long read = 0;
        var last = -1;
        int n;
        while ((n = await source.ReadAsync(buffer)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, n));
            read += n;
            if (total <= 0) continue;
            var pct = (int)(read * 100 / total);
            if (pct == last) continue;
            last = pct;
            progress(pct);
        }
    }

    private static void ExtractTarGz(string file, string dest)
    {
        if (OperatingSystem.IsWindows())
            throw new InvalidOperationException("这个包在 Windows 上要用 zip 解。");
        var psi = new ProcessStartInfo("tar", $"-xzf \"{file}\" -C \"{dest}\"")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi) ?? throw new IOException("找不到 tar。");
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0) throw new IOException("tar 解压失败：" + err.Trim());
    }
}
