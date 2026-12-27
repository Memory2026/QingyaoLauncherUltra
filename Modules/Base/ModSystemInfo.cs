using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>
/// 给「软件信息」页和内存卡取数：系统版本、设备型号、CPU、内存可用量、磁盘、运行时。
/// macOS 走 sysctl / sw_vers / df，Windows 走 Environment 与 DriveInfo。
/// </summary>
public static class ModSystemInfo
{
    private static readonly Dictionary<string, string> Cache = new();

    public static string Run(string file, string args)
    {
        try
        {
            var info = new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(info);
            if (p is null) return "";
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(2500);
            return text.Trim();
        }
        catch
        {
            return "";
        }
    }

    public static string Sysctl(string key)
    {
        if (Cache.TryGetValue(key, out var hit)) return hit;
        var value = OperatingSystem.IsMacOS() ? Run("sysctl", "-n " + key) : "";
        Cache[key] = value;
        return value;
    }

    public static string ProductVersion => SysctlCached("__osver", () =>
        OperatingSystem.IsMacOS() ? Run("sw_vers", "-productVersion") : Environment.OSVersion.Version.ToString());

    public static string BuildVersion => SysctlCached("__osbuild", () =>
        OperatingSystem.IsMacOS() ? Run("sw_vers", "-buildVersion") : "");

    public static string KernelRelease => SysctlCached("__kern", () =>
        OperatingSystem.IsMacOS() ? Run("uname", "-r") : Environment.OSVersion.VersionString);

    public static string Model => SysctlCached("__model", () =>
        OperatingSystem.IsMacOS() ? Sysctl("hw.model") : "");

    public static string CpuName => SysctlCached("__cpu", () =>
    {
        if (OperatingSystem.IsMacOS())
        {
            var brand = Sysctl("machdep.cpu.brand_string");
            return brand.Length > 0 ? brand : "Apple Silicon（" + RuntimeInformation.ProcessArchitecture + "）";
        }

        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "未知";
    });

    public static int PhysicalCores
    {
        get
        {
            var text = SysctlCached("__pcore", () =>
                OperatingSystem.IsMacOS() ? Sysctl("hw.physicalcpu") : Environment.ProcessorCount.ToString());
            return int.TryParse(text, out var n) && n > 0 ? n : Environment.ProcessorCount;
        }
    }

    public static long TotalMemoryBytes
    {
        get
        {
            if (OperatingSystem.IsMacOS())
            {
                var raw = Sysctl("hw.memsize");
                if (long.TryParse(raw, out var bytes) && bytes > 0) return bytes;
            }

            var info = GC.GetGCMemoryInfo();
            return info.TotalAvailableMemoryBytes > 0 ? info.TotalAvailableMemoryBytes : 8L * 1024 * 1024 * 1024;
        }
    }

    /// <summary>可用内存：macOS 取 vm_stat 的 free + inactive + speculative。</summary>
    public static long AvailableMemoryBytes
    {
        get
        {
            if (OperatingSystem.IsMacOS())
            {
                var text = Run("vm_stat", "");
                if (text.Length > 0)
                {
                    long pageSize = 4096;
                    var ps = text.Split('\n').FirstOrDefault(l => l.Contains("page size of"));
                    if (ps is not null)
                    {
                        var digits = new string(ps.Where(char.IsDigit).ToArray());
                        if (long.TryParse(digits, out var size) && size > 0) pageSize = size;
                    }

                    long pages = 0;
                    foreach (var line in text.Split('\n'))
                    {
                        if (!(line.StartsWith("Pages free", StringComparison.Ordinal)
                              || line.StartsWith("Pages inactive", StringComparison.Ordinal)
                              || line.StartsWith("Pages speculative", StringComparison.Ordinal)))
                            continue;
                        var digits = new string(line.SkipWhile(c => c != ':').Where(char.IsDigit).ToArray());
                        if (long.TryParse(digits, out var n)) pages += n;
                    }

                    if (pages > 0) return pages * pageSize;
                }
            }

            return Math.Max(0, TotalMemoryBytes / 4);
        }
    }

    public static double MemoryUsagePercent => TotalMemoryBytes <= 0
        ? 0
        : Math.Clamp((TotalMemoryBytes - AvailableMemoryBytes) * 100.0 / TotalMemoryBytes, 0, 100);

    public static string FormatGiB(long bytes) => (bytes / 1024d / 1024d / 1024d).ToString("0.00") + " GiB";

    public static string FormatMiB(long bytes) => (bytes / 1024d / 1024d).ToString("0") + " MiB";

    /// <summary>磁盘：返回 (可用, 总量)。</summary>
    public static (long Free, long Total) Disk(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full) ?? "/";
            var drive = DriveInfo.GetDrives().FirstOrDefault(d =>
                string.Equals(d.Name.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase));
            if (drive is not null && drive.IsReady) return (drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch
        {
            // 取不到就退回 df
        }

        try
        {
            var text = Run("df", "-k " + Quote(path));
            var line = text.Split('\n').LastOrDefault(l => l.Trim().Length > 0);
            if (line is not null)
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4
                    && long.TryParse(parts[1], out var totalKb)
                    && long.TryParse(parts[3], out var freeKb))
                    return (freeKb * 1024, totalKb * 1024);
            }
        }
        catch
        {
            // ignore
        }

        return (0, 0);
    }

    private static string Quote(string path) => "\"" + path.Replace("\"", "\\\"") + "\"";

    public static string SystemUptimeText
    {
        get
        {
            var up = TimeSpan.Zero;
            if (OperatingSystem.IsMacOS())
            {
                var text = Run("sysctl", "-n kern.boottime");
                var idx = text.IndexOf("sec =", StringComparison.Ordinal);
                if (idx >= 0)
                {
                    var digits = new string(text[(idx + 5)..].TakeWhile(c => char.IsDigit(c) || c == ' ').Where(char.IsDigit).ToArray());
                    if (long.TryParse(digits, out var boot))
                    {
                        var bootTime = DateTimeOffset.FromUnixTimeSeconds(boot);
                        up = DateTimeOffset.Now - bootTime;
                    }
                }
            }

            if (up <= TimeSpan.Zero && OperatingSystem.IsWindows())
                up = TimeSpan.FromMilliseconds(Environment.TickCount64);

            return up <= TimeSpan.Zero
                ? "未知"
                : $"{(int)up.TotalDays}:{up.Hours:00}:{up.Minutes:00}:{up.Seconds:00}";
        }
    }

    public static long ProcessMemoryBytes
    {
        get
        {
            try { return Process.GetCurrentProcess().WorkingSet64; }
            catch { return 0; }
        }
    }

    public static TimeSpan ProcessUptime
    {
        get
        {
            try { return DateTime.Now - Process.GetCurrentProcess().StartTime; }
            catch { return TimeSpan.Zero; }
        }
    }

    /// <summary>显示器 / 显卡信息走 system_profiler，慢，异步取。</summary>
    public static Task<(string Gpu, string Driver, string Display, string Resolution)> QueryGpuAsync() =>
        Task.Run(() =>
        {
            if (!OperatingSystem.IsMacOS())
                return ("未知", "未知", "", "");
            var json = Run("system_profiler", "SPDisplaysDataType -json");
            if (json.Length == 0) return ("未知", "未知", "", "");
            var gpu = JsonValue(json, "sppci_model");
            var driver = JsonRaw(json, "spdisplays_mtlgpufamilysupport");
            var display = JsonValue(json, "spdisplays_display_type");
            var res = JsonValue(json, "spdisplays_resolution");
            return (gpu.Length > 0 ? gpu : "未知", driver.Length > 0 ? driver : "未知", display, res);
        });

    private static string JsonValue(string json, string key)
    {
        var idx = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
        if (idx < 0) return "";
        var colon = json.IndexOf(':', idx);
        if (colon < 0) return "";
        var start = json.IndexOf('"', colon + 1);
        if (start < 0) return "";
        var end = json.IndexOf('"', start + 1);
        return end > start ? json[(start + 1)..end] : "";
    }

    private static string JsonRaw(string json, string key)
    {
        var idx = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
        if (idx < 0) return "";
        var colon = json.IndexOf(':', idx);
        if (colon < 0) return "";
        var end = json.IndexOfAny(new[] { ',', '}', '\n' }, colon + 1);
        var slice = end > colon ? json[(colon + 1)..end].Trim().Trim('"') : "";
        return slice;
    }

    private static string SysctlCached(string cacheKey, Func<string> factory)
    {
        if (Cache.TryGetValue(cacheKey, out var hit)) return hit;
        var value = factory();
        Cache[cacheKey] = value;
        return value;
    }
}
