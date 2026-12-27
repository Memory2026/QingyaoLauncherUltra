using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>拖进窗口的文件到底是什么。顺序对齐 PCL 的 FileDrag：模组 → 整合包 → 整包，再补资源包 / 数据包 / 光影 / 世界 / 实例。</summary>
public enum DropKind
{
    Unknown,
    Modpack,
    Mod,
    ResourcePack,
    ShaderPack,
    DataPack,
    World,
    Instance,
}

/// <summary>一个拖入文件的识别结果。</summary>
public sealed record DropInfo(
    bool Ok,
    string Message,
    DropKind Kind,
    string Path,
    string Name,
    string Meta,
    long Bytes)
{
    /// <summary>整合包 / 模组沿用原来的确认卡片，这里带着解析好的清单信息。</summary>
    public ModPackInfo? Pack { get; init; }

    public string KindLabel => Kind switch
    {
        DropKind.Modpack => "整合包",
        DropKind.Mod => "模组",
        DropKind.ResourcePack => "资源包",
        DropKind.ShaderPack => "光影包",
        DropKind.DataPack => "数据包",
        DropKind.World => "世界存档",
        DropKind.Instance => "游戏实例",
        _ => "未知文件",
    };

    /// <summary>世界名 / 实例名可以改，其余按原文件名落盘。</summary>
    public bool Renamable => Kind is DropKind.World or DropKind.Instance;

    /// <summary>数据包要挑一个存档放进去。</summary>
    public bool NeedsSave => Kind is DropKind.DataPack;

    public static DropInfo Fail(string message, string path = "") =>
        new(false, message, DropKind.Unknown, path, "", "", 0);
}

/// <summary>安装结果。</summary>
public sealed record DropResult(bool Ok, string Message, string? Target, int Count = 1);

/// <summary>
/// 拖拽安装：把拖进来的东西认出类型，再落到 PCL 那套目录里
/// （版本隔离目录下的 mods / resourcepacks / shaderpacks / saves/&lt;存档&gt;/datapacks，实例则进 versions）。
/// </summary>
public static class ModDrop
{
    private static readonly string[] ArchiveExt = { ".zip", ".mrpack", ".rar", ".mcworld" };

    // ───────────────────────── 识别 ─────────────────────────

    public static async Task<DropInfo> InspectAsync(string path, string gameRoot, string? versionId, CancellationToken ct = default)
    {
        try
        {
            var isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) return DropInfo.Fail("找不到这个文件。", path);

            var ext = isDir ? "" : System.IO.Path.GetExtension(path).ToLowerInvariant();
            var bytes = isDir ? DirSize(path) : new FileInfo(path).Length;
            var fileName = System.IO.Path.GetFileName(path.TrimEnd('/', '\\'));
            var stem = isDir ? fileName : System.IO.Path.GetFileNameWithoutExtension(path);

            // 1) 单个模组
            if (!isDir && ext is ".jar" or ".litemod")
            {
                var pack = await ModPack.InspectAsync(path, ct).ConfigureAwait(false);
                return new DropInfo(true, "", DropKind.Mod, path, stem, "模组", bytes)
                {
                    Pack = pack.Ok ? pack : null,
                };
            }

            // 2) 整合包：先按 PCL 的清单顺序认（manifest / modrinth.index / mcbbs / mmc / modpack.json），
            //    没有清单但有 mods、config 的也算本地整合包。
            if (isDir || ArchiveExt.Contains(ext))
            {
                ModPackInfo pack;
                try { pack = await ModPack.InspectAsync(path, ct).ConfigureAwait(false); }
                catch { pack = ModPackInfo.Fail("读取失败"); }
                if (pack.Ok && pack.Kind != "jar")
                    return new DropInfo(true, "", DropKind.Modpack, path, pack.Name, pack.SourceLabel, bytes) { Pack = pack };
            }

            if (isDir)
            {
                if (File.Exists(System.IO.Path.Combine(path, "level.dat")))
                    return new DropInfo(true, "", DropKind.World, path, stem, "存档文件夹", bytes);

                if (File.Exists(System.IO.Path.Combine(path, "pack.mcmeta")))
                {
                    var kind = Directory.Exists(System.IO.Path.Combine(path, "data")) && !Directory.Exists(System.IO.Path.Combine(path, "assets"))
                        ? DropKind.DataPack
                        : DropKind.ResourcePack;
                    return new DropInfo(true, "", kind, path, stem, "文件夹", bytes);
                }

                if (Directory.Exists(System.IO.Path.Combine(path, "shaders")))
                    return new DropInfo(true, "", DropKind.ShaderPack, path, stem, "光影包文件夹", bytes);

                if (File.Exists(System.IO.Path.Combine(path, stem + ".json")) ||
                    Directory.Exists(System.IO.Path.Combine(path, "libraries")))
                    return new DropInfo(true, "", DropKind.Instance, path, stem, "游戏实例文件夹", bytes);

                return DropInfo.Fail("这个文件夹里没有 mods / config，也不是存档、资源包或游戏实例。", path);
            }

            if (!ArchiveExt.Contains(ext))
                return DropInfo.Fail($"不认识「{ext}」这种文件：只支持整合包 / 模组 / 资源包 / 数据包 / 光影 / 世界 / 实例。", path);

            if (ext == ".rar")
                return DropInfo.Fail("rar 处理不了，解压后重新压成 zip 再拖进来。", path);

            return InspectArchive(path, stem, bytes);
        }
        catch (Exception ex)
        {
            return DropInfo.Fail(ex.Message, path);
        }
    }

    /// <summary>看压缩包里的结构判断类型。</summary>
    private static DropInfo InspectArchive(string path, string stem, long bytes)
    {
        using var zip = ZipFile.OpenRead(path);
        var names = new List<string>(zip.Entries.Count);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (name.Length == 0) continue;
            if (name.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith(".DS_Store", StringComparison.OrdinalIgnoreCase)) continue;
            names.Add(name);
        }

        // 世界：根或一层里有 level.dat
        var level = names.FirstOrDefault(n => n.Equals("level.dat", StringComparison.OrdinalIgnoreCase))
                    ?? names.FirstOrDefault(n => n.EndsWith("/level.dat", StringComparison.OrdinalIgnoreCase) && n.Count(c => c == '/') == 1);
        if (level is not null)
        {
            var inner = level.Equals("level.dat", StringComparison.OrdinalIgnoreCase) ? "" : level[..^"level.dat".Length];
            var worldName = inner.Trim('/');
            if (worldName.Length == 0) worldName = stem;
            return new DropInfo(true, "", DropKind.World, path, ModPack.SafeName(worldName) is { Length: > 0 } safe ? safe : stem,
                "世界存档压缩包", bytes);
        }

        // 资源包 / 数据包：pack.mcmeta 是标志，assets 与 data 区分种类
        var mcmeta = names.FirstOrDefault(n => n.Equals("pack.mcmeta", StringComparison.OrdinalIgnoreCase))
                     ?? names.FirstOrDefault(n => n.EndsWith("/pack.mcmeta", StringComparison.OrdinalIgnoreCase) && n.Count(c => c == '/') == 1);
        if (mcmeta is not null)
        {
            var prefix = mcmeta.Equals("pack.mcmeta", StringComparison.OrdinalIgnoreCase) ? "" : mcmeta[..^"pack.mcmeta".Length];
            var hasAssets = names.Any(n => n.StartsWith(prefix + "assets/", StringComparison.OrdinalIgnoreCase));
            var hasData = names.Any(n => n.StartsWith(prefix + "data/", StringComparison.OrdinalIgnoreCase));
            var kind = hasData && !hasAssets ? DropKind.DataPack : DropKind.ResourcePack;
            return new DropInfo(true, "", kind, path, stem, kind == DropKind.DataPack ? "数据包压缩包" : "资源包压缩包", bytes);
        }

        // 光影：shaders/ 目录 + 至少一个着色器源文件
        var hasShaders = names.Any(n => n.StartsWith("shaders/", StringComparison.OrdinalIgnoreCase)
                                        || n.Contains("/shaders/", StringComparison.OrdinalIgnoreCase));
        var hasProgram = names.Any(n => n.EndsWith(".fsh", StringComparison.OrdinalIgnoreCase)
                                        || n.EndsWith(".vsh", StringComparison.OrdinalIgnoreCase)
                                        || n.EndsWith(".glsl", StringComparison.OrdinalIgnoreCase)
                                        || n.EndsWith(".frag", StringComparison.OrdinalIgnoreCase));
        if (hasShaders && hasProgram)
            return new DropInfo(true, "", DropKind.ShaderPack, path, stem, "光影包压缩包", bytes);

        // 实例：出现 xxx/xxx.json 这种“目录名 = 版本 json 名”的结构
        foreach (var name in names)
        {
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = name.Split('/');
            if (parts.Length < 2) continue;
            var jsonStem = parts[^1][..^5];
            if (!string.Equals(jsonStem, parts[^2], StringComparison.OrdinalIgnoreCase)) continue;
            return new DropInfo(true, "", DropKind.Instance, path, jsonStem, "游戏实例压缩包", bytes);
        }

        return DropInfo.Fail("这个压缩包里没有整合包清单，也没有资源包 / 数据包 / 光影 / 存档 / 实例的结构。", path);
    }

    // ───────────────────────── 安装 ─────────────────────────

    public static Task<DropResult> InstallAsync(DropInfo info, string instanceId, string? save, string name,
        IProgress<double>? progress = null, CancellationToken ct = default)
        => Task.Run<DropResult>(() =>
        {
            var cfg = ModServices.Shared.Config;
            var instDir = ModInstance.Dir(cfg.GameRoot, instanceId);
            ct.ThrowIfCancellationRequested();

            switch (info.Kind)
            {
                case DropKind.Mod:
                {
                    var dir = System.IO.Path.Combine(instDir, "mods");
                    Directory.CreateDirectory(dir);
                    var dest = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(info.Path));
                    File.Copy(info.Path, dest, true);
                    return new DropResult(true, $"已放进 mods：{System.IO.Path.GetFileName(info.Path)}", dest);
                }

                case DropKind.ResourcePack:
                case DropKind.ShaderPack:
                {
                    var folder = info.Kind == DropKind.ResourcePack ? "resourcepacks" : "shaderpacks";
                    var dir = System.IO.Path.Combine(instDir, folder);
                    Directory.CreateDirectory(dir);
                    var dest = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(info.Path.TrimEnd('/', '\\')));
                    CopyInto(info.Path, dest, progress, ct);
                    return new DropResult(true, $"已放进 {folder}：{System.IO.Path.GetFileName(dest)}", dest);
                }

                case DropKind.DataPack:
                {
                    var savesDir = System.IO.Path.Combine(instDir, "saves");
                    var targets = new List<string>();
                    if (save == "*")
                    {
                        if (Directory.Exists(savesDir))
                            targets.AddRange(Directory.GetDirectories(savesDir).Where(d => File.Exists(System.IO.Path.Combine(d, "level.dat"))));
                    }
                    else if (!string.IsNullOrWhiteSpace(save))
                    {
                        targets.Add(System.IO.Path.Combine(savesDir, save!));
                    }

                    if (targets.Count == 0) return new DropResult(false, "这个实例里还没有存档，数据包没地方放。", null);

                    var count = 0;
                    foreach (var target in targets)
                    {
                        var dir = System.IO.Path.Combine(target, "datapacks");
                        Directory.CreateDirectory(dir);
                        var dest = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(info.Path.TrimEnd('/', '\\')));
                        CopyInto(info.Path, dest, null, ct);
                        count++;
                    }
                    return new DropResult(true, $"已放进 {count} 个存档的 datapacks。", targets[0], count);
                }

                case DropKind.World:
                {
                    var savesDir = System.IO.Path.Combine(instDir, "saves");
                    Directory.CreateDirectory(savesDir);
                    var finalName = UniqueName(savesDir, ModPack.SafeName(name) is { Length: > 0 } safe ? safe : "世界");
                    var dest = System.IO.Path.Combine(savesDir, finalName);
                    if (Directory.Exists(info.Path)) CopyDir(info.Path, dest, progress, ct);
                    else ExtractWorld(info.Path, dest, progress, ct);
                    return new DropResult(true, $"已装进 saves/{finalName}", dest);
                }

                case DropKind.Instance:
                {
                    var versions = System.IO.Path.Combine(cfg.GameRoot, "versions");
                    Directory.CreateDirectory(versions);
                    var finalName = ModPack.SafeName(name) is { Length: > 0 } safe ? safe : "实例";
                    if (Directory.Exists(System.IO.Path.Combine(versions, finalName)))
                        return new DropResult(false, $"已经有叫「{finalName}」的实例了，换个名字。", null);

                    var dest = System.IO.Path.Combine(versions, finalName);
                    if (Directory.Exists(info.Path)) CopyDir(info.Path, dest, progress, ct);
                    else
                    {
                        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qingyao-drop-" + Guid.NewGuid().ToString("N")[..8]);
                        Directory.CreateDirectory(temp);
                        try
                        {
                            ExtractAll(info.Path, temp, progress, ct);
                            var src = FindInstanceDir(temp);
                            if (src is null) return new DropResult(false, "这个压缩包里找不到版本 json，可能不是完整实例。", null);
                            CopyDir(src, dest, null, ct);
                        }
                        finally
                        {
                            try { Directory.Delete(temp, true); } catch { /* 临时文件清不掉不影响安装 */ }
                        }
                    }

                    NormalizeInstance(dest, finalName);
                    return new DropResult(true, $"已装成实例 {finalName}", dest);
                }

                default:
                    return new DropResult(false, "这个文件装不了。", null);
            }
        }, ct);

    // ───────────────────────── 小工具 ─────────────────────────

    /// <summary>把文件复制/解压到指定位置；目录就整棵复制。</summary>
    private static void CopyInto(string source, string dest, IProgress<double>? progress, CancellationToken ct)
    {
        if (Directory.Exists(source))
        {
            CopyDir(source, dest, progress, ct);
            return;
        }
        var dir = System.IO.Path.GetDirectoryName(dest);
        if (dir is not null) Directory.CreateDirectory(dir);
        File.Copy(source, dest, true);
        progress?.Report(1);
    }

    private static void CopyDir(string from, string to, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(to);
        var files = Directory.GetFiles(from, "*", SearchOption.AllDirectories);
        var total = Math.Max(files.Length, 1);
        var done = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = System.IO.Path.GetRelativePath(from, file);
            var target = System.IO.Path.Combine(to, rel);
            var dir = System.IO.Path.GetDirectoryName(target);
            if (dir is not null) Directory.CreateDirectory(dir);
            File.Copy(file, target, true);
            done++;
            if (done % 8 == 0 || done == total) progress?.Report((double)done / total);
        }
        progress?.Report(1);
    }

    /// <summary>解压整个压缩包。</summary>
    private static void ExtractAll(string zipPath, string dest, IProgress<double>? progress, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var total = Math.Max(zip.Entries.Count, 1);
        var done = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var rel = entry.FullName.Replace('\\', '/').TrimStart('/');
            done++;
            if (rel.Length == 0) continue;
            if (rel.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) continue;
            if (rel.EndsWith(".DS_Store", StringComparison.OrdinalIgnoreCase)) continue;
            var target = System.IO.Path.Combine(dest, rel);
            if (rel.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            var dir = System.IO.Path.GetDirectoryName(target);
            if (dir is not null) Directory.CreateDirectory(dir);
            entry.ExtractToFile(target, true);
            if (done % 16 == 0 || done == total) progress?.Report((double)done / total);
        }
        progress?.Report(1);
    }

    /// <summary>把世界压缩包解到 saves/&lt;名字&gt;，自动跳过外面那层包裹文件夹。</summary>
    private static void ExtractWorld(string zipPath, string dest, IProgress<double>? progress, CancellationToken ct)
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qingyao-world-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            ExtractAll(zipPath, temp, progress, ct);
            var level = Directory.GetFiles(temp, "level.dat", SearchOption.AllDirectories)
                .OrderBy(p => p.Count(c => c == System.IO.Path.DirectorySeparatorChar))
                .FirstOrDefault();
            var src = level is not null ? System.IO.Path.GetDirectoryName(level)! : temp;
            CopyDir(src, dest, null, ct);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { /* 忽略 */ }
        }
    }

    /// <summary>在解压目录里找“目录名 = json 名”的版本目录。</summary>
    private static string? FindInstanceDir(string root)
    {
        foreach (var json in Directory.GetFiles(root, "*.json", SearchOption.AllDirectories))
        {
            var dir = System.IO.Path.GetDirectoryName(json)!;
            if (string.Equals(System.IO.Path.GetFileNameWithoutExtension(json), System.IO.Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase))
                return dir;
        }
        return null;
    }

    /// <summary>把实例目录里的 json 名与内部 id 改成实际实例名，否则启动器认不出来。</summary>
    private static void NormalizeInstance(string dir, string name)
    {
        try
        {
            var jsons = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly);
            if (jsons.Length == 0) return;
            // 优先挑与目录原名同名的那份，否则就取第一份
            var picked = jsons.FirstOrDefault(j =>
            {
                var stem = System.IO.Path.GetFileNameWithoutExtension(j);
                return stem.Equals(System.IO.Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase);
            }) ?? jsons[0];

            var oldStem = System.IO.Path.GetFileNameWithoutExtension(picked);
            var text = File.ReadAllText(picked);
            var node = JsonNode.Parse(text) as JsonObject;
            if (node is null) return;

            // json 没写 jar 字段时，游戏默认找 <id>.jar，改名得把 jar 也一起改，否则启动直接找不到核心
            var jarField = node["jar"] is JsonValue jarValue && jarValue.TryGetValue<string>(out var jarName) ? jarName : null;
            if (string.IsNullOrWhiteSpace(jarField))
            {
                var oldJar = System.IO.Path.Combine(dir, oldStem + ".jar");
                var newJar = System.IO.Path.Combine(dir, name + ".jar");
                if (File.Exists(oldJar) && !oldJar.Equals(newJar, StringComparison.Ordinal))
                    File.Move(oldJar, newJar, true);
            }

            node["id"] = name;
            var target = System.IO.Path.Combine(dir, name + ".json");
            File.WriteAllText(target, node.ToJsonString(new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            if (!picked.Equals(target, StringComparison.Ordinal)) File.Delete(picked);
        }
        catch
        {
            // 改不动就让游戏自己按目录名认，别让整个安装失败
        }
    }

    private static string UniqueName(string parent, string name)
    {
        if (!Directory.Exists(System.IO.Path.Combine(parent, name))) return name;
        for (var i = 2; i < 999; i++)
        {
            var candidate = $"{name} ({i})";
            if (!Directory.Exists(System.IO.Path.Combine(parent, candidate))) return candidate;
        }
        return name + "-" + Guid.NewGuid().ToString("N")[..4];
    }

    private static long DirSize(string path)
    {
        try
        {
            return Directory.GetFiles(path, "*", SearchOption.AllDirectories).Sum(f =>
            {
                try { return new FileInfo(f).Length; } catch { return 0L; }
            });
        }
        catch { return 0; }
    }

    /// <summary>当前实例里能放数据包的存档名。</summary>
    public static IReadOnlyList<string> SavesOf(string gameRoot, string? versionId)
    {
        try
        {
            var dir = System.IO.Path.Combine(ModInstance.Dir(gameRoot, versionId), "saves");
            if (!Directory.Exists(dir)) return Array.Empty<string>();
            return Directory.GetDirectories(dir)
                .Where(d => File.Exists(System.IO.Path.Combine(d, "level.dat")))
                .Select(System.IO.Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch { return Array.Empty<string>(); }
    }
}
