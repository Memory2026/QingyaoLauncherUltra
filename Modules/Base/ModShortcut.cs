using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Qingyao;

/// <summary>
/// 桌面上放一个「双击就能开启动器」的入口。
/// macOS 必须做成 .app：以前生成的 .command 一双击就会拉起「终端」黑窗，
/// 而 .app 由 Finder 直接 exec，不带任何终端。
/// </summary>
public static class ModShortcut
{
    private const string MacAppName = "青瑶启动器.app";

    /// <summary>建快捷方式，返回给用户看的说明（失败时返回失败原因）。</summary>
    public static string Create()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var dir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                var path = Path.Combine(dir, "Qingyao 启动器.bat");
                File.WriteAllText(path, "@echo off\r\nstart \"\" \"" + (Environment.ProcessPath ?? "") + "\"\r\n");
                return "已在桌面创建快捷方式：" + path;
            }

            // 注意：ModBase.HomeDir 是启动器自己的数据目录（~/minecraft），不是系统主目录，
            // 桌面必须走系统给的 Desktop 路径。
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrWhiteSpace(desktop) || !Directory.Exists(desktop))
                desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop");

            if (OperatingSystem.IsMacOS()) return CreateMacLink(desktop);

            // Linux：.desktop 入口，双击同样不会开终端
            var exec = Environment.ProcessPath ?? "";
            var entry = Path.Combine(desktop, "qingyao.desktop");
            File.WriteAllText(entry,
                "[Desktop Entry]\nType=Application\nName=Qingyao\nExec=\"" + exec + "\"\nTerminal=false\n");
            return "已在桌面创建启动项：" + entry;
        }
        catch (Exception ex)
        {
            return "创建快捷方式失败：" + ex.Message;
        }
    }

    /// <summary>桌面上放一个指向真 .app 的符号链接：零拷贝，双击由 LaunchServices 拉起真 app。</summary>
    private static string CreateMacLink(string desktop)
    {
        var bundle = FindBundle();
        if (bundle is null)
            return "没找到 Qingyao.app。把打包出来的 Qingyao.app 拖到「应用程序」或桌面，双击它启动即可（不会开终端）。";

        var link = Path.Combine(desktop, "青瑶.app");
        try
        {
            if (Directory.Exists(link) || File.Exists(link))
            {
                var info = new FileInfo(link);
                if (info.LinkTarget is not null) info.Delete();
                else Directory.Delete(link, true);
            }
        }
        catch { /* 删不掉就让它被覆盖 */ }

        File.CreateSymbolicLink(link, bundle);

        // 清掉以前生成的 .command，它就是开终端的元凶
        try
        {
            var oldCmd = Path.Combine(desktop, "Qingyao 启动器.command");
            if (File.Exists(oldCmd)) File.Delete(oldCmd);
        }
        catch { /* 删不掉就算了 */ }

        return "已在桌面创建「青瑶.app」快捷入口（指向 " + bundle + "），双击打开，不会弹终端。";
    }

    /// <summary>找当前进程所在的 .app 包；纯命令行运行时退到同目录的 Qingyao.app。</summary>
    private static string? FindBundle()
    {
        var proc = Environment.ProcessPath ?? "";
        const string key = "/Contents/MacOS/";
        var idx = proc.IndexOf(key, StringComparison.Ordinal);
        if (idx > 0 && Directory.Exists(proc[..idx]) && proc[..idx].EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            return proc[..idx];

        var dir = Path.GetDirectoryName(proc) ?? "";
        var sibling = Path.Combine(dir, "Qingyao.app");
        if (Directory.Exists(sibling)) return sibling;

        // 再往上找一层：dist/Qingyao.app 这种
        var parent = Path.GetDirectoryName(dir) ?? "";
        var up = Path.Combine(parent, "Qingyao.app");
        return Directory.Exists(up) ? up : null;
    }
}
