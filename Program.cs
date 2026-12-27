using System;
using System.Globalization;
using System.IO;
using Avalonia;

namespace Qingyao;

internal static class Program
{
    /// <summary>启动时直接喂给启动器的整合包路径（命令行参数 / 把文件拖到程序图标上）。</summary>
    public static string? StartupPackPath { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // 界面是中文产品：即便系统 LANG 是英文，日期 / 数字也按简体中文显示
        var culture = new CultureInfo("zh-CN");
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;

        if (args.Length > 0 && args[0].StartsWith("--", StringComparison.Ordinal))
            return Qingyao.ModCli.Run(args);

        if (args.Length > 0 && (File.Exists(args[0]) || Directory.Exists(args[0])))
            StartupPackPath = args[0];

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
