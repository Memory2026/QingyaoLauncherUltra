using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
namespace Qingyao;

public sealed record ResolvedLaunchSettings(
    int MemoryMb,
    string JavaPath,
    string JvmArguments,
    string ProfileKey,
    string MemorySource,
    string JavaSource,
    int InitialMemoryMb = 0,
    string Server = "",
    string WindowTitle = "");

/// <summary>
/// 与 Python 版 LaunchProfile.resolve_launch_settings 对齐的三级取值：
/// 本条目 profile（version_profiles）> 全局 launch > 内置默认。
/// </summary>
public static class ModLaunchSettings
{
    public static ResolvedLaunchSettings Resolve(ModConfig cfg, string versionId)
    {
        var gameRoot = cfg.GameRoot;
        var versionDir = Path.Combine(gameRoot, "versions", versionId);
        var keys = new List<string>
        {
            "instance:" + ActiveInstanceId(cfg),
            Path.GetFullPath(versionDir),
            "version:" + versionId,
            Path.GetFullPath(gameRoot),
        };

        JsonObject? profile = null;
        string profileKey = "";
        if (cfg.Root["version_profiles"] is JsonObject profiles)
        {
            foreach (var key in keys)
            {
                if (profiles[key] is JsonObject obj && obj.Count > 0)
                {
                    profile = obj;
                    profileKey = key;
                    break;
                }
            }
        }

        int ReadInt(JsonNode? node, int fallback)
        {
            if (node is null) return fallback;
            try { return node.GetValue<int>(); }
            catch { return fallback; }
        }

        var profileMemory = ReadInt(profile?["memory_mb"], 0);
        var globalMemory = ReadInt(cfg.Root["launch"]?["memory_mb"], 2048);
        var memory = profileMemory > 0 ? profileMemory : globalMemory;
        memory = Math.Clamp(memory, 512, 65536);
        var memorySource = profileMemory > 0 ? "本条目"
            : cfg.Root["launch"]?["memory_mb"] is not null ? "全局设置" : "默认值";

        var profileJava = profile?["java_path"]?.ToString()?.Trim() ?? "";
        var globalJava = cfg.JavaPath.Trim();
        var javaPath = profileJava.Length > 0 ? profileJava : globalJava;
        var javaSource = profileJava.Length > 0 ? "本条目" : globalJava.Length > 0 ? "全局设置" : "自动探测";

        // 初始内存：本条目 > 全局「启动 · 游戏内存」> 0（不传 -Xms）
        var profileXms = ReadInt(profile?["initial_memory_mb"], 0);
        if (profileXms == 0) profileXms = ReadInt(cfg.Root["launch"]?["initial_memory_mb"], 0);
        if (profileXms > 0) profileXms = Math.Clamp(profileXms, 512, Math.Max(512, memory));
        var profileServer = profile?["server"]?.ToString()?.Trim() ?? "";
        if (profileServer.Length == 0 && cfg.Flag(false, "launch", "auto_server"))
            profileServer = cfg.Text("", "launch", "server").Trim();
        // 窗口标题：本条目 > 全局「启动 · 游戏窗口标题」；自定义信息拼在后面
        var profileTitle = profile?["window_title"]?.ToString()?.Trim() ?? "";
        if (profileTitle.Length == 0)
            profileTitle = cfg.Root["launch"]?["window_title"]?.ToString()?.Trim() ?? "";
        var customInfo = cfg.Root["launch"]?["custom_info"]?.ToString()?.Trim() ?? "";
        if (customInfo.Length > 0)
            profileTitle = profileTitle.Length > 0 ? profileTitle + " " + customInfo : customInfo;

        var profileJvm = profile?["jvm_arguments"]?.ToString()?.Trim() ?? "";
        var globalJvm = cfg.JvmArguments.Trim();
        var jvm = profileJvm.Length > 0 ? profileJvm : globalJvm;

        return new ResolvedLaunchSettings(memory, javaPath, jvm, profileKey, memorySource, javaSource,
            profileXms, profileServer, profileTitle);
    }

    public static string ActiveInstanceId(ModConfig cfg)
        => cfg.Root["active_instance_id"]?.ToString() ?? "default";

    /// <summary>自动进入服务器：现代版本用 --quickPlayMultiplayer，旧版本用 --server/--port。</summary>
    public static List<string> QuickPlayArguments(string server, int javaMajor)
    {
        var list = new List<string>();
        var target = (server ?? "").Trim();
        if (target.Length == 0) return list;

        // 允许写成 "host:25565" 或 "host"
        var host = target;
        var port = "";
        var colon = target.LastIndexOf(':');
        if (colon > 0 && colon < target.Length - 1 && target.IndexOf(']') < colon)
        {
            var maybePort = target[(colon + 1)..];
            if (int.TryParse(maybePort, out _))
            {
                host = target[..colon];
                port = maybePort;
            }
        }

        if (javaMajor >= 17)
        {
            list.Add("--quickPlayMultiplayer");
            list.Add(port.Length > 0 ? $"{host}:{port}" : host);
        }
        else
        {
            list.Add("--server");
            list.Add(host);
            if (port.Length > 0)
            {
                list.Add("--port");
                list.Add(port);
            }
        }
        return list;
    }

    public static int LaunchCount(ModConfig cfg, string versionId)
    {
        try
        {
            return cfg.Root["launch_counts"]?[versionId]?.GetValue<int>() ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    public static void BumpLaunchCount(ModConfig cfg, string versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return;
        if (cfg.Root["launch_counts"] is not JsonObject counts)
        {
            counts = new JsonObject();
            cfg.Root["launch_counts"] = counts;
        }
        counts[versionId] = LaunchCount(cfg, versionId) + 1;
    }

    /// <summary>把版本级设置写进 version_profiles（键用版本目录绝对路径）。</summary>
    public static void SaveProfile(ModConfig cfg, string versionId, int memoryMb, string javaPath, string jvmArgs,
        int initialMemoryMb = 0, string server = "", string windowTitle = "")
    {
        var key = Path.GetFullPath(Path.Combine(cfg.GameRoot, "versions", versionId));
        if (cfg.Root["version_profiles"] is not JsonObject profiles)
        {
            profiles = new JsonObject();
            cfg.Root["version_profiles"] = profiles;
        }

        var obj = profiles[key] as JsonObject ?? new JsonObject();
        obj["memory_mb"] = Math.Clamp(memoryMb, 512, 65536);
        obj["java_path"] = javaPath?.Trim() ?? "";
        obj["jvm_arguments"] = jvmArgs?.Trim() ?? "";
        obj["initial_memory_mb"] = Math.Clamp(initialMemoryMb, 0, Math.Max(0, Math.Clamp(memoryMb, 512, 65536)));
        obj["server"] = server?.Trim() ?? "";
        obj["window_title"] = windowTitle?.Trim() ?? "";
        profiles[key] = obj;
        cfg.Save();
    }
}
