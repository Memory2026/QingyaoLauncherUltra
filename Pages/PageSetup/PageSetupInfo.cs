using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 软件信息：整机与运行时的实采信息（macOS 走 sysctl / sw_vers，其它平台走 Environment）。
/// 整机这一整块收进一张可折叠的「设备信息」卡里，启动器与运行时信息留在下面两张卡。
/// </summary>
public sealed class PageSetupInfo : UserControl, IRefreshablePage
{
    private readonly List<(string Section, string Key, string Value)> _facts = new();
    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly TextBlock _gpu = new() { Classes = { "body" }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _driver = new() { Classes = { "body" }, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _osHost = new() { Spacing = 8 };
    private readonly TextBlock _hint = new() { Classes = { "dim" } };
    private readonly StackPanel _extra = new() { Spacing = 8 };

    public PageSetupInfo()
    {
        Content = Build();
        AttachedToVisualTree += (_, _) => _ = FillAsync();
    }

    private Control Build()
    {
        var totalMem = ModSystemInfo.TotalMemoryBytes;
        var availMem = ModSystemInfo.AvailableMemoryBytes;
        var osVersion = OperatingSystem.IsMacOS()
            ? "macOS " + ModSystemInfo.ProductVersion
            : RuntimeInformation.OSDescription;

        // ---- 设备信息卡里的顶部摘要 ----
        var badge = new Border
        {
            Background = UiKit.Res("QaSurface2Brush", "#F5F5F5"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 3, 7, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = ModLang.T("info.badge"), Classes = { "dim" } },
        };

        var title = new TextBlock
        {
            Text = osVersion,
            FontSize = 24,
            FontWeight = FontWeight.SemiBold,
            Foreground = UiKit.Res("QaTextBrush", "#1B1B1B"),
        };

        var machine = new TextBlock
        {
            Text = $"Qingyao {ModBase.AppVersion} · {Environment.MachineName}",
            Classes = { "body" },
        };

        var cpuLine = new TextBlock
        {
            Text = $"{ModSystemInfo.CpuName} · {RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant()}",
            Classes = { "body" },
        };

        var memLine = new TextBlock
        {
            Text = ModLang.F("info.memLine", ModSystemInfo.FormatGiB(totalMem), ModSystemInfo.FormatMiB(totalMem),
                ModSystemInfo.FormatGiB(availMem)),
            Classes = { "body" },
        };

        var export = UiKit.Buttons(
            UiKit.Button(ModLang.T("info.export"), async () =>
            {
                var path = await PageSetupActions.SaveFile(this, ModLang.T("info.saveTitle"), "qingyao-info.txt", "txt");
                if (string.IsNullOrWhiteSpace(path)) return;
                await File.WriteAllTextAsync(path, BuildText(), new UTF8Encoding(false));
                _hint.Text = ModLang.F("info.exported", path);
            }),
            UiKit.Button(ModLang.T("info.copy"), async () =>
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is null) return;
                await clipboard.SetTextAsync(BuildText());
                _hint.Text = ModLang.T("info.copied");
            }));

        var summaryGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var summaryLeft = new StackPanel
        {
            Spacing = 5,
            Children = { badge, title, machine, cpuLine, memLine },
        };
        var iconHost = new Viewbox
        {
            Width = 62, Height = 62, Opacity = 0.12,
            Child = QaIcon.Make("info", 62, UiKit.Res("QaTextBrush", "#1B1B1B"), 1.1),
        };
        iconHost.HorizontalAlignment = HorizontalAlignment.Right;
        iconHost.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(iconHost, 1);
        summaryGrid.Children.Add(summaryLeft);
        summaryGrid.Children.Add(iconHost);

        var summary = new StackPanel { Spacing = 10, Children = { summaryGrid, export, _hint } };

        // ---- 各分区 ----
        var deviceBody = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                summary,
                Divider(),
                Section("info.sec.os", _osHost),
                Section("info.sec.device",
                    UiKit.Row(ModLang.T("info.k.model"),
                        ModSystemInfo.Model.Length > 0 ? ModSystemInfo.Model : ModLang.T("info.unknown")),
                    UiKit.Row(ModLang.T("info.k.machine"), Environment.MachineName)),
                Section("info.sec.cpu",
                    UiKit.Row(ModLang.T("info.k.cpuModel"), ModSystemInfo.CpuName),
                    UiKit.Row(ModLang.T("info.k.physical"), ModSystemInfo.PhysicalCores.ToString()),
                    UiKit.Row(ModLang.T("info.k.logical"), Environment.ProcessorCount.ToString())),
                Section("info.sec.mem",
                    UiKit.Row(ModLang.T("info.k.totalMem"),
                        ModSystemInfo.FormatGiB(totalMem) + $"（{ModSystemInfo.FormatMiB(totalMem)}）"),
                    UiKit.Row(ModLang.T("info.k.availMem"),
                        ModSystemInfo.FormatGiB(availMem) + $"（{ModSystemInfo.FormatMiB(availMem)}）"),
                    UiKit.Row(ModLang.T("info.k.memUse"), ModSystemInfo.MemoryUsagePercent.ToString("0.0") + "%")),
                Section("info.sec.gpu",
                    UiKit.Row(ModLang.T("info.k.gpu"), _gpu),
                    UiKit.Row(ModLang.T("info.k.driver"), _driver)),
                Section("info.sec.display", _extra),
                Section("info.sec.storage", BuildStorage()),
            },
        };

        var deviceCard = UiKit.Fold(ModLang.T("info.device"), deviceBody, expanded: true);

        var launcherCard = UiKit.Card(ModLang.T("info.launcher"),
            UiKit.Row(ModLang.T("info.k.version"), $"{ModBase.AppVersion}（{ModBase.BuildTag}）"),
            UiKit.Row(ModLang.T("info.k.exe"), Environment.ProcessPath ?? ModLang.T("info.unknown")),
            UiKit.Row(ModLang.T("info.k.dataDir"), ModBase.DataDir),
            UiKit.Row(ModLang.T("info.k.logsDir"), ModBase.LogsDir),
            UiKit.Row(ModLang.T("info.k.config"), ModBase.ConfigPath),
            UiKit.Row(ModLang.T("info.k.runtime"), FormatSpan(ModSystemInfo.ProcessUptime)),
            UiKit.Row(ModLang.T("info.k.procMem"), ModSystemInfo.FormatMiB(ModSystemInfo.ProcessMemoryBytes)));
        var runtimeCard = UiKit.Card(ModLang.T("info.runtimeSection"),
            UiKit.Row(ModLang.T("info.k.dotnet"), Environment.Version.ToString()),
            UiKit.Row(ModLang.T("info.k.clr"), Environment.Version.ToString()),
            UiKit.Row(ModLang.T("info.k.procArch"), RuntimeInformation.ProcessArchitecture.ToString()),
            UiKit.Row(ModLang.T("info.k.arch"), RuntimeInformation.OSArchitecture.ToString()),
            UiKit.Row(ModLang.T("info.k.codePage"), Encoding.Default.WebName.ToUpperInvariant()));

        return UiKit.Page(deviceCard, launcherCard, runtimeCard);
    }

    private static Control Divider() => new Border
    {
        Height = 1,
        Background = UiKit.Res("QaLineBrush", "#E6E6E6"),
        Margin = new Thickness(0, 2, 0, 0),
    };

    /// <summary>卡内分区：一行小标题 + 若干「标签 / 值」行。</summary>
    private static Control Section(string titleKey, params Control[] rows)
    {
        var stack = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    Text = ModLang.T(titleKey),
                    Classes = { "h2" },
                    FontSize = 13.5,
                    FontWeight = FontWeight.SemiBold,
                },
            },
        };
        foreach (var row in rows) stack.Children.Add(row);
        return stack;
    }

    private static Control Section(string titleKey, Control content) => Section(titleKey, new[] { content });

    private Control BuildStorage()
    {
        var dataDir = ModSystemInfo.Disk(ModBase.DataDir);
        var gameDir = ModSystemInfo.Disk(_cfg.GameRoot);
        return Section("info.sec.storage",
            UiKit.Row(ModLang.T("info.k.dataDir"), Scripts(dataDir) + "　" + ModBase.DataDir),
            UiKit.Row(ModLang.T("info.k.gameDir"), Scripts(gameDir) + "　" + _cfg.GameRoot),
            UiKit.Row(ModLang.T("info.k.logsSize"), PageSetupActions.Human(DirSize(ModBase.LogsDir))));

        static string Scripts((long Free, long Total) pair) => pair.Total == 0
            ? ModLang.T("info.unknown")
            : $"{PageSetupActions.Human(pair.Free)} {ModLang.T("info.avail")} / {PageSetupActions.Human(pair.Total)}";
    }

    private static long DirSize(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return 0;
            return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch
        {
            return 0;
        }
    }

    private static string FormatSpan(TimeSpan span) =>
        span <= TimeSpan.Zero ? ModLang.T("info.unknown") : $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}";

    private async System.Threading.Tasks.Task FillAsync()
    {
        if (_osHost.Children.Count > 0) return;

        void Add(string key, string value)
        {
            _osHost.Children.Add(UiKit.Row(key, value));
            _facts.Add((ModLang.T("info.sec.os"), key, value));
        }

        Add(ModLang.T("info.k.os"),
            OperatingSystem.IsMacOS() ? "macOS " + ModSystemInfo.ProductVersion : RuntimeInformation.OSDescription);
        Add(ModLang.T("info.k.osVersion"), ModSystemInfo.ProductVersion);
        if (OperatingSystem.IsMacOS()) Add(ModLang.T("info.k.osBuild"), ModSystemInfo.BuildVersion);
        Add(ModLang.T("info.k.kernel"), (OperatingSystem.IsMacOS() ? "Darwin " : "") + ModSystemInfo.KernelRelease);
        Add(ModLang.T("info.k.arch"), RuntimeInformation.OSArchitecture.ToString());
        Add(ModLang.T("info.k.is64"), Environment.Is64BitOperatingSystem ? ModLang.T("info.yes") : ModLang.T("info.no"));
        Add(ModLang.T("info.k.machine"), Environment.MachineName);
        Add(ModLang.T("info.k.uptime"), ModSystemInfo.SystemUptimeText);
        Add(ModLang.T("info.k.culture"), System.Globalization.CultureInfo.CurrentCulture.Name);
        Add(ModLang.T("info.k.uiLang"), UiLangName());
        Add(ModLang.T("info.k.tz"), TzName());

        // 显示：Avalonia 的屏幕信息最准
        if (TopLevel.GetTopLevel(this)?.Screens.Primary is { } screen)
        {
            var scaling = screen.Scaling;
            _extra.Children.Add(UiKit.Row(ModLang.T("info.k.resolution"),
                $"{screen.Bounds.Width} × {screen.Bounds.Height}（DIP）"));
            _extra.Children.Add(UiKit.Row(ModLang.T("info.k.scaling"), $"{scaling * 100:0}%"));
            _extra.Children.Add(UiKit.Row(ModLang.T("info.k.workArea"),
                $"{screen.WorkingArea.Width:0} × {screen.WorkingArea.Height:0}"));
        }

        _extra.Children.Add(UiKit.Row(ModLang.T("info.k.monitors"),
            (TopLevel.GetTopLevel(this)?.Screens.All.Count ?? 1).ToString()));

        var (gpu, driver, display, resolution) = await ModSystemInfo.QueryGpuAsync();
        _gpu.Text = gpu;
        _driver.Text = driver;
        if (display.Length > 0) _extra.Children.Add(UiKit.Row(ModLang.T("info.k.displayProto"), display));
        if (resolution.Length > 0) _extra.Children.Add(UiKit.Row(ModLang.T("info.k.mainDisplay"), resolution));

        _facts.Add((ModLang.T("info.sec.gpu"), ModLang.T("info.k.gpu"), gpu));
        _facts.Add((ModLang.T("info.sec.gpu"), ModLang.T("info.k.driver"), driver));
        _facts.Add((ModLang.T("info.launcher"), ModLang.T("info.k.version"), ModBase.AppVersion));
        _facts.Add((ModLang.T("info.launcher"), ModLang.T("info.k.dataDir"), ModBase.DataDir));
        _facts.Add((ModLang.T("info.launcher"), ModLang.T("info.k.logsDir"), ModBase.LogsDir));
    }

    private string BuildText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Qingyao · " + ModLang.T("info.device"));
        sb.AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine();
        string? section = null;
        foreach (var (sec, key, value) in _facts)
        {
            if (sec != section)
            {
                sb.AppendLine("【" + sec + "】");
                section = sec;
            }

            sb.AppendLine("  " + key + "：" + value);
        }

        sb.AppendLine("【" + ModLang.T("info.runtimeSection") + "】");
        sb.AppendLine("  .NET：" + Environment.Version);
        sb.AppendLine("  " + ModLang.T("info.k.procArch") + "：" + RuntimeInformation.ProcessArchitecture);
        return sb.ToString();
    }

    public void OnShown()
    {
    }

    /// <summary>界面语言显示名：跟着词条走，英文界面不再冒出「中文（中国大陆）」。</summary>
    private static string UiLangName()
    {
        var name = System.Globalization.CultureInfo.CurrentUICulture.DisplayName;
        return ModLang.Code switch
        {
            ModLang.En => "English (United States)",
            ModLang.ZhHant => "中文（繁體）",
            _ => name.Length > 0 ? name : "中文（简体）",
        };
    }

    /// <summary>时区：英文界面用 IANA 名 + UTC 偏移，避免把系统本地化的中文名直接摆出来。</summary>
    private static string TzName()
    {
        var span = TimeZoneInfo.Local.BaseUtcOffset;
        var sign = span < TimeSpan.Zero ? "-" : "+";
        var offset = $"UTC{sign}{Math.Abs(span.Hours):00}:{Math.Abs(span.Minutes):00}";
        if (ModLang.Code == ModLang.ZhHans) return TimeZoneInfo.Local.DisplayName;
        return offset + " (" + TimeZoneInfo.Local.Id.Replace("_", " ") + ")";
    }
}
