using System;
using System.IO;

namespace Qingyao.Core;

/// <summary>
/// 与 Python 版一致的目录口径（Qingyao UI19 迁移到 Avalonia 后仍读写同一份用户数据）：
/// macOS 用 ~/Library/Application Support/qingyao，Windows 用 %APPDATA%\qingyao，
/// 其它平台用 $XDG_CONFIG_HOME 或 ~/.config。
/// </summary>
public static class AppPaths
{
    public const string AppName = "Qingyao";
    public const string AppNameCn = "青瑶";
    public const string AppVersion = "20.0";
    public const string BuildTag = "Avalonia 迁移版";

    public static string DataDir
    {
        get
        {
            string root;
            if (OperatingSystem.IsWindows())
            {
                root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }
            else if (OperatingSystem.IsMacOS())
            {
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support");
            }
            else
            {
                root = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                       ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            }

            return Path.Combine(root, "qingyao");
        }
    }

    public static string ConfigPath => Path.Combine(DataDir, "config.json");

    public static string LogsDir => Path.Combine(DataDir, "logs");

    /// <summary>没有任何配置时的默认游戏根目录（与 Python 版默认一致：数据目录下的 minecraft）。</summary>
    public static string DefaultGameRoot => Path.Combine(DataDir, "minecraft");

    public static void EnsureDirs()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogsDir);
    }
}
