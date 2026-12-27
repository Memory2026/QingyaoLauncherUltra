using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;

namespace Qingyao;

/// <summary>
/// 「启动器文件夹」按 PCL 的口径放在用户主目录，游戏文件直接铺在里面：
///   Windows → %USERPROFILE%\.minecraft
///   macOS   → ~/minecraft
/// 同名文件夹已经被别的启动器占用（里面有东西但没有我们的标记文件）时，
/// 最外层名字退到 ~/QingyaoLauncher。
/// 启动器自己的 config.json / logs / cache 放在这个文件夹的 .qingyao 子目录里，
/// 这样整个家可以整体拷走，不会把配置混进游戏根目录。
/// </summary>
public static class ModBase
{
    public const string AppName = "Qingyao";
    public const string AppNameCn = "青瑶";
    public const string AppVersion = "20.0";
    /// <summary>构建标记：跟着界面语言走（英文界面不再显示「Avalonia 迁移版」）。</summary>
    public static string BuildTag => ModLang.T("Avalonia 迁移版");

    /// <summary>我们在自己的文件夹里留的标记：有它就说明这个目录是本启动器的家。</summary>
    public const string HomeMarker = ".qingyao-home";

    private static string? _home;

    /// <summary>最外层文件夹（PCL 说的“启动器文件夹 / Minecraft 文件夹”）。</summary>
    public static string HomeDir => _home ??= ResolveHome();

    /// <summary>启动器自己的数据（配置、日志、缓存）。</summary>
    public static string DataDir => Path.Combine(HomeDir, ".qingyao");

    public static string ConfigPath => Path.Combine(DataDir, "config.json");

    public static string LogsDir => Path.Combine(DataDir, "logs");

    /// <summary>没有单独指定游戏目录时，游戏就在启动器文件夹里（PCL 同款）。</summary>
    public static string DefaultGameRoot => HomeDir;

    private static string ResolveHome()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // Windows 用 .minecraft，macOS 用 minecraft（不带点，Finder 里默认可见）
        var primary = Path.Combine(user, OperatingSystem.IsMacOS() ? "minecraft" : ".minecraft");
        if (IsFreeForUs(primary)) return primary;

        // 被别的启动器占用了：最外层换成 QingyaoLauncher
        return Path.Combine(user, "QingyaoLauncher");
    }

    /// <summary>目录不存在、是空的、或者带我们的标记 —— 都可以当成自己的家。</summary>
    private static bool IsFreeForUs(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return true;
            if (File.Exists(Path.Combine(dir, HomeMarker))) return true;
            return !Directory.EnumerateFileSystemEntries(dir).Any();
        }
        catch
        {
            return false;
        }
    }

    public static void EnsureDirs()
    {
        Directory.CreateDirectory(HomeDir);
        var marker = Path.Combine(HomeDir, HomeMarker);
        if (!File.Exists(marker))
        {
            try { File.WriteAllText(marker, $"Qingyao {AppVersion}\n{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n"); }
            catch { }
        }

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogsDir);
        MigrateLegacy();
    }

    // ---- 从旧口径（~/Library/Application Support/qingyao + ~/Qingyao/游戏版本）搬过来 ----

    private static bool _migrated;

    private static void MigrateLegacy()
    {
        if (_migrated) return;
        _migrated = true;

        try
        {
            var legacy = LegacyDataDir();
            var oldCfg = Path.Combine(legacy, "config.json");
            if (!File.Exists(ConfigPath) && File.Exists(oldCfg))
                File.Copy(oldCfg, ConfigPath, true);

            var oldLogs = Path.Combine(legacy, "logs");
            if (Directory.Exists(oldLogs) && Directory.Exists(LogsDir) && !Directory.EnumerateFiles(LogsDir).Any())
            {
                foreach (var file in Directory.GetFiles(oldLogs))
                {
                    try { File.Copy(file, Path.Combine(LogsDir, Path.GetFileName(file)), true); } catch { }
                }
            }
        }
        catch
        {
            // 迁移失败不影响启动，旧数据原样留着
        }

        try { MigrateGameRoot(); } catch { }
    }

    private static string LegacyDataDir()
    {
        string root;
        if (OperatingSystem.IsWindows())
            root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        else if (OperatingSystem.IsMacOS())
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support");
        else
            root = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                   ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

        return Path.Combine(root, "qingyao");
    }

    /// <summary>
    /// 旧版本把游戏放在 install_game_dir（例如 ~/Qingyao/游戏版本），
    /// 现在游戏根就是启动器文件夹：把旧目录里的东西搬进来，并把配置里的绝对路径一起改写。
    /// </summary>
    private static void MigrateGameRoot()
    {
        if (!File.Exists(ConfigPath)) return;

        JsonObject? node;
        try { node = JsonNode.Parse(File.ReadAllText(ConfigPath, Encoding.UTF8)) as JsonObject; }
        catch { return; }
        if (node is null) return;

        var old = node["download"]?["install_game_dir"]?.ToString()?.Trim() ?? "";
        var home = HomeDir;
        if (old.Length == 0) return;

        string oldFull, homeFull;
        try
        {
            oldFull = Path.GetFullPath(old);
            homeFull = Path.GetFullPath(home);
        }
        catch
        {
            return;
        }
        if (string.Equals(oldFull, homeFull, StringComparison.Ordinal)) return;

        if (Directory.Exists(oldFull)) MoveInto(oldFull, homeFull);

        node["download"]!["install_game_dir"] = homeFull;

        // version_profiles 的键是「游戏根/versions/<id>」，跟着换前缀
        if (node["version_profiles"] is JsonObject profiles)
        {
            var renamed = new JsonObject();
            foreach (var pair in profiles.ToList())
            {
                var key = pair.Key;
                if (key.StartsWith(oldFull, StringComparison.Ordinal))
                    key = homeFull + key[oldFull.Length..];
                renamed[key] = pair.Value?.DeepClone();
            }
            node["version_profiles"] = renamed;
        }

        if (node["instances"] is JsonArray instances)
        {
            foreach (var item in instances)
            {
                if (item is not JsonObject inst) continue;
                var dir = inst["game_directory"]?.ToString()?.Trim();
                if (string.IsNullOrEmpty(dir)) continue;
                if (dir!.StartsWith(oldFull, StringComparison.Ordinal))
                    inst["game_directory"] = homeFull + dir[oldFull.Length..];
            }
        }

        SaveJson(node);
    }

    private static void SaveJson(JsonObject node)
    {
        var options = new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        var tmp = ConfigPath + ".tmp";
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(tmp, node.ToJsonString(options), new UTF8Encoding(false));
        File.Move(tmp, ConfigPath, overwrite: true);
    }

    /// <summary>把 from 里的东西并进 to（同盘是 rename，秒完成），已经存在的同名项保留原样。</summary>
    private static void MoveInto(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var entry in Directory.EnumerateFileSystemEntries(from).ToList())
        {
            var name = Path.GetFileName(entry);
            var dst = Path.Combine(to, name);
            try
            {
                if (Directory.Exists(entry))
                {
                    if (Directory.Exists(dst)) MoveInto(entry, dst);
                    else Directory.Move(entry, dst);
                }
                else if (!File.Exists(dst))
                {
                    File.Move(entry, dst);
                }
            }
            catch
            {
                // 单项失败就留在原处，下次启动再试
            }
        }

        try
        {
            if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
        }
        catch { }
    }
}
