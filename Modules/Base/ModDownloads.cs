using System;
using System.Collections.Generic;
using System.Linq;

namespace Qingyao;

public enum DownloadState
{
    Running,
    Done,
    Failed,
}

/// <summary>任务里一个子步骤的状态，对应 PCL 任务管理卡片左侧的 勾 / 百分比 / 三点。</summary>
public enum StepState
{
    Waiting,
    Loading,
    Finished,
    Failed,
}

public sealed class DownloadStep
{
    public DownloadStep(string name) => Name = name;
    public string Name { get; }
    public StepState State { get; set; } = StepState.Waiting;
    public double Fraction { get; set; }
}

/// <summary>一条下载 / 安装任务的实时状态（任务管理页显示的就是它）。</summary>
public sealed class DownloadJob
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public DateTime StartedAt { get; } = DateTime.Now;

    public string Stage { get; set; } = "准备中";
    public double Fraction { get; set; }
    public long BytesDone { get; set; }
    public long BytesTotal { get; set; }
    public double BytesPerSecond { get; set; }
    public int Done { get; set; }
    public int Total { get; set; }
    public DownloadState State { get; set; } = DownloadState.Running;
    public string Message { get; set; } = "";
    public DateTime FinishedAt { get; set; }

    /// <summary>PCL 式子步骤清单（原版安装就是那九步）。</summary>
    public List<DownloadStep> Steps { get; } = new();

    public bool HasSteps => Steps.Count > 0;

    internal long LastBytes;
    internal DateTime LastTick = DateTime.Now;

    /// <summary>没有步骤清单的任务（单个文件）由界面补一行显示，缓存放在这里。</summary>
    internal DownloadStep? SingleStep;

    public bool IsRunning => State == DownloadState.Running;

    /// <summary>「剩余文件」用：还没下完的文件数。</summary>
    public int RemainFiles => Math.Max(0, Total - Done);

    public string PercentText => Total > 0
        ? $"{Math.Clamp(Fraction, 0, 1) * 100:0}%"
        : BytesTotal > 0
            ? $"{Math.Clamp((double)BytesDone / BytesTotal, 0, 1) * 100:0}%"
            : State == DownloadState.Running ? "…" : "100%";

    public string SpeedText => State != DownloadState.Running || BytesPerSecond <= 0
        ? ""
        : ModCommunity.Size((long)BytesPerSecond) + "/s";

    public string AmountText
    {
        get
        {
            if (BytesTotal > 0) return $"{ModCommunity.Size(BytesDone)} / {ModCommunity.Size(BytesTotal)}";
            if (BytesDone > 0) return ModCommunity.Size(BytesDone);
            return "";
        }
    }
}

/// <summary>
/// 全局下载任务中心：所有真正在下载的东西（游戏版本、加载器、整合包、单个模组）都登记一条，
/// 右下角的下载按钮据此点亮，点开就是 PCL 同款「任务管理」整页，进度变化通过 <see cref="Changed"/> 推给界面。
/// </summary>
public static class ModDownloads
{
    private static readonly List<DownloadJob> Items = new();

    /// <summary>任务有任何变化（新建 / 进度 / 结束 / 清除）。</summary>
    public static event Action? Changed;

    public static IReadOnlyList<DownloadJob> Jobs => Items;

    public static bool HasRunning => Items.Any(j => j.IsRunning);

    public static int RunningCount => Items.Count(j => j.IsRunning);

    /// <summary>有没有任务（含刚做完还没清掉的）。没有就藏起右下角的圆按钮。</summary>
    public static bool Any => Items.Count > 0;

    /// <summary>所有进行中任务的平均进度（0..1），给圆按钮外圈那道弧用。</summary>
    public static double AverageFraction
    {
        get
        {
            var active = Items.Where(j => j.IsRunning).ToList();
            if (active.Count == 0) return 0;
            return active.Average(j => Math.Clamp(j.Fraction, 0, 1));
        }
    }

    /// <summary>还没下完的文件总数，对应 PCL 任务管理左栏的「剩余文件」。</summary>
    public static int RemainFiles => Items.Where(j => j.IsRunning).Sum(j => j.RemainFiles);

    public static DownloadJob Begin(string title, string detail = "", long bytesTotal = 0, int total = 0)
    {
        var job = new DownloadJob { Title = title, Detail = detail };
        if (bytesTotal > 0) job.BytesTotal = bytesTotal;
        if (total > 0) job.Total = total;
        Items.Add(job);
        Raise();
        return job;
    }

    /// <summary>给任务装上 PCL 式步骤清单（顺序即安装顺序）。</summary>
    public static void SetSteps(DownloadJob job, params string[] names)
    {
        job.Steps.Clear();
        foreach (var name in names) job.Steps.Add(new DownloadStep(name));
        Raise();
    }

    /// <summary>接安装器推来的 InstallProgress。</summary>
    public static void Report(DownloadJob job, InstallProgress p)
    {
        job.Stage = string.IsNullOrWhiteSpace(p.Message) ? p.Stage : p.Message;
        if (p.Total > 0)
        {
            job.Total = p.Total;
            job.Done = p.Done;
            job.Fraction = p.Fraction;
        }
        if (p.BytesTotal > 0)
        {
            job.BytesTotal = p.BytesTotal;
            job.BytesDone = p.BytesDone;
        }
        TickSpeed(job, p.BytesDone);
        ApplyStage(job, p);
        Raise();
    }

    /// <summary>单文件下载按字节喂进度。</summary>
    public static void ReportBytes(DownloadJob job, long bytesDone, long bytesTotal)
    {
        if (bytesTotal > 0) job.BytesTotal = bytesTotal;
        job.BytesDone = bytesDone;
        if (job.BytesTotal > 0) job.Fraction = Math.Clamp((double)bytesDone / job.BytesTotal, 0, 1);
        TickSpeed(job, bytesDone);
        Raise();
    }

    public static void SetStage(DownloadJob job, string stage)
    {
        job.Stage = stage;
        Raise();
    }

    public static void Finish(DownloadJob job, bool ok, string message = "")
    {
        job.State = ok ? DownloadState.Done : DownloadState.Failed;
        job.FinishedAt = DateTime.Now;
        job.BytesPerSecond = 0;
        if (ok)
        {
            job.Fraction = 1;
            job.Stage = string.IsNullOrWhiteSpace(message) ? "完成" : message;
            foreach (var step in job.Steps)
            {
                step.State = StepState.Finished;
                step.Fraction = 1;
            }
        }
        else
        {
            job.Stage = string.IsNullOrWhiteSpace(message) ? "失败" : message;
            var running = job.Steps.FirstOrDefault(s => s.State == StepState.Loading);
            if (running is not null) running.State = StepState.Failed;
        }
        job.Message = message;
        Raise();
    }

    public static void Remove(DownloadJob job)
    {
        if (Items.Remove(job)) Raise();
    }

    /// <summary>清掉已经结束的任务（还在跑的不动）。</summary>
    public static void ClearFinished()
    {
        if (Items.RemoveAll(j => !j.IsRunning) > 0) Raise();
    }

    /// <summary>把安装器报的阶段推到步骤清单上，并换算成整条任务的总进度。</summary>
    private static void ApplyStage(DownloadJob job, InstallProgress p)
    {
        if (job.Steps.Count == 0) return;
        var index = job.Steps.FindIndex(s => string.Equals(s.Name, p.Stage, StringComparison.Ordinal));
        if (index < 0) return;

        // 有字节数就按字节算步骤内进度（跟 PCL 一样能看到 85% 这种中间值）
        var stageFraction = p.BytesTotal > 0
            ? Math.Clamp((double)p.BytesDone / p.BytesTotal, 0, 1)
            : Math.Clamp(p.Fraction, 0, 1);
        if (p.BytesTotal <= 0 && p.Total > 0 && p.Done >= p.Total) stageFraction = 1;

        for (var i = 0; i < job.Steps.Count; i++)
        {
            var step = job.Steps[i];
            if (i < index)
            {
                step.State = StepState.Finished;
                step.Fraction = 1;
            }
            else if (i == index)
            {
                if (step.State == StepState.Finished) continue;
                step.State = StepState.Loading;
                step.Fraction = stageFraction;
            }
            else if (step.State != StepState.Finished)
            {
                step.State = StepState.Waiting;
                step.Fraction = 0;
            }
        }

        // 总进度 = 已完成步骤 + 当前步骤内进度，等价于 PCL 那套加权平均
        job.Fraction = (index + stageFraction) / job.Steps.Count;
    }

    private static void TickSpeed(DownloadJob job, long bytes)
    {
        var now = DateTime.Now;
        var seconds = (now - job.LastTick).TotalSeconds;
        if (seconds < 0.25) return;
        var delta = bytes - job.LastBytes;
        if (delta >= 0 && job.LastTick != default)
        {
            var instant = delta / seconds;
            // 稍微平滑一下，别让数字乱跳
            job.BytesPerSecond = job.BytesPerSecond <= 0 ? instant : job.BytesPerSecond * 0.6 + instant * 0.4;
        }
        job.LastBytes = bytes;
        job.LastTick = now;
    }

    private static void Raise()
    {
        try { Changed?.Invoke(); } catch { /* 界面刷新失败不影响下载 */ }
    }
}
