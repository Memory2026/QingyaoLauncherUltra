using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
namespace Qingyao;

/// <summary>规则求值用的特性开关（启动器目前一律按默认值给）。</summary>
public sealed class FeatureSet
{
    public bool IsDemoUser { get; init; }
    public bool HasCustomResolution { get; init; }
    public bool HasQuickPlaysSupport { get; init; }

    public bool Get(string name) => name switch
    {
        "is_demo_user" => IsDemoUser,
        "has_custom_resolution" => HasCustomResolution,
        "has_quick_plays_support" => HasQuickPlaysSupport,
        "is_quick_play_singleplayer" => false,
        "is_quick_play_multiplayer" => false,
        "is_quick_play_realms" => false,
        _ => false,
    };
}

public static class RuleEvaluator
{
    public static string OsName => OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "osx"
        : "linux";

    public static string ArchName => RuntimeInformation.OSArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X64 => "x86_64",
        Architecture.X86 => "x86",
        Architecture.Arm => "arm32",
        _ => "x86_64",
    };

    /// <summary>官方语义：没有 rules 即允许；有 rules 时从「拒绝」开始，按顺序应用最后一条命中的规则。</summary>
    public static bool Allowed(JsonArray? rules, FeatureSet features)
    {
        if (rules is null || rules.Count == 0) return true;
        var allowed = false;
        foreach (var node in rules)
        {
            if (node is not JsonObject rule) continue;
            if (!Matches(rule, features)) continue;
            allowed = (rule["action"]?.ToString() ?? "allow") == "allow";
        }
        return allowed;
    }

    private static bool Matches(JsonObject rule, FeatureSet features)
    {
        if (rule["os"] is JsonObject os)
        {
            var name = os["name"]?.ToString();
            if (!string.IsNullOrEmpty(name) && name != OsName) return false;
            var arch = os["arch"]?.ToString();
            if (!string.IsNullOrEmpty(arch) && !ArchMatches(arch!)) return false;
            var version = os["version"]?.ToString();
            if (!string.IsNullOrEmpty(version))
            {
                try
                {
                    if (!Regex.IsMatch(Environment.OSVersion.Version.ToString(), version!)) return false;
                }
                catch
                {
                    // 正则写坏了就当不匹配（官方行为）
                    return false;
                }
            }
        }

        if (rule["features"] is JsonObject feats)
        {
            foreach (var kv in feats)
            {
                var expected = kv.Value?.GetValue<bool>() ?? false;
                if (features.Get(kv.Key) != expected) return false;
            }
        }

        return true;
    }

    private static bool ArchMatches(string arch)
    {
        var current = ArchName;
        return arch switch
        {
            "x86" => current == "x86",
            "x86_64" or "amd64" => current == "x86_64",
            "arm64" or "aarch64" => current == "arm64",
            "arm32" => current == "arm32",
            _ => arch == current,
        };
    }
}

/// <summary>
/// 版本仓库：官方清单、版本 json 的下载与 inheritsFrom 合并、本机已装版本枚举。
/// </summary>
public sealed class ModVersion
{
    public const string ManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    private readonly HttpClient _http;
    private JsonObject? _manifestCache;
    private DateTime _manifestTime = DateTime.MinValue;

    public ModVersion(HttpClient http) => _http = http;

    private static string CacheDir => Path.Combine(ModBase.DataDir, "cache");

    public static (string VersionsDir, string LibrariesDir, string AssetsDir, string RuntimeDir) Dirs(string gameRoot) => (
        Path.Combine(gameRoot, "versions"),
        Path.Combine(gameRoot, "libraries"),
        Path.Combine(gameRoot, "assets"),
        Path.Combine(gameRoot, "runtime"));

    public async Task<(List<ManifestVersion> Versions, string LatestRelease, string LatestSnapshot)> GetManifestAsync(
        bool force = false)
    {
        var cachePath = Path.Combine(CacheDir, "version_manifest_v2.json");
        Directory.CreateDirectory(CacheDir);

        JsonObject? manifest = null;
        if (!force && _manifestCache is not null && (DateTime.UtcNow - _manifestTime).TotalMinutes < 10)
        {
            manifest = _manifestCache;
        }
        else
        {
            try
            {
                var json = await _http.GetStringAsync(ModMirror.Url(ManifestUrl)).ConfigureAwait(false);
                manifest = JsonNode.Parse(json) as JsonObject;
                if (manifest is not null)
                {
                    await File.WriteAllTextAsync(cachePath, json).ConfigureAwait(false);
                }
            }
            catch
            {
                manifest = null;
            }

            if (manifest is null && File.Exists(cachePath))
            {
                try
                {
                    manifest = JsonNode.Parse(await File.ReadAllTextAsync(cachePath).ConfigureAwait(false)) as JsonObject;
                }
                catch
                {
                    manifest = null;
                }
            }

            if (manifest is null) throw new InvalidOperationException("无法获取版本清单（网络不可用，也没有本地缓存）。");
            _manifestCache = manifest;
            _manifestTime = DateTime.UtcNow;
        }

        var list = new List<ManifestVersion>();
        if (manifest["versions"] is JsonArray arr)
        {
            foreach (var node in arr)
            {
                if (node is not JsonObject obj) continue;
                list.Add(new ManifestVersion
                {
                    Id = obj["id"]?.ToString() ?? "",
                    Type = obj["type"]?.ToString() ?? "",
                    Url = obj["url"]?.ToString() ?? "",
                    ReleaseTime = obj["releaseTime"]?.ToString() ?? "",
                    Time = obj["time"]?.ToString() ?? "",
                    Sha1 = obj["sha1"]?.ToString() ?? "",
                });
            }
        }

        var latest = manifest["latest"] as JsonObject;
        return (list,
            latest?["release"]?.ToString() ?? "",
            latest?["snapshot"]?.ToString() ?? "");
    }

    /// <summary>
    /// 找一个版本真正要用的客户端 jar。Fabric / Forge / NeoForge 这类版本的目录里只有 json、
    /// 没有自己的 jar，jar 在 inheritsFrom 指向的父版本目录里（json 写了 jar 字段时按它取）。
    /// 找不到返回 null。
    /// </summary>
    public static string? ResolveClientJar(string gameRoot, string versionId)
    {
        var (versionsDir, _, _, _) = Dirs(gameRoot);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = versionId;
        for (var guard = 0; guard < 8; guard++)
        {
            if (string.IsNullOrWhiteSpace(current) || !visited.Add(current)) break;
            var dir = Path.Combine(versionsDir, current);
            if (!Directory.Exists(dir)) break;

            var jsonPath = Path.Combine(dir, current + ".json");
            if (!File.Exists(jsonPath))
                jsonPath = Directory.GetFiles(dir, "*.json").FirstOrDefault() ?? "";
            if (jsonPath.Length == 0) break;

            string? declaredJar = null;
            string? parent = null;
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(jsonPath)) as JsonObject;
                declaredJar = node?["jar"]?.ToString();
                parent = node?["inheritsFrom"]?.ToString();
            }
            catch
            {
                // json 坏了就只按目录名找
            }

            // 1) json 的 jar 字段（可以是别的版本名，也可以是本目录里的自定义名）
            if (!string.IsNullOrWhiteSpace(declaredJar))
            {
                var byDeclared = Path.Combine(versionsDir, declaredJar!, declaredJar + ".jar");
                if (File.Exists(byDeclared)) return byDeclared;
                var sameDir = Path.Combine(dir, declaredJar + ".jar");
                if (File.Exists(sameDir)) return sameDir;
            }

            // 2) 本目录里与 json 同名 / 与版本同名的 jar
            var stem = Path.GetFileNameWithoutExtension(jsonPath);
            var byStem = Path.Combine(dir, stem + ".jar");
            if (File.Exists(byStem)) return byStem;
            var byId = Path.Combine(versionsDir, current, current + ".jar");
            if (File.Exists(byId)) return byId;

            // 3) 继续往上：先父版本，再 jar 字段指的版本
            current = !string.IsNullOrWhiteSpace(parent) ? parent! : declaredJar ?? "";
        }

        return null;
    }

    /// <summary>
    /// 从版本 json 推断加载器种类（none / fabric / forge / neoforge / optifine / quilt）。
    /// 先看 libraries 里的 groupId，判不出来再看版本名。
    /// </summary>
    public static string DetectLoader(string jsonText, string id)
    {
        var text = jsonText.ToLowerInvariant();
        if (text.Contains("net.neoforged") || text.Contains("neoforge")) return "neoforge";
        if (text.Contains("net.fabricmc") || text.Contains("fabric-loader") || text.Contains("quiltmc")) return "fabric";
        if (text.Contains("net.minecraftforge") || text.Contains("minecraftforge")) return "forge";
        if (text.Contains("optifine")) return "optifine";

        var name = id.ToLowerInvariant();
        if (name.Contains("neoforge")) return "neoforge";
        if (name.Contains("fabric") || name.Contains("quilt")) return "fabric";
        if (name.Contains("forge")) return "forge";
        if (name.Contains("optifine")) return "optifine";
        return "none";
    }

    public IReadOnlyList<LocalVersion> GetLocalVersions(string gameRoot)
    {
        var (versionsDir, _, _, _) = Dirs(gameRoot);
        var list = new List<LocalVersion>();
        if (!Directory.Exists(versionsDir)) return list;

        foreach (var dir in Directory.GetDirectories(versionsDir))
        {
            var id = Path.GetFileName(dir);
            var jsonPath = Path.Combine(dir, id + ".json");
            if (!File.Exists(jsonPath))
            {
                // 有些整合包目录名和 json 名不一致
                var anyJson = Directory.GetFiles(dir, "*.json").FirstOrDefault();
                if (anyJson is null)
                {
                    list.Add(new LocalVersion
                    {
                        Id = id, Dir = dir, Broken = true, Note = "缺少版本 json",
                    });
                    continue;
                }
                jsonPath = anyJson;
            }

            var type = "release";
            var note = "";
            var broken = false;
            var jsonText = "";
            try
            {
                jsonText = File.ReadAllText(jsonPath);
                var node = JsonNode.Parse(jsonText) as JsonObject;
                type = node?["type"]?.ToString() ?? "custom";
                if (node?["inheritsFrom"]?.ToString() is { Length: > 0 } parent)
                {
                    note = $"继承 {parent}";
                    var parentJson = Path.Combine(versionsDir, parent, parent + ".json");
                    if (!File.Exists(parentJson))
                    {
                        broken = true;
                        note += "（缺少父版本）";
                    }
                }
            }
            catch
            {
                broken = true;
                note = "版本 json 解析失败";
            }

            // 继承版本（Fabric/Forge/NeoForge）自己目录里没有 jar，jar 在父版本目录里，
            // 所以这里按继承链找，别只看实例目录。
            var hasJar = ResolveClientJar(gameRoot, id) is not null;
            list.Add(new LocalVersion
            {
                Id = id,
                Type = type,
                JsonPath = jsonPath,
                Dir = dir,
                HasClientJar = hasJar,
                Broken = broken,
                Note = note,
                Loader = DetectLoader(jsonText, id),
            });
        }

        return list.OrderByDescending(v => v.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>加载版本定义：优先本机 json，缺失时按官方清单下载。</summary>
    public async Task<VersionDetail> LoadDetailAsync(string gameRoot, string versionId)
    {
        var (versionsDir, _, _, _) = Dirs(gameRoot);
        var jsonPath = Path.Combine(versionsDir, versionId, versionId + ".json");
        if (!File.Exists(jsonPath))
        {
            var (versions, _, _) = await GetManifestAsync().ConfigureAwait(false);
            var entry = versions.FirstOrDefault(v => v.Id == versionId)
                        ?? throw new InvalidOperationException($"官方清单里没有版本 {versionId}。");
            Directory.CreateDirectory(Path.GetDirectoryName(jsonPath)!);
            var json = await _http.GetStringAsync(entry.Url).ConfigureAwait(false);
            await File.WriteAllTextAsync(jsonPath, json).ConfigureAwait(false);
        }

        return ParseDetail(jsonPath, gameRoot, 0);
    }

    private VersionDetail ParseDetail(string jsonPath, string gameRoot, int depth)
    {
        if (depth > 5) throw new InvalidOperationException("版本继承层级过深（超过 5 层）。");
        var (versionsDir, _, _, _) = Dirs(gameRoot);
        var text = File.ReadAllText(jsonPath);
        var node = JsonNode.Parse(text) as JsonObject
                   ?? throw new InvalidOperationException($"版本 json 解析失败：{jsonPath}");

        string? parentJsonPath = null;
        var inherits = node["inheritsFrom"]?.ToString();
        if (!string.IsNullOrEmpty(inherits))
        {
            parentJsonPath = Path.Combine(versionsDir, inherits!, inherits! + ".json");
            if (!File.Exists(parentJsonPath))
                throw new InvalidOperationException($"版本 {node["id"]} 继承自 {inherits}，但本机没有 {inherits} 的 json。");
        }

        var detail = new VersionDetail
        {
            JsonPath = jsonPath,
            VersionDirName = Path.GetFileName(Path.GetDirectoryName(jsonPath) ?? ""),
        };

        VersionDetail? parentDetail = null;
        if (parentJsonPath is not null)
        {
            parentDetail = ParseDetail(parentJsonPath, gameRoot, depth + 1);
        }

        if (parentDetail is not null)
        {
            detail.Id = parentDetail.Id;
            detail.Type = parentDetail.Type;
            detail.MainClass = parentDetail.MainClass;
            detail.AssetsIndexId = parentDetail.AssetsIndexId;
            detail.AssetsIndexUrl = parentDetail.AssetsIndexUrl;
            detail.AssetsIndexSha1 = parentDetail.AssetsIndexSha1;
            detail.Client = parentDetail.Client;
            detail.JavaMajor = parentDetail.JavaMajor;
            detail.JavaComponent = parentDetail.JavaComponent;
            detail.LegacyArguments = parentDetail.LegacyArguments;
            detail.Logging = parentDetail.Logging;
            detail.Libraries.AddRange(parentDetail.Libraries);
            foreach (var a in parentDetail.GameArguments) detail.GameArguments.Add(a?.DeepClone());
            foreach (var a in parentDetail.JvmArguments) detail.JvmArguments.Add(a?.DeepClone());
        }

        // 子版本覆盖
        if (node["id"] is { } idNode) detail.Id = idNode.ToString();
        if (node["type"] is { } typeNode) detail.Type = typeNode.ToString();
        if (node["mainClass"] is { } mc) detail.MainClass = mc.ToString();
        if (node["assets"] is { } assets) detail.AssetsIndexId = assets.ToString();
        if (node["assetIndex"] is JsonObject ai)
        {
            detail.AssetsIndexId = ai["id"]?.ToString() ?? detail.AssetsIndexId;
            detail.AssetsIndexUrl = ai["url"]?.ToString() ?? "";
            detail.AssetsIndexSha1 = ai["sha1"]?.ToString() ?? "";
        }
        if (node["downloads"]?["client"] is JsonObject client)
        {
            detail.Client = DownloadArtifact.FromNode(client);
        }
        if (node["javaVersion"] is JsonObject jv)
        {
            detail.JavaMajor = jv["majorVersion"]?.GetValue<int>() ?? detail.JavaMajor;
            detail.JavaComponent = jv["component"]?.ToString() ?? detail.JavaComponent;
        }
        if (node["minimumLauncherVersion"]?.GetValue<int>() is { } min) detail.MinimumLauncherVersion = min;
        if (node["minecraftArguments"]?.ToString() is { Length: > 0 } legacy) detail.LegacyArguments = legacy;
        if (node["arguments"] is JsonObject args)
        {
            // 官方启动器的继承规则是「追加」而不是「替换」：Fabric / Forge 的 json 里
            // arguments.jvm 只有自己的 -D 参数（比如 -DFabricMcEmu=），父版本的
            // -cp ${classpath} 必须留下来，否则主类直接 ClassNotFound。
            void Merge(JsonArray source, JsonArray target)
            {
                var seen = target.OfType<JsonValue>()
                    .Where(v => v.TryGetValue<string>(out _))
                    .Select(v => v.ToString())
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var item in source.ToList())
                {
                    if (item is JsonValue val && val.TryGetValue<string>(out var s) && !seen.Add(s)) continue;
                    target.Add(item?.DeepClone());
                }
            }

            if (args["game"] is JsonArray game) Merge(game, detail.GameArguments);
            if (args["jvm"] is JsonArray jvm) Merge(jvm, detail.JvmArguments);
        }

        // 库：子版本的优先，父版本的同类去重后追加
        if (node["libraries"] is JsonArray libs)
        {
            var own = new List<LibraryEntry>();
            foreach (var item in libs)
            {
                var lib = ParseLibrary(item);
                if (lib is not null) own.Add(lib);
            }
            var ownNames = own.Select(l => l.Name).ToHashSet();
            var merged = new List<LibraryEntry>(own);
            merged.AddRange(detail.Libraries.Where(l => !ownNames.Contains(l.Name)));
            detail.Libraries.Clear();
            detail.Libraries.AddRange(merged);
        }

        if (node["logging"]?["client"] is JsonObject logging)
        {
            detail.Logging = new LoggingConfig
            {
                Argument = logging["argument"]?.ToString() ?? "",
                FileId = logging["file"]?["id"]?.ToString() ?? "",
                FileUrl = logging["file"]?["url"]?.ToString() ?? "",
                FileSha1 = logging["file"]?["sha1"]?.ToString() ?? "",
            };
        }

        return detail;
    }

    private static LibraryEntry? ParseLibrary(JsonNode? item)
    {
        if (item is not JsonObject obj) return null;
        var name = obj["name"]?.ToString();
        if (string.IsNullOrEmpty(name)) return null;

        DownloadArtifact? artifact = null;
        if (obj["downloads"]?["artifact"] is JsonObject art) artifact = DownloadArtifact.FromNode(art);

        Dictionary<string, DownloadArtifact>? classifiers = null;
        if (obj["downloads"]?["classifiers"] is JsonObject cls)
        {
            classifiers = new Dictionary<string, DownloadArtifact>();
            foreach (var kv in cls)
            {
                var a = DownloadArtifact.FromNode(kv.Value);
                if (a is not null) classifiers[kv.Key] = a;
            }
        }

        Dictionary<string, string>? natives = null;
        if (obj["natives"] is JsonObject nat)
        {
            natives = new Dictionary<string, string>();
            foreach (var kv in nat)
            {
                var v = kv.Value?.ToString() ?? "";
                if (v.Length > 0) natives[kv.Key] = v;
            }
        }

        return new LibraryEntry
        {
            Name = name!,
            Rules = obj["rules"] as JsonArray,
            Artifact = artifact,
            Natives = natives,
            Classifiers = classifiers,
        };
    }
}
