using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 启动：启动选项 / 游戏内存 / 高级启动选项三张卡。
/// 这里写下去的键在下次启动时生效（窗口标题、-Xms、JVM 参数、游戏参数、启动前命令、IP 协议、进程优先级、启动器可见性）。
/// </summary>
public sealed class PageSetupLaunch : UserControl, IRefreshablePage
{
    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly ProgressBar _memoryBar = new() { Height = 6 };
    private readonly TextBlock _memoryText = new() { Classes = { "dim" } };
    private readonly TextBlock _xmxLabel = new() { Classes = { "body" }, Width = 132 };
    private readonly TextBlock _xmsLabel = new() { Classes = { "body" }, Width = 132 };

    private static string[] IsolationLabels => new[]
    {
        ModLang.T("launch.iso.none"), ModLang.T("launch.iso.all"), ModLang.T("launch.iso.mods"),
    };
    private static string[] VisibilityLabels => new[]
    {
        ModLang.T("launch.vis.keep"), ModLang.T("launch.vis.min"), ModLang.T("launch.vis.hide"),
    };
    private static string[] PriorityLabels => new[]
    {
        ModLang.T("launch.prio.low"), ModLang.T("launch.prio.normal"), ModLang.T("launch.prio.high"),
    };
    private static string[] WindowSizeLabels => new[]
    {
        ModLang.T("launch.win.default"), ModLang.T("launch.win.fullscreen"), ModLang.T("launch.win.maximized"),
    };
    private static string[] IpLabels => new[]
    {
        ModLang.T("launch.ip.java"), ModLang.T("launch.ip.ipv4"), ModLang.T("launch.ip.ipv6"),
    };

    public PageSetupLaunch()
    {
        Content = Build();
        RefreshMemory();
    }

    private long TotalMb => ModSystemInfo.TotalMemoryBytes / 1024 / 1024;
    private long AvailableMb => ModSystemInfo.AvailableMemoryBytes / 1024 / 1024;

    private Control Build()
    {
        var memoryMode = _cfg.Text("custom", "launch", "memory_mode") == "auto" ? 0 : 1;
        var xmx = _cfg.MemoryMb;

        var memoryCard = new Border { Classes = { "card" }, Padding = new Thickness(16, 14, 16, 15) };
        var memoryStack = new StackPanel { Spacing = 10 };

        memoryStack.Children.Add(new TextBlock { Text = ModLang.T("launch.memory.title"), Classes = { "h2" } });
        memoryStack.Children.Add(UiKit.Segmented(ModLang.T("launch.memory.mode"), new[] { ModLang.T("launch.memory.auto"), ModLang.T("launch.memory.custom") }, memoryMode, index =>
        {
            _cfg.SetText(index == 0 ? "auto" : "custom", "launch", "memory_mode");
            if (index == 0)
            {
                var auto = (int)Math.Clamp(TotalMb / 2, 1024, 8192);
                _cfg.MemoryMb = auto;
                RefreshMemory();
            }

            _cfg.Save();
        }));

        var xmxSlider = new Slider
        {
            Minimum = 512,
            Maximum = Math.Max(4096, TotalMb),
            Value = Math.Clamp(xmx, 512, Math.Max(4096, TotalMb)),
            TickFrequency = 256,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        xmxSlider.ValueChanged += (_, e) =>
        {
            _cfg.MemoryMb = (int)e.NewValue;
            _xmxLabel.Text = $"{(int)e.NewValue} MB";
            _cfg.Save();
            RefreshMemory();
        };
        _xmxLabel.Text = $"{xmx} MB";
        var xmxRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_xmxLabel, 1);
        _xmxLabel.Margin = new Thickness(12, 0, 0, 0);
        xmxRow.Children.Add(xmxSlider);
        xmxRow.Children.Add(_xmxLabel);
        memoryStack.Children.Add(UiKit.Row(ModLang.T("launch.memory.xmx"), xmxRow));

        var xms = _cfg.Number(0, "launch", "initial_memory_mb");
        var xmsSlider = new Slider
        {
            Minimum = 512,
            Maximum = Math.Max(4096, TotalMb),
            Value = Math.Clamp(xms == 0 ? 512 : xms, 512, Math.Max(4096, TotalMb)),
            TickFrequency = 256,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        xmsSlider.ValueChanged += (_, e) =>
        {
            _cfg.SetNumber((int)e.NewValue, "launch", "initial_memory_mb");
            _xmsLabel.Text = xms == 0 ? ModLang.T("launch.memory.follow") : $"{(int)e.NewValue} MB";
            _cfg.Save();
        };
        _xmsLabel.Text = xms == 0 ? ModLang.T("launch.memory.follow") : $"{xms} MB";
        var xmsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_xmsLabel, 1);
        _xmsLabel.Margin = new Thickness(12, 0, 0, 0);
        xmsRow.Children.Add(xmsSlider);
        xmsRow.Children.Add(_xmsLabel);
        memoryStack.Children.Add(UiKit.Row(ModLang.T("launch.memory.xms"), xmsRow));

        memoryStack.Children.Add(new Border
        {
            Background = UiKit.Res("QaSurface2Brush", "#F5F5F5"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel { Spacing = 7, Children = { _memoryBar, _memoryText } },
        });
        memoryStack.Children.Add(UiKit.Note(ModLang.T("launch.memory.note")));
        memoryCard.Child = memoryStack;

        var basicCard = UiKit.Card(ModLang.T("launch.basic.title"),
            UiKit.Pick(ModLang.T("launch.isolation"), IsolationLabels, IsolationIndex(), index =>
            {
                _cfg.SetText(index switch { 1 => "all", 2 => "mods", _ => "none" }, "launch", "instance_isolation");
                _cfg.Save();
            }, 300),
            UiKit.Field(ModLang.T("launch.windowTitle"), _cfg.Text("", "launch", "window_title"), ModLang.T("launch.windowTitleHint"),
                text => { _cfg.SetText(text, "launch", "window_title"); _cfg.Save(); }),
            UiKit.Field(ModLang.T("launch.customInfo"), _cfg.Text("", "launch", "custom_info"), ModLang.T("launch.customInfoHint"),
                text => { _cfg.SetText(text, "launch", "custom_info"); _cfg.Save(); }),
            UiKit.Pick(ModLang.T("launch.visibility"), VisibilityLabels, Choice("keep", "launch", "launcher_visibility"), index =>
            {
                _cfg.SetText(index switch { 1 => "minimize", 2 => "hide", _ => "keep" }, "launch", "launcher_visibility");
                _cfg.Save();
            }),
            UiKit.Toggle(ModLang.T("launch.showLog"), _cfg.Flag(true, "launch", "show_log"),
                value => { _cfg.SetFlag(value, "launch", "show_log"); _cfg.Save(); },
                ModLang.T("launch.showLogNote")),
            UiKit.Pick(ModLang.T("launch.priority"), PriorityLabels, PriorityIndex(),
                index =>
                {
                    _cfg.SetText(index switch { 0 => "low", 2 => "high", _ => "normal" }, "launch", "priority");
                    _cfg.Save();
                }),
            UiKit.Pick(ModLang.T("launch.windowSize"), WindowSizeLabels, _cfg.Number(0, "launch", "window_size"), index =>
            {
                _cfg.SetNumber(index, "launch", "window_size");
                _cfg.Save();
            }),
            UiKit.Row(ModLang.T("launch.auth"), ModLang.T("launch.authValue")),
            UiKit.Pick(ModLang.T("launch.ip"), IpLabels, Choice("java", "launch", "ip_preference"), index =>
            {
                _cfg.SetText(index switch { 1 => "ipv4", 2 => "ipv6", _ => "java" }, "launch", "ip_preference");
                _cfg.Save();
            }),
            UiKit.Note(ModLang.T("launch.basic.note")));

        var advanced = UiKit.Fold(ModLang.T("launch.adv.title"), new StackPanel
        {
            Spacing = 10,
            Children =
            {
                UiKit.Multiline(ModLang.T("launch.jvm"), _cfg.JvmArguments, ModLang.T("launch.jvmHint"),
                    text => { _cfg.JvmArguments = text; _cfg.Save(); }),
                UiKit.Field(ModLang.T("launch.gameArgs"), _cfg.Text("", "launch", "game_arguments"), ModLang.T("launch.gameArgsHint"),
                    text => { _cfg.SetText(text, "launch", "game_arguments"); _cfg.Save(); }),
                UiKit.Field(ModLang.T("launch.preCmd"), _cfg.Text("", "launch", "pre_command"), ModLang.T("launch.preCmdHint"),
                    text => { _cfg.SetText(text, "launch", "pre_command"); _cfg.Save(); }),
                UiKit.Toggle(ModLang.T("launch.useJavaExe"), _cfg.Flag(false, "launch", "use_java_exe"),
                    value => { _cfg.SetFlag(value, "launch", "use_java_exe"); _cfg.Save(); },
                    ModLang.T("launch.useJavaExeNote")),
                UiKit.Toggle(ModLang.T("launch.lockMem"), _cfg.Flag(false, "launch", "lock_memory"),
                    value => { _cfg.SetFlag(value, "launch", "lock_memory"); _cfg.Save(); },
                    ModLang.T("launch.lockMemNote")),
                UiKit.Toggle(ModLang.T("launch.noWrapper"), _cfg.Flag(false, "launch", "disable_launch_wrapper"),
                    value => { _cfg.SetFlag(value, "launch", "disable_launch_wrapper"); _cfg.Save(); }),
                UiKit.Toggle(ModLang.T("launch.noLegacy"), _cfg.Flag(false, "launch", "disable_legacy_fix"),
                    value => { _cfg.SetFlag(value, "launch", "disable_legacy_fix"); _cfg.Save(); }),
                UiKit.Toggle(ModLang.T("launch.noLwjgl"), _cfg.Flag(false, "launch", "disable_lwjgl_agent"),
                    value => { _cfg.SetFlag(value, "launch", "disable_lwjgl_agent"); _cfg.Save(); }),
                UiKit.Toggle(ModLang.T("launch.noCrash"), _cfg.Flag(false, "launch", "disable_crash_analysis"),
                    value => { _cfg.SetFlag(value, "launch", "disable_crash_analysis"); _cfg.Save(); },
                    ModLang.T("launch.noCrashNote")),
                UiKit.Hint(ModLang.T("launch.adv.note")),
                UiKit.Buttons(
                    UiKit.Button(ModLang.T("launch.redetect"), RefreshMemory),
                    UiKit.Button(ModLang.T("launch.openData"), () => PageSetupActions.OpenPath(ModBase.DataDir))),
            },
        });

        return UiKit.Page(basicCard, memoryCard, advanced);
    }

    private int PriorityIndex() => _cfg.Text("normal", "launch", "priority") switch
    {
        "low" => 0,
        "high" => 2,
        _ => 1,
    };

    private int IsolationIndex() => _cfg.Text("all", "launch", "instance_isolation") switch
    {
        "none" => 0,
        "mods" => 2,
        _ => 1,
    };

    private int Choice(string fallback, string group, string key)
    {
        var value = _cfg.Text(fallback, group, key);
        return value switch
        {
            "minimize" or "ipv4" => 1,
            "hide" or "ipv6" => 2,
            _ => 0,
        };
    }

    private void RefreshMemory()
    {
        var total = TotalMb;
        var available = AvailableMb;
        var used = Math.Max(0, total - available);
        _memoryBar.Maximum = Math.Max(1, total);
        _memoryBar.Value = Math.Min(used, total);
        _memoryText.Text = ModLang.F("launch.memory.usage", (used / 1024.0).ToString("0.0"),
            (total / 1024.0).ToString("0.0"), _cfg.MemoryMb.ToString(), available.ToString());
    }

    public void OnShown() => RefreshMemory();
}
