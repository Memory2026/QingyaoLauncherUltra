using System;
using System.IO;
using System.Linq;

namespace Qingyao;

/// <summary>
/// PCL 的「版本隔离」：每个版本的游戏目录就是 <c>versions/&lt;版本&gt;</c>，
/// mods / config / saves / resourcepacks / shaderpacks / options.txt 都在这一个版本自己的目录里。
/// libraries、assets、versions/&lt;版本&gt;.json 这些公共文件仍然留在启动器文件夹。
/// </summary>
public static class ModInstance
{
    /// <summary>跟着实例走的内容目录（版本目录里没有就现建）。</summary>
    public static readonly string[] GameFolders =
    {
        "mods", "config", "resourcepacks", "shaderpacks", "datapacks",
        "scripts", "defaultconfigs", "saves", "schematics", "logs",
    };

    /// <summary>跟着实例走的内容文件。</summary>
    public static readonly string[] GameFiles =
    {
        "options.txt", "servers.dat", "servers.dat_old", "usernamecache.json", "realms_persistence.json",
    };

    /// <summary>版本的游戏目录；版本号为空时退回启动器文件夹。</summary>
    public static string Dir(string gameRoot, string? versionId)
        => string.IsNullOrWhiteSpace(versionId) ? gameRoot : Path.Combine(gameRoot, "versions", versionId.Trim());

    public static string Current(ModConfig config) => Dir(config.GameRoot, config.SelectedVersion);

    public static string DirOf(ModConfig config, string? versionId)
        => string.IsNullOrWhiteSpace(versionId) ? config.GameRoot : Dir(config.GameRoot, versionId);

    /// <summary>
    /// 第一次对一个版本启用隔离时，把启动器文件夹里原来的 mods / config / 资源包 / 存档
    /// 复制一份进版本目录，否则升级完进游戏会发现模组和存档「都没了」。
    /// 靠版本目录里的 .qingyao-isolated 标记保证只搬一次。
    /// </summary>
    public static void EnsureSeeded(ModConfig config, string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return;

        var root = config.GameRoot;
        var dir = Dir(root, versionId);
        try
        {
            Directory.CreateDirectory(dir);
            var marker = Path.Combine(dir, ".qingyao-isolated");
            if (File.Exists(marker)) return;

            foreach (var folder in GameFolders)
            {
                // logs 是游戏自己写的，不用搬
                if (folder == "logs") continue;
                var src = Path.Combine(root, folder);
                var dst = Path.Combine(dir, folder);
                // 目标目录不存在，或者存在但是空的（以前建过空目录），都算还没播过
                if (Directory.Exists(src) && HasAny(src) && (!Directory.Exists(dst) || !HasAny(dst))) CopyDir(src, dst);
            }

            foreach (var file in GameFiles)
            {
                var src = Path.Combine(root, file);
                var dst = Path.Combine(dir, file);
                if (File.Exists(src) && !File.Exists(dst))
                {
                    try { File.Copy(src, dst, false); } catch { }
                }
            }

            File.WriteAllText(marker,
                $"Qingyao {ModBase.AppVersion} 版本隔离\n{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n");
        }
        catch
        {
            // 复制失败不影响启动，游戏会在版本目录里新建自己的内容
        }
    }

    /// <summary>选中某个版本时就把它的目录建好并播种（不必等到启动游戏）。</summary>
    public static void EnsureCurrent(ModConfig config)
    {
        try { EnsureSeeded(config, config.SelectedVersion); } catch { }
    }

    /// <summary>
    /// 实例真正的 Minecraft 版本号：Fabric/Forge 实例的 json 只有 inheritsFrom，
    /// 顺着链走到最后一层才是 26.4 / 1.21.11 这种版本号（下载页筛文件要用）。
    /// </summary>
    public static string MinecraftVersion(ModConfig config, string? versionId = null)
    {
        var id = string.IsNullOrWhiteSpace(versionId) ? config.SelectedVersion : versionId!;
        if (string.IsNullOrWhiteSpace(id)) return "";
        var versionsDir = Path.Combine(config.GameRoot, "versions");
        var current = id;
        for (var guard = 0; guard < 8; guard++)
        {
            var json = Path.Combine(versionsDir, current, current + ".json");
            if (!File.Exists(json)) return current;
            try
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(json))
                    as System.Text.Json.Nodes.JsonObject;
                var parent = node?["inheritsFrom"]?.ToString();
                if (string.IsNullOrWhiteSpace(parent)) return current;
                current = parent!;
            }
            catch
            {
                return current;
            }
        }
        return current;
    }

    /// <summary>实例的加载器种类（none / fabric / forge / neoforge / optifine）。</summary>
    public static string LoaderKind(ModConfig config, string? versionId = null)
    {
        var id = string.IsNullOrWhiteSpace(versionId) ? config.SelectedVersion : versionId!;
        if (string.IsNullOrWhiteSpace(id)) return "none";
        var json = Path.Combine(config.GameRoot, "versions", id, id + ".json");
        try
        {
            if (!File.Exists(json)) return "none";
            return ModVersion.DetectLoader(File.ReadAllText(json), id);
        }
        catch
        {
            return "none";
        }
    }

    private static bool HasAny(string dir)
    {
        try { return Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return false; }
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            try { File.Copy(file, Path.Combine(to, Path.GetFileName(file)), false); } catch { }
        }
        foreach (var dir in Directory.GetDirectories(from))
            CopyDir(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
