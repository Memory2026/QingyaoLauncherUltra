using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
namespace Qingyao;

/// <summary>
/// 游戏进程：启动、日志实时回传（同时落盘到 logs/launch-*.log）、退出码上报。
/// </summary>
public sealed class ModGame
{
    private Process? _process;
    private readonly object _gate = new();

    public event Action<string>? LogReceived;
    public event Action<int>? Exited;

    /// <summary>进程真的起来了：启动日志窗口靠它自己弹出来（启动失败的抛错不算）。</summary>
    public event Action<string>? Started;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                try { return _process is { HasExited: false }; }
                catch { return false; }
            }
        }
    }

    public string? LogFilePath { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public int? LastExitCode { get; private set; }

    /// <summary>这一局是哪个实例启动的（日志窗口标题要用）。</summary>
    public string? VersionId { get; private set; }

    /// <summary>启动用的 Java 可执行文件（导出运行栈时找同目录的 jcmd）。</summary>
    public string? JavaExe { get; private set; }

    /// <summary>正在运行的游戏进程 PID（设置 · 启动 里的进程优先级要用）。</summary>
    public int? Pid
    {
        get
        {
            lock (_gate)
            {
                try { return _process?.Id; }
                catch { return null; }
            }
        }
    }

    public void Start(LaunchPlan plan)
    {
        if (IsRunning) throw new InvalidOperationException("游戏已经在运行了。");

        ModBase.EnsureDirs();
        var logPath = Path.Combine(ModBase.LogsDir, $"launch-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        LogFilePath = logPath;
        StartedAt = DateTime.Now;
        LastExitCode = null;
        VersionId = plan.VersionId;
        JavaExe = plan.JavaExe;

        var psi = new ProcessStartInfo(plan.JavaExe)
        {
            WorkingDirectory = plan.WorkDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in plan.Arguments) psi.ArgumentList.Add(arg);

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) Emit(e.Data, logPath); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) Emit(e.Data, logPath); };
        proc.Exited += (_, _) =>
        {
            var code = -1;
            try { code = proc.ExitCode; } catch { }
            LastExitCode = code;
            try
            {
                File.AppendAllText(logPath, $"游戏进程已退出（退出码 {code}）。" + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // 日志落盘失败不影响退出处理
            }

            // 这是启动器自己的结论，按启动器行发（窗口里才会带时间、落到「启动器」那一档）
            ModServices.Shared.AppendLog($"游戏进程已退出（退出码 {code}）。");
            Exited?.Invoke(code);
        };

        lock (_gate) _process = proc;

        Emit($"启动命令：{plan.JavaExe} {string.Join(' ', plan.Arguments)}", logPath);
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        Started?.Invoke(plan.VersionId);
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_process is null) return;
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程刚好退出
            }
        }
    }

    private void Emit(string line, string logPath)
    {
        LogReceived?.Invoke(line);
        try
        {
            File.AppendAllText(logPath, line + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
            // 日志落盘失败不影响游戏
        }
    }
}
