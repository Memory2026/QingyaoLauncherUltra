using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media;

namespace Qingyao;

/// <summary>日志里一小段的语义，每种语义对应一种颜色（版式与配色参照 PCL 的启动日志窗口）。</summary>
public enum LaunchLogTone : byte
{
    Text, Muted, Time, Thread, Source,
    LevelInfo, LevelWarn, LevelError, LevelDebug,
    Warn, Error, Debug, Stack, Launcher, Notice,
}

/// <summary>可以按种类筛的日志级别。</summary>
[Flags]
public enum LaunchLogKind
{
    None = 0,
    Info = 1,
    Warn = 2,
    Error = 4,
    Debug = 8,
    Launcher = 16,
    All = Info | Warn | Error | Debug | Launcher,
}

public readonly record struct LaunchLogSpan(int Start, int Length, LaunchLogTone Tone);

/// <summary>一行日志：原文 + 切好的彩色片段；PrefixLength 是「时间 线程 级别 来源」那段的长度。</summary>
public sealed class LaunchLogLine
{
    public LaunchLogLine(string text, LaunchLogSpan[] spans, int prefixLength, LaunchLogKind kind)
    {
        Text = text;
        Spans = spans;
        PrefixLength = prefixLength;
        Kind = kind;
    }

    public string Text { get; }
    public LaunchLogSpan[] Spans { get; }
    /// <summary>换行时消息只从自己那一列往下续，不会绕回时间轴的下面。</summary>
    public int PrefixLength { get; }
    public LaunchLogKind Kind { get; }
    /// <summary>整行底色用哪一档：警告淡黄、错误淡红，不看 Kind 免得栈脚把计数抬高。</summary>
    public LaunchLogKind Band { get; init; }
    public long Sequence { get; set; }
    /// <summary>这一行是什么时候进窗口的（毫秒时间戳），0 表示老日志、不做入场动画。</summary>
    public long ArrivedAt { get; set; }

    public override string ToString() => Text;
}

/// <summary>
/// 把 Minecraft 与启动器的输出切成「时间 / 线程 / 级别 / Logger / 消息 / 栈」几段。
/// 认不出来的行原样显示，不丢内容。
/// </summary>
public static class LaunchLogParser
{
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    // [12:34:56] [Render thread/INFO]: …   [12:34:56.789] [main/WARN] [mixin/]: …
    private static readonly Regex GameLine = new(
        @"^(?<time>\[\d{1,2}:\d{2}:\d{2}(?:[.,]\d{1,3})?\])\s*(?<head>\[(?<thread>[^\]]*?)/(?<level>[A-Z]{3,7})\])(?<source>\s*(?:\[[^\]]*\]|\([^)]*\)))?(?<colon>\s*:)?",
        Options);

    // 2013-04-13 12:34:56 [INFO] [Minecraft-Client] …（1.7 之前）
    private static readonly Regex OldLine = new(
        @"^(?<time>\d{4}-\d{2}-\d{2} \d{1,2}:\d{2}:\d{2})\s+(?<head>\[(?<level>[A-Z]{3,7})\])(?<source>\s*\[[^\]]*\])?(?<colon>\s*:)?",
        Options);

    // 启动器自己写的行：[12:34:56] 文本
    private static readonly Regex LauncherLine = new(@"^(?<time>\[\d{1,2}:\d{2}:\d{2}\])\s(?!\s*\[[^\]]*/[A-Z]{3,7}\])", Options);

    private static readonly Regex StackLine = new(
        @"^(?:\s+at\s|\s*\.\.\.\s\d+\s(?:more|common frames omitted)|\s*Caused by:|\s*Suppressed:|Exception in thread\s|(?:[A-Za-z_\$][\w\$]*\.)+[A-Z][\w\$]*(?:Exception|Error|Throwable)(?::|$))",
        Options);

    public static LaunchLogLine[] ParseBatch(string batch, ref LaunchLogKind lastGameKind)
    {
        if (string.IsNullOrEmpty(batch)) return Array.Empty<LaunchLogLine>();
        var raw = batch.Split('\n');
        var lines = new List<LaunchLogLine>(raw.Length);
        for (var index = 0; index < raw.Length; index++)
        {
            var text = raw[index].TrimEnd('\r');
            if (text.Length == 0 && index == raw.Length - 1) continue;
            // 栈行开头是一个 Tab，直接铺出去宽度随字体跑，换成 4 个空格缩进更整齐
            if (text.Length > 0 && text[0] == '\t') text = "    " + text.TrimStart('\t');
            lines.Add(Parse(text, ref lastGameKind));
        }

        return lines.ToArray();
    }

    public static LaunchLogLine Parse(string text)
    {
        var last = LaunchLogKind.Info;
        return Parse(text, ref last);
    }

    private static LaunchLogLine Parse(string text, ref LaunchLogKind lastGameKind)
    {
        var spans = new List<LaunchLogSpan>(8);
        var match = GameLine.Match(text);
        if (!match.Success) match = OldLine.Match(text);
        if (match.Success)
        {
            var level = match.Groups["level"].Value;
            var (label, message) = Level(level);
            Add(spans, match.Groups["time"], LaunchLogTone.Time);
            var head = match.Groups["head"];
            var levelGroup = match.Groups["level"];
            // 前缀配色：线程名用青色，级别单独按 INFO 绿 / WARN 橙 / ERROR 红上色
            Add(spans, head.Index, levelGroup.Index - head.Index, LaunchLogTone.Thread);
            Add(spans, levelGroup.Index, levelGroup.Length, label);
            Add(spans, levelGroup.Index + levelGroup.Length, head.Index + head.Length - levelGroup.Index - levelGroup.Length, LaunchLogTone.Thread);
            Add(spans, match.Groups["source"], LaunchLogTone.Source);
            Add(spans, match.Groups["colon"], LaunchLogTone.Muted);
            var rest = Prefix(text, match.Index + match.Length);
            if (rest < text.Length) Add(spans, rest, text.Length - rest, message);
            lastGameKind = Kind(label);
            return new LaunchLogLine(text, spans.ToArray(), rest, lastGameKind) { Band = Kind(label) };
        }

        match = LauncherLine.Match(text);
        if (match.Success)
        {
            Add(spans, match.Groups["time"], LaunchLogTone.Time);
            var rest = Prefix(text, match.Index + match.Length);
            if (rest < text.Length) Add(spans, rest, text.Length - rest, LaunchLogTone.Launcher);
            return new LaunchLogLine(text, spans.ToArray(), rest, LaunchLogKind.Launcher);
        }

        var notice = Notice(text);
        if (notice is { } noticeTone)
        {
            spans.Add(new LaunchLogSpan(0, text.Length, noticeTone));
            return new LaunchLogLine(text, spans.ToArray(), 0, LaunchLogKind.Launcher);
        }

        if (StackLine.IsMatch(text))
        {
            // 「Caused by:」和异常首行是红字，at / ... more 这些栈脚是淡灰，整块才不会糊成一片红
            var trimmed = text.TrimStart();
            var tone = trimmed.StartsWith("Caused by:", StringComparison.Ordinal) ||
                       trimmed.StartsWith("Suppressed:", StringComparison.Ordinal) ||
                       trimmed.StartsWith("Exception in thread", StringComparison.Ordinal) ||
                       trimmed.Contains("Exception:", StringComparison.Ordinal) ||
                       trimmed.Contains("Error:", StringComparison.Ordinal)
                ? LaunchLogTone.Error
                : LaunchLogTone.Stack;
            spans.Add(new LaunchLogSpan(0, text.Length, tone));
            // 栈脚影响的是底色（算进红色错误块），但不用来抬高级别计数
            return new LaunchLogLine(text, spans.ToArray(), 0, lastGameKind) { Band = LaunchLogKind.Error };
        }

        return new LaunchLogLine(text, spans.ToArray(), 0, lastGameKind);
    }

    private static int Prefix(string text, int end)
    {
        while (end < text.Length && text[end] == ' ') end++;
        return end;
    }

    private static LaunchLogKind Kind(LaunchLogTone label) => label switch
    {
        LaunchLogTone.LevelWarn => LaunchLogKind.Warn,
        LaunchLogTone.LevelError => LaunchLogKind.Error,
        LaunchLogTone.LevelDebug => LaunchLogKind.Debug,
        _ => LaunchLogKind.Info,
    };

    private static (LaunchLogTone Label, LaunchLogTone Message) Level(string level) => level switch
    {
        "WARN" or "WARNING" => (LaunchLogTone.LevelWarn, LaunchLogTone.Warn),
        "ERROR" or "FATAL" or "SEVERE" => (LaunchLogTone.LevelError, LaunchLogTone.Error),
        "DEBUG" or "TRACE" or "FINE" or "FINER" or "FINEST" => (LaunchLogTone.LevelDebug, LaunchLogTone.Debug),
        _ => (LaunchLogTone.LevelInfo, LaunchLogTone.Text),
    };

    /// <summary>启动器与日志窗口自己写的、不带时间的行。</summary>
    private static LaunchLogTone? Notice(string text)
    {
        if (text.StartsWith('［')) return LaunchLogTone.Muted;
        if (text.StartsWith("启动失败", StringComparison.Ordinal)) return LaunchLogTone.LevelError;
        if (text.StartsWith("启动已取消", StringComparison.Ordinal)) return LaunchLogTone.LevelWarn;
        if (text.StartsWith("正在启动 ", StringComparison.Ordinal) ||
            text.StartsWith("Minecraft 启动成功", StringComparison.Ordinal) ||
            text.StartsWith("游戏进程已退出", StringComparison.Ordinal)) return LaunchLogTone.Notice;
        return null;
    }

    private static void Add(List<LaunchLogSpan> spans, Group group, LaunchLogTone tone)
    {
        if (group.Success) Add(spans, group.Index, group.Length, tone);
    }

    private static void Add(List<LaunchLogSpan> spans, int start, int length, LaunchLogTone tone)
    {
        if (length > 0) spans.Add(new LaunchLogSpan(start, length, tone));
    }
}

/// <summary>
/// Minecraft 控制台是 log4j 的 LegacyXMLLayout，原始输出是
/// <c>&lt;log4j:Event ...&gt;</c> 一堆 XML 标签。日志窗口不该把这些标签直接摊给用户看——
/// 这里把它们折回游戏自己写进 latest.log 的那种格式：
/// <c>[12:34:56] [Render thread/INFO]: 消息</c>，栈信息按行原样铺开。
/// </summary>
public sealed class LaunchLogXml
{
    private const string CData = "<![CDATA[";
    private const string CDataEnd = "]]>";

    private bool _inEvent;
    private bool _inMessage;
    private bool _inThrowable;
    private string _level = "INFO";
    private string _thread = "main";
    private string _time = "";
    private readonly StringBuilder _pending = new();

    /// <summary>遇到非游戏输出（启动器自己的行）时清掉半截事件，避免把后面的行吞掉。</summary>
    public void Reset()
    {
        _inEvent = _inMessage = _inThrowable = false;
        _pending.Clear();
    }

    public IReadOnlyList<string> Feed(string raw)
    {
        var output = new List<string>(2);
        var rest = (raw ?? string.Empty).TrimEnd('\r');
        var guard = 0;
        while (rest.Length > 0 && guard++ < 60)
        {
            if (_inThrowable) rest = TakeThrowable(rest, output);
            else if (_inMessage) rest = TakeMessage(rest, output);
            else if (_inEvent) rest = TakeEvent(rest, output);
            else rest = TakePlain(rest, output);
        }

        return output;
    }

    private string TakePlain(string rest, List<string> output)
    {
        var trimmed = rest.TrimStart();
        if (trimmed.Length == 0) return string.Empty;

        var open = trimmed.IndexOf("<log4j:Event", StringComparison.Ordinal);
        if (open < 0)
        {
            // 事件外面出现的收尾碎片（</log4j:Event>、]]> 之类）直接丢掉
            if (trimmed.StartsWith("</log4j:", StringComparison.Ordinal) ||
                trimmed.StartsWith(CDataEnd, StringComparison.Ordinal)) return string.Empty;
            output.Add(rest);
            return string.Empty;
        }

        if (open > 0) output.Add(trimmed[..open]);

        var close = trimmed.IndexOf('>', open);
        if (close < 0) return string.Empty;             // 开标签跨行，等下一行
        var attrs = trimmed[(open + "<log4j:Event".Length)..close];
        _inEvent = true;
        _level = Attr(attrs, "level", "INFO");
        _thread = Attr(attrs, "thread", "main");
        _time = Clock(Attr(attrs, "timestamp", ""));
        return trimmed[(close + 1)..];
    }

    private string TakeEvent(string rest, List<string> output)
    {
        var trimmed = rest.TrimStart();
        if (trimmed.Length == 0) return string.Empty;

        if (trimmed.StartsWith("</log4j:Event", StringComparison.Ordinal))
        {
            _inEvent = false;
            var gt = trimmed.IndexOf('>');
            return gt < 0 ? string.Empty : trimmed[(gt + 1)..];
        }

        var msg = trimmed.IndexOf("<log4j:Message", StringComparison.Ordinal);
        var thr = trimmed.IndexOf("<log4j:Throwable", StringComparison.Ordinal);
        var evt = trimmed.IndexOf("</log4j:Event", StringComparison.Ordinal);

        var pick = int.MaxValue;
        if (msg >= 0) pick = Math.Min(pick, msg);
        if (thr >= 0) pick = Math.Min(pick, thr);
        if (evt >= 0) pick = Math.Min(pick, evt);
        if (pick == int.MaxValue) return string.Empty;   // 只剩空白，忽略

        if (pick == evt)
        {
            _inEvent = false;
            var gt = trimmed.IndexOf('>', evt);
            return gt < 0 ? string.Empty : trimmed[(gt + 1)..];
        }

        var isMessage = pick == msg;
        var gt2 = trimmed.IndexOf('>', pick);
        if (gt2 < 0) return string.Empty;
        var payload = trimmed[(gt2 + 1)..];
        if (payload.StartsWith(CData, StringComparison.Ordinal)) payload = payload[CData.Length..];

        if (isMessage)
        {
            var closeIdx = payload.IndexOf(CDataEnd, StringComparison.Ordinal);
            if (closeIdx < 0)
            {
                _inMessage = true;
                _pending.Append(payload);
                return string.Empty;
            }

            EmitMessage(Unescape(payload[..closeIdx]), output);
            return After(payload[(closeIdx + CDataEnd.Length)..], "</log4j:Message>");
        }

        var thrClose = payload.IndexOf(CDataEnd, StringComparison.Ordinal);
        if (thrClose < 0)
        {
            _inThrowable = true;
            EmitStack(payload, output);
            return string.Empty;
        }

        EmitStack(Unescape(payload[..thrClose]), output);
        return After(payload[(thrClose + CDataEnd.Length)..], "</log4j:Throwable>");
    }

    private string TakeMessage(string rest, List<string> output)
    {
        var closeIdx = rest.IndexOf(CDataEnd, StringComparison.Ordinal);
        if (closeIdx < 0)
        {
            _pending.AppendLine(rest);
            return string.Empty;
        }

        _pending.Append(rest[..closeIdx]);
        _inMessage = false;
        EmitMessage(Unescape(_pending.ToString()), output);
        _pending.Clear();
        return After(rest[(closeIdx + CDataEnd.Length)..], "</log4j:Message>");
    }

    private string TakeThrowable(string rest, List<string> output)
    {
        var closeIdx = rest.IndexOf(CDataEnd, StringComparison.Ordinal);
        if (closeIdx < 0)
        {
            EmitStack(rest, output);
            return string.Empty;
        }

        _inThrowable = false;
        EmitStack(Unescape(rest[..closeIdx]), output);
        return After(rest[(closeIdx + CDataEnd.Length)..], "</log4j:Throwable>");
    }

    private static string After(string rest, string tag)
    {
        var trimmed = rest.TrimStart();
        if (!trimmed.StartsWith(tag, StringComparison.Ordinal)) return rest;
        var after = trimmed[tag.Length..];
        var closes = after.TrimStart();
        if (closes.StartsWith("</log4j:Event", StringComparison.Ordinal))
        {
            var gt = closes.IndexOf('>');
            return gt < 0 ? string.Empty : closes[(gt + 1)..];
        }

        return after;
    }

    private void EmitMessage(string payload, List<string> output)
    {
        if (payload.Length == 0) return;
        var parts = payload.Split('\n');
        output.Add($"[{_time}] [{_thread}/{_level}]: {parts[0].TrimEnd('\r')}");
        for (var index = 1; index < parts.Length; index++)
        {
            var body = parts[index].TrimEnd('\r');
            if (body.Length > 0) output.Add(body);
        }
    }

    private static void EmitStack(string payload, List<string> output)
    {
        foreach (var part in payload.Split('\n'))
        {
            var body = part.TrimEnd('\r');
            if (body.Length > 0) output.Add(body);
        }
    }

    private static string Unescape(string text) => text
        .Replace("&lt;", "<", StringComparison.Ordinal)
        .Replace("&gt;", ">", StringComparison.Ordinal)
        .Replace("&quot;", "\"", StringComparison.Ordinal)
        .Replace("&apos;", "'", StringComparison.Ordinal)
        .Replace("&#10;", "\n", StringComparison.Ordinal)
        .Replace("&amp;", "&", StringComparison.Ordinal);

    private static string Attr(string attrs, string name, string fallback)
    {
        var key = name + "=\"";
        var start = attrs.IndexOf(key, StringComparison.Ordinal);
        if (start < 0) return fallback;
        start += key.Length;
        var end = attrs.IndexOf('"', start);
        return end < 0 ? fallback : attrs[start..end];
    }

    private static string Clock(string timestamp) =>
        long.TryParse(timestamp, out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("HH:mm:ss")
            : DateTime.Now.ToString("HH:mm:ss");
}

/// <summary>
/// 每种语义的颜色。刷子对象始终是同一批，只改颜色：切深浅色主题时屏幕上已有的行也跟着变。
/// 亮色配色沿用 PCL 的那套（时间是灰、线程青、Logger 紫、级别红黄绿），强调色用启动器自己的中性黑。
/// </summary>
public sealed class LaunchLogPalette
{
    private readonly SolidColorBrush[] _brushes;
    private readonly SolidColorBrush _warnBand = new(Colors.Transparent);
    private readonly SolidColorBrush _errorBand = new(Colors.Transparent);

    public LaunchLogPalette()
    {
        _brushes = new SolidColorBrush[Enum.GetValues<LaunchLogTone>().Length];
        for (var index = 0; index < _brushes.Length; index++) _brushes[index] = new SolidColorBrush(Colors.Gray);
    }

    public IBrush this[LaunchLogTone tone] => _brushes[(int)tone];

    public void Apply(bool dark, Color text, Color muted, Color accent)
    {
        Set(LaunchLogTone.Text, text);
        Set(LaunchLogTone.Muted, muted);
        Set(LaunchLogTone.Time, Fade(muted, 0.85));
        Set(LaunchLogTone.Thread, dark ? Color.FromRgb(0x7D, 0xB8, 0xD8) : Color.FromRgb(0x1F, 0x76, 0x99));
        Set(LaunchLogTone.Source, dark ? Color.FromRgb(0xB9, 0xA2, 0xF0) : Color.FromRgb(0x77, 0x4B, 0xC9));
        Set(LaunchLogTone.LevelInfo, dark ? Color.FromRgb(0x6F, 0xCF, 0x8A) : Color.FromRgb(0x1C, 0x8A, 0x4C));
        Set(LaunchLogTone.LevelWarn, dark ? Color.FromRgb(0xF7, 0xD1, 0x5C) : Color.FromRgb(0xB8, 0x86, 0x0B));
        Set(LaunchLogTone.LevelError, dark ? Color.FromRgb(0xFF, 0x6B, 0x63) : Color.FromRgb(0xD1, 0x2F, 0x35));
        Set(LaunchLogTone.LevelDebug, muted);
        Set(LaunchLogTone.Warn, dark ? Color.FromRgb(0xF3, 0xDB, 0x92) : Color.FromRgb(0xA8, 0x76, 0x05));
        Set(LaunchLogTone.Error, dark ? Color.FromRgb(0xFF, 0x9A, 0x93) : Color.FromRgb(0xC0, 0x22, 0x28));
        Set(LaunchLogTone.Debug, muted);
        Set(LaunchLogTone.Stack, dark ? Color.FromRgb(0x9A, 0x8F, 0x8F) : Color.FromRgb(0x76, 0x6E, 0x6E));
        Set(LaunchLogTone.Launcher, accent);
        Set(LaunchLogTone.Notice, accent);
        _warnBand.Color = dark ? Color.FromArgb(0x38, 0xB8, 0x86, 0x0B) : Color.FromArgb(0x1C, 0xB8, 0x86, 0x0B);
        _errorBand.Color = dark ? Color.FromArgb(0x33, 0xD1, 0x2F, 0x35) : Color.FromArgb(0x14, 0xD1, 0x2F, 0x35);
    }

    /// <summary>PCL 那种整行底色：警告行淡黄、错误行淡红，一眼就能扫出问题行。</summary>
    public IBrush? Band(LaunchLogKind kind) => kind switch
    {
        LaunchLogKind.Warn => _warnBand,
        LaunchLogKind.Error => _errorBand,
        _ => null,
    };

    /// <summary>级别标签与「正在启动」这类提示加粗一点，扫一眼就能分级。</summary>
    public static bool Bold(LaunchLogTone tone) =>
        tone is LaunchLogTone.LevelInfo or LaunchLogTone.LevelWarn or LaunchLogTone.LevelError or LaunchLogTone.Notice;

    private void Set(LaunchLogTone tone, Color color)
    {
        var brush = _brushes[(int)tone];
        if (brush.Color != color) brush.Color = color;
    }

    private static Color Fade(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Round(color.A * alpha), color.R, color.G, color.B);
}
