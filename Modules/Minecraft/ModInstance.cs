using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;

namespace Qingyao;

/// <summary>
/// PCL 的「版本隔离」：每个版本的游戏目录就是 <c>versions/&lt;版本&gt;</c>，
/// mods / config / saves / resourcepacks / shaderpacks / options.txt 都在这一个版本自己的目录里。
/// libraries、assets、versions/&lt;版本&gt;.json 这些公共文件仍然留在启动器文件夹。
/// </summary>
public static class ModInstance
{
    /// <summary>设置 · 启动 · 默认实例隔离的三种模式。</summary>
    public enum IsolationMode
    {
        /// <summary>不隔离：所有版本共用启动器文件夹里的 mods / 存档。</summary>
        None,
        /// <summary>隔离所有实例：每个版本的游戏目录是 versions/&lt;版本&gt;。</summary>
        All,
        /// <summary>仅隔离模组与配置：存档、截图、投影这些仍与启动器文件夹共用。</summary>
        Mods,
    }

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

    /// <summary>「仅隔离模组与配置」时仍然共用的目录（用链接指回启动器文件夹）。</summary>
    public static readonly string[] SharedFolders = { "saves", "screenshots", "schematics" };

    /// <summary>「仅隔离模组与配置」时仍然共用的文件。</summary>
    public static readonly string[] SharedFiles = { "options.txt", "servers.dat", "servers.dat_old" };

    /// <summary>读设置里的隔离模式；没写过或认不出来的值都按「隔离所有实例」。</summary>
    public static IsolationMode Mode(ModConfig config)
        => config.Text("all", "launch", "instance_isolation") switch
        {
            "none" => IsolationMode.None,
            "mods" => IsolationMode.Mods,
            _ => IsolationMode.All,
        };

    public static bool Isolated(ModConfig config) => Mode(config) != IsolationMode.None;

    /// <summary>版本的游戏目录（不考虑隔离设置，只按版本号拼路径）。</summary>
    public static string Dir(string gameRoot, string? versionId)
        => string.IsNullOrWhiteSpace(versionId) ? gameRoot : Path.Combine(gameRoot, "versions", versionId.Trim());

    /// <summary>按设置算出的、这个版本真正的游戏目录：不隔离就是启动器文件夹本身。</summary>
    public static string Dir(ModConfig config, string? versionId)
        => Mode(config) == IsolationMode.None
            ? config.GameRoot
            : Dir(config.GameRoot, versionId);

    public static string Current(ModConfig config) => Dir(config, config.SelectedVersion);

    public static string DirOf(ModConfig config, string? versionId) => Dir(config, versionId);

    /// <summary>
    /// 第一次对一个版本启用隔离时，把启动器文件夹里原来的 mods / config / 资源包 / 存档
    /// 复制一份进版本目录，否则升级完进游戏会发现模组和存档「都没了」。
    /// 靠版本目录里的 .qingyao-isolated 标记保证只搬一次。
    /// </summary>
    public static void EnsureSeeded(ModConfig config, string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return;
        // 不隔离时游戏读的就是启动器文件夹，没有「搬一份」这回事，搬了反而多出一堆副本
        if (!Isolated(config)) return;

        var root = config.GameRoot;
        var dir = Dir(root, versionId);
        var mode = Mode(config);
        try
        {
            Directory.CreateDirectory(dir);
            // 每次进来先清一遍「明显不属于这个加载器」的 jar：
            // 原版实例里躺着 Fabric 模组、NeoForge 实例里躺着 Fabric 模组，游戏根本加载不了，
            // 只会让模组列表看起来一团乱。只改名成 .jar.disabled，一个字节都不删。
            QuarantineIncompatible(root, versionId);
            var marker = Path.Combine(dir, ".qingyao-isolated");
            if (File.Exists(marker)) return;

            foreach (var folder in GameFolders)
            {
                // logs 是游戏自己写的，不用搬
                if (folder == "logs") continue;
                // mods 不播种：模组和加载器、游戏版本强绑定（Fabric jar 进原版实例只是垃圾，
                // 进 NeoForge/Forge 实例还会直接报「不是有效的模组」），每个实例的模组自己装。
                if (folder == "mods") continue;
                // 「仅隔离模组与配置」下这些目录跟启动器文件夹共用，不能先复制一份再链接
                if (mode == IsolationMode.Mods && SharedFolders.Contains(folder)) continue;
                var src = Path.Combine(root, folder);
                var dst = Path.Combine(dir, folder);
                // 目标目录不存在，或者存在但是空的（以前建过空目录），都算还没播过
                if (Directory.Exists(src) && HasAny(src) && (!Directory.Exists(dst) || !HasAny(dst))) CopyDir(src, dst);
            }

            foreach (var file in GameFiles)
            {
                if (mode == IsolationMode.Mods && SharedFiles.Contains(file)) continue;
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

    /// <summary>
    /// 「仅隔离模组与配置」：把存档 / 截图 / 投影 / options.txt / servers.dat 用链接指回启动器文件夹，
    /// 于是 mods 与 config 各版本互不影响，而存档和服务器列表还是大家共用一份。
    /// 链接建不出来的话就保持各自独立，绝不删用户已有的内容。
    /// </summary>
    public static void EnsureShared(ModConfig config, string? versionId)
    {
        if (Mode(config) != IsolationMode.Mods) return;
        if (string.IsNullOrWhiteSpace(versionId)) return;

        var root = config.GameRoot;
        var dir = Dir(root, versionId);
        try
        {
            Directory.CreateDirectory(dir);

            foreach (var folder in SharedFolders)
            {
                var target = Path.Combine(root, folder);
                var link = Path.Combine(dir, folder);
                // 版本目录里已经有真实目录（旧版播种留下的），保留它，不覆盖也删不掉用户的东西
                if (Directory.Exists(link) || File.Exists(link)) continue;
                Directory.CreateDirectory(target);
                LinkDir(target, link);
            }

            foreach (var file in SharedFiles)
            {
                var target = Path.Combine(root, file);
                var link = Path.Combine(dir, file);
                if (File.Exists(link) || Directory.Exists(link)) continue;
                if (!File.Exists(target)) continue;
                LinkFile(target, link);
            }
        }
        catch
        {
            // 链接失败就当完全隔离用，功能不受影响
        }
    }

    /// <summary>选中某个版本时就把它的目录建好并播种（不必等到启动游戏）。</summary>
    public static void EnsureCurrent(ModConfig config)
    {
        try
        {
            EnsureSeeded(config, config.SelectedVersion);
            EnsureShared(config, config.SelectedVersion);
        }
        catch { }
    }

    /// <summary>
    /// 这个版本用的是哪个模组加载器（none / fabric / quilt / forge / neoforge / optifine）。
    /// 版本自己没写加载器时沿 inheritsFrom 继承链往上找，Fabric/NeoForge 的 json 里都带 libraries。
    /// </summary>
    public static string LoaderOf(string gameRoot, string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return "none";
        var versionsDir = Path.Combine(gameRoot, "versions");
        var current = versionId.Trim();
        for (var depth = 0; depth < 8; depth++)
        {
            var dir = Path.Combine(versionsDir, current);
            var json = Path.Combine(dir, current + ".json");
            if (!File.Exists(json))
            {
                if (!Directory.Exists(dir)) return "none";
                json = Directory.GetFiles(dir, "*.json").FirstOrDefault() ?? "";
                if (json.Length == 0) return "none";
            }

            try
            {
                var text = File.ReadAllText(json);
                var loader = ModVersion.DetectLoader(text, current);
                if (loader != "none") return loader;
                var parent = (JsonNode.Parse(text) as JsonObject)?["inheritsFrom"]?.ToString();
                if (string.IsNullOrWhiteSpace(parent)) return "none";
                current = parent!.Trim();
            }
            catch
            {
                return "none";
            }
        }
        return "none";
    }

    /// <summary>从 jar 里认它是给哪个加载器写的；认不出来返回空串（这种情况一律不动）。</summary>
    public static string JarLoader(string jarPath)
    {
        var all = JarLoaders(jarPath);
        return all.Count > 0 ? all[0] : "";
    }

    /// <summary>
    /// 这个 jar 声明自己支持哪些加载器。像 Rhino、Necronomicon 这类一个 jar 同时带
    /// fabric.mod.json + mods.toml + neoforge.mods.toml 的多加载器模组必须全部认出来，
    /// 否则只看第一个清单就会把它当成 Fabric 模组，在 NeoForge 实例里被误禁用，
    /// 结果整包因为缺前置直接崩在加载阶段。
    /// </summary>
    public static List<string> JarLoaders(string jarPath)
    {
        var list = new List<string>();
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            bool Has(string name) => zip.GetEntry(name) is not null;
            if (Has("fabric.mod.json")) list.Add("fabric");
            if (Has("quilt.mod.json")) list.Add("quilt");
            if (Has("META-INF/neoforge.mods.toml")) list.Add("neoforge");
            if (Has("META-INF/mods.toml")) list.Add("forge");
            // 1.12 及更早的 Forge 模组没有 mods.toml，只有 mcmod.info
            if (list.Count == 0 && Has("mcmod.info")) list.Add("forge");
        }
        catch
        {
            // 读不了的 jar 当作未知，交给实例自己去报错，不主动禁用
        }
        return list;
    }

    /// <summary>这个 jar 能不能在 loader 上跑。</summary>
    private static bool Fits(string loader, IReadOnlyList<string> jarLoaders)
    {
        if (jarLoaders.Count == 0) return true;
        return loader switch
        {
            // 原版没有任何模组加载器，任何模组都不生效
            "none" or "" => false,
            "fabric" => jarLoaders.Contains("fabric"),
            "quilt" => jarLoaders.Contains("fabric") || jarLoaders.Contains("quilt"),
            "forge" => jarLoaders.Contains("forge"),
            "neoforge" => jarLoaders.Contains("neoforge"),
            // OptiFine 自己不是模组平台，别碰用户的 jar
            _ => true,
        };
    }

    /// <summary>
    /// 把 <c>versions/&lt;版本&gt;/mods</c> 里明显不兼容的 jar 改名成 <c>.jar.disabled</c>。
    /// 用在两处：切换/启动实例时顺手清理；<c>--repair</c> 全量扫一遍。
    /// 只改名、不删除，用户在模组列表里还能看到并随时启用回来。
    /// </summary>
    public static IReadOnlyList<string> QuarantineIncompatible(string gameRoot, string? versionId)
    {
        var done = new List<string>();
        if (string.IsNullOrWhiteSpace(versionId)) return done;

        var modsDir = Path.Combine(Dir(gameRoot, versionId), "mods");
        if (!Directory.Exists(modsDir)) return done;

        var loader = LoaderOf(gameRoot, versionId);
        foreach (var jar in Directory.GetFiles(modsDir, "*.jar"))
        {
            var jarLoaders = JarLoaders(jar);
            if (Fits(loader, jarLoaders)) continue;

            try
            {
                var target = jar + ".disabled";
                for (var i = 2; File.Exists(target); i++) target = $"{jar}.{i}.disabled";
                File.Move(jar, target);
                done.Add($"{Path.GetFileName(jar)}（{string.Join("/", jarLoaders)} 模组 → {loader} 实例）");
            }
            catch { }
        }

        if (done.Count > 0)
        {
            try
            {
                Directory.CreateDirectory(ModBase.LogsDir);
                File.AppendAllText(Path.Combine(ModBase.LogsDir, "mods.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {versionId}（{loader}）禁用 {done.Count} 个不兼容模组：\n  "
                    + string.Join("\n  ", done) + "\n");
            }
            catch { }
        }

        return done;
    }

    private static bool LinkDir(string target, string link)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch
        {
            // Windows 上普通用户建不了符号链接，退到目录联接（不需要管理员）
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd",
                    $"/c mklink /J \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                proc?.WaitForExit(4000);
                return Directory.Exists(link);
            }
            catch { return false; }
        }
    }

    private static bool LinkFile(string target, string link)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd",
                    $"/c mklink /H \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                proc?.WaitForExit(4000);
                return File.Exists(link);
            }
            catch { return false; }
        }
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
