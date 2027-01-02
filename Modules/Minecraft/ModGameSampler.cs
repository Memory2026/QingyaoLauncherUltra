using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Qingyao;

/// <summary>
/// 一次采样：CPU 占比（按核心数折算到 0–100）、内存占用（MB）与它占整机内存的比例（0–100），
/// 加上 GPU 占比（拿不到就是 -1）和进程是否还活着。
/// </summary>
public readonly record struct GameSample(double Cpu, double MemoryMb, double MemoryShare, double Gpu, long Pid, bool Running)
{
    public static GameSample Idle => new(0, 0, 0, -1, 0, false);
}

/// <summary>
/// 给日志窗口的三个仪表取数：CPU、内存按游戏进程采；GPU 走整机显卡的占用率
/// （macOS 读 ioreg 里 IOAccelerator 的「Device Utilization %」，不需要额外授权；
/// 系统不提供读数时返回 -1，界面显示「—」，绝不编一个假数字）。
/// </summary>
public sealed class ModGameSampler
{
    private readonly Queue<double> _cpuHistory = new();
    private readonly Queue<double> _memoryHistory = new();
    private int _lastPid;

    public const int History = 24;

    public IReadOnlyCollection<double> CpuHistory => _cpuHistory;
    public IReadOnlyCollection<double> MemoryHistory => _memoryHistory;

    /// <summary>整机物理内存（MB），取不到就是 0；只读一次。</summary>
    private static readonly double TotalMemoryMb = ReadTotalMemoryMb();

    public GameSample Sample(int? pid, bool running)
    {
        if (pid is null || !running)
        {
            if (_lastPid != 0)
            {
                _lastPid = 0;
                Reset();
            }

            return GameSample.Idle;
        }

        _lastPid = pid.Value;
        var (cpu, memoryMb) = ReadProcess(pid.Value);
        Push(_cpuHistory, cpu);
        Push(_memoryHistory, memoryMb);
        var share = TotalMemoryMb > 0 ? Math.Clamp(memoryMb / TotalMemoryMb * 100, 0, 100) : 0;
        return new GameSample(cpu, memoryMb, share, ReadGpu(), pid.Value, true);
    }

    public void Reset()
    {
        _cpuHistory.Clear();
        _memoryHistory.Clear();
    }

    /// <summary>整机内存：macOS 走 sysctl，Linux 读 meminfo，其它情况退回 .NET 自己算的可用上限。</summary>
    private static double ReadTotalMemoryMb()
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("sysctl") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                psi.ArgumentList.Add("-n");
                psi.ArgumentList.Add("hw.memsize");
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    var text = proc.StandardOutput.ReadToEnd().Trim();
                    proc.WaitForExit(1500);
                    if (double.TryParse(text, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var bytes) && bytes > 0)
                        return Math.Round(bytes / 1024.0 / 1024.0, 0);
                }
            }
            else if (OperatingSystem.IsLinux())
            {
                foreach (var line in System.IO.File.ReadLines("/proc/meminfo"))
                {
                    if (!line.StartsWith("MemTotal:", StringComparison.Ordinal)) continue;
                    var digits = new string(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(line, char.IsDigit)));
                    if (int.TryParse(digits, out var kb) && kb > 0) return kb / 1024.0;
                }
            }
        }
        catch
        {
            // 读不到就走下面的兜底
        }

        try
        {
            var available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            if (available > 0) return Math.Round(available / 1024.0 / 1024.0, 0);
        }
        catch
        {
            // 兜底也拿不到就返回 0，比例显示 0
        }

        return 0;
    }

    private static void Push(Queue<double> history, double value)
    {
        history.Enqueue(value);
        while (history.Count > History) history.Dequeue();
    }

    private double? _gpuCache;
    private DateTime _gpuAt = DateTime.MinValue;

    /// <summary>整机 GPU 占用（0–100）：macOS 走 ioreg 的 Device Utilization %，一秒内复用同一个读数。</summary>
    private double ReadGpu()
    {
        if (DateTime.Now - _gpuAt < TimeSpan.FromMilliseconds(900) && _gpuCache is { } cached) return cached;
        _gpuAt = DateTime.Now;
        _gpuCache = ReadGpuCore();
        return _gpuCache ?? -1;
    }

    private static double? ReadGpuCore()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            var psi = new ProcessStartInfo("ioreg")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-r");
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-w");
            psi.ArgumentList.Add("0");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("IOAccelerator");
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            var text = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(1500);

            // 一台机器可能有多块加速器，取负担最重的那块
            var mark = "\"Device Utilization %\"=";
            var best = -1.0;
            var at = text.IndexOf(mark, StringComparison.Ordinal);
            while (at >= 0)
            {
                var digits = at + mark.Length;
                var end = digits;
                while (end < text.Length && (char.IsDigit(text[end]) || text[end] == '-' || text[end] == '.')) end++;
                if (end > digits && double.TryParse(text[digits..end], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var value) && value > best)
                    best = value;
                at = text.IndexOf(mark, end, StringComparison.Ordinal);
            }

            return best < 0 ? null : Math.Clamp(best, 0, 100);
        }
        catch
        {
            return null;
        }
    }

    private static (double Cpu, double MemoryMb) ReadProcess(int pid)
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
        {
            try
            {
                var psi = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "ps" : "ps")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add("%cpu=,rss=");
                psi.ArgumentList.Add("-p");
                psi.ArgumentList.Add(pid.ToString());
                using var proc = Process.Start(psi);
                if (proc is null) return (0, 0);
                var text = proc.StandardOutput.ReadToEnd().Trim();
                proc.WaitForExit(1500);
                var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return (0, 0);
                var raw = double.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var cpuValue) ? cpuValue : 0;
                var rssKb = double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var rss) ? rss : 0;
                // ps 的 %cpu 是「单核 100%」，这里按核心数折算成整机占比，跟 PCL 的百分比同一个意思
                var normalized = Math.Clamp(raw / Math.Max(1, Environment.ProcessorCount), 0, 100);
                return (Math.Round(normalized, 1), Math.Round(rssKb / 1024, 0));
            }
            catch
            {
                return (0, 0);
            }
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return (0, Math.Round(process.WorkingSet64 / 1024.0 / 1024.0, 0));
        }
        catch
        {
            return (0, 0);
        }
    }
}
