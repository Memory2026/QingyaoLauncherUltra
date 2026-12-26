using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Qingyao.Minecraft;

namespace Qingyao.Core;

public sealed record ResolvedLaunchSettings(
    int MemoryMb,
    string JavaPath,
    string JvmArguments,
    string ProfileKey,
    string MemorySource,
    string JavaSource);

/// <summary>
/// 与 Python 版 LaunchProfile.resolve_launch_settings 对齐的三级取值：
/// 本条目 profile（version_profiles）> 全局 launch > 内置默认。
/// </summary>
public static class LaunchSettingsResolver
{
    public static ResolvedLaunchSettings Resolve(ConfigStore cfg, string versionId)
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

        var profileJvm = profile?["jvm_arguments"]?.ToString()?.Trim() ?? "";
        var globalJvm = cfg.JvmArguments.Trim();
        var jvm = profileJvm.Length > 0 ? profileJvm : globalJvm;

        return new ResolvedLaunchSettings(memory, javaPath, jvm, profileKey, memorySource, javaSource);
    }

    public static string ActiveInstanceId(ConfigStore cfg)
        => cfg.Root["active_instance_id"]?.ToString() ?? "default";

    /// <summary>把版本级设置写进 version_profiles（键用版本目录绝对路径）。</summary>
    public static void SaveProfile(ConfigStore cfg, string versionId, int memoryMb, string javaPath, string jvmArgs)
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
        profiles[key] = obj;
        cfg.Save();
    }
}
