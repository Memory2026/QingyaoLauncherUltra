using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace Qingyao;

public sealed record LaunchPlan(
    string JavaExe,
    List<string> Arguments,
    string WorkDir,
    string VersionId,
    string Summary);

/// <summary>
/// 原版启动命令构造：按版本 json 的 arguments（或 1.12 及以前的 minecraftArguments）
/// 做规则求值与变量替换，拼出 java 命令行。
/// </summary>
public static class ModLaunchBuilder
{
    public static async Task<LaunchPlan> BuildAsync(
        ModVersion repo,
        string gameRoot,
        string versionId,
        string username,
        string uuid,
        int memoryMb,
        string javaExe,
        string extraJvmArguments = "",
        string accessToken = "0",
        string userType = "legacy",
        string xuid = "0",
        IReadOnlyList<string>? preJvmArguments = null,
        int initialMemoryMb = 0,
        string windowTitle = "",
        IReadOnlyList<string>? extraGameArguments = null,
        string? instanceDir = null)
    {
        // PCL 的版本隔离：游戏读写的目录是 versions/<版本>，公共库仍在 gameRoot
        var gameDir = string.IsNullOrWhiteSpace(instanceDir) ? gameRoot : instanceDir!.Trim();
        Directory.CreateDirectory(gameDir);
        var detail = await repo.LoadDetailAsync(gameRoot, versionId).ConfigureAwait(false);
        var (versionsDir, librariesDir, assetsDir, _) = ModVersion.Dirs(gameRoot);
        var versionDir = Path.Combine(versionsDir, detail.VersionDirName);
        var nativesDir = Path.Combine(versionDir, "natives");
        Directory.CreateDirectory(nativesDir);
        Directory.CreateDirectory(assetsDir);

        var features = new FeatureSet();
        var classpath = new List<string>();
        foreach (var lib in detail.Libraries)
        {
            if (!RuleEvaluator.Allowed(lib.Rules, features)) continue;
            string path;
            if (lib.Artifact is not null)
            {
                var rel = string.IsNullOrEmpty(lib.Artifact.Path)
                    ? Path.Combine(lib.MavenPath)
                    : lib.Artifact.Path.Replace('/', Path.DirectorySeparatorChar);
                path = Path.Combine(librariesDir, rel);
            }
            else
            {
                var maven = lib.MavenPath;
                if (maven.Length != 4) continue;
                path = Path.Combine(librariesDir, Path.Combine(maven));
            }

            if (File.Exists(path)) classpath.Add(path);
        }

        // 客户端 jar（继承版本自己没有 jar，沿 inheritsFrom 到父版本目录里取）
        var clientJar = ModVersion.ResolveClientJar(gameRoot, versionId)
                        ?? ModVersion.ResolveClientJar(gameRoot, detail.VersionDirName)
                        ?? Path.Combine(versionDir, detail.VersionDirName + ".jar");
        if (File.Exists(clientJar)) classpath.Add(clientJar);

        if (classpath.Count == 0)
            throw new InvalidOperationException("没有找到任何依赖库：请先在「游戏版本下载」里安装这个版本。");

        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["auth_player_name"] = username,
            ["version_name"] = string.IsNullOrWhiteSpace(windowTitle) ? versionId : windowTitle.Trim(),
            ["game_directory"] = gameDir,
            ["assets_root"] = assetsDir,
            ["game_assets"] = Path.Combine(assetsDir, "virtual", "legacy"),
            ["assets_index_name"] = detail.AssetsIndexId,
            ["auth_uuid"] = uuid,
            ["auth_access_token"] = string.IsNullOrEmpty(accessToken) ? "0" : accessToken,
            ["auth_session"] = string.IsNullOrEmpty(accessToken) ? "0" : $"token:{accessToken}:{uuid}",
            ["clientid"] = "qingyao",
            ["auth_xuid"] = string.IsNullOrEmpty(xuid) ? "0" : xuid,
            ["user_type"] = userType,
            ["user_properties"] = "{}",
            ["version_type"] = detail.Type,
            ["natives_directory"] = nativesDir,
            ["launcher_name"] = ModBase.AppName,
            ["launcher_version"] = ModBase.AppVersion,
            ["classpath"] = string.Join(Path.PathSeparator, classpath),
            ["classpath_separator"] = Path.PathSeparator.ToString(),
            ["library_directory"] = librariesDir,
            ["resolution_width"] = "854",
            ["resolution_height"] = "480",
        };

        var jvm = new List<string>();
        if (detail.JvmArguments.Count > 0)
        {
            jvm.AddRange(ExpandArguments(detail.JvmArguments, features));
        }
        else
        {
            jvm.Add("-Djava.library.path=${natives_directory}");
            jvm.Add("-cp");
            jvm.Add("${classpath}");
        }

        jvm = jvm.Select(a => Substitute(a, variables)).ToList();

        // NeoForge / Forge 用 -DignoreList 告诉 BootstrapLauncher「哪些 classpath 上的 jar 不要
        // 转成模块」。整合包（inheritsFrom 父版本）里这句写的是 ${version_name}.jar，展开后
        // 是实例名，而真正挂在 classpath 末尾的是父版本的 1.21.1.jar，于是原版 jar 被当成
        // 额外模块加载，和 NeoForge 的 minecraft 模块导出同一个包，直接
        // 「Modules minecraft and _1._21._1 export package net.minecraft.client」崩掉。
        // 这里把真实客户端 jar 的文件名补进 ignoreList，跟官方启动器/PCL 的效果一致。
        var jarName = Path.GetFileName(clientJar);
        for (var i = 0; i < jvm.Count; i++)
        {
            if (!jvm[i].StartsWith("-DignoreList=", StringComparison.Ordinal)) continue;
            var items = jvm[i].Substring("-DignoreList=".Length)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            if (!items.Any(x => x.Equals(jarName, StringComparison.OrdinalIgnoreCase)))
                items.Add(jarName);
            jvm[i] = "-DignoreList=" + string.Join(',', items);
        }

        // 内存参数放在最前面（-XstartOnFirstThread 之后仍有效）
        jvm.Insert(0, $"-Xmx{memoryMb}m");
        var xms = initialMemoryMb > 0 ? Math.Clamp(initialMemoryMb, 512, memoryMb) : Math.Max(512, memoryMb / 2);
        jvm.Insert(0, $"-Xms{xms}m");

        if (!string.IsNullOrWhiteSpace(extraJvmArguments))
        {
            foreach (var part in extraJvmArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                jvm.Insert(2, part);
        }

        // 外置登录：-javaagent:authlib-injector.jar=<API Root>
        if (preJvmArguments is { Count: > 0 })
        {
            foreach (var part in preJvmArguments)
                jvm.Insert(2, part);
        }

        // 日志配置
        if (detail.Logging is { Argument.Length: > 0 } logging && !string.IsNullOrEmpty(logging.FileId))
        {
            var logPath = Path.Combine(assetsDir, "log_configs", logging.FileId);
            if (File.Exists(logPath))
            {
                variables["path"] = logPath;
                var arg = Substitute(logging.Argument, variables);
                if (!jvm.Any(a => a.StartsWith("-Dlog4j.configurationFile", StringComparison.Ordinal)))
                    jvm.Add(arg);
            }
        }

        List<string> gameArgs;
        if (detail.HasModernArguments)
        {
            gameArgs = ExpandArguments(detail.GameArguments, features)
                .Select(a => Substitute(a, variables))
                .ToList();
        }
        else
        {
            gameArgs = (detail.LegacyArguments ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(a => Substitute(a, variables))
                .ToList();
            if (gameArgs.Count == 0)
            {
                gameArgs = new List<string>
                {
                    "--username", username, "--version", versionId,
                    "--gameDir", gameDir, "--assetsDir", assetsDir,
                    "--assetIndex", detail.AssetsIndexId, "--uuid", uuid,
                    "--accessToken", string.IsNullOrEmpty(accessToken) ? "0" : accessToken,
                    "--userType", userType,
                };
            }
        }

        var args = new List<string>(jvm);
        if (OperatingSystem.IsMacOS() && !args.Contains("-XstartOnFirstThread"))
            args.Insert(0, "-XstartOnFirstThread");
        args.Add(detail.MainClass);
        args.AddRange(gameArgs);
        if (extraGameArguments is { Count: > 0 })
            args.AddRange(extraGameArguments);

        var summary = $"Java {javaExe}\n内存 -Xmx{memoryMb}m\n库 {classpath.Count} 个\n主类 {detail.MainClass}";
        return new LaunchPlan(javaExe, args, gameDir, versionId, summary);
    }

    private static IEnumerable<string> ExpandArguments(JsonArray array, FeatureSet features)
    {
        foreach (var node in array)
        {
            if (node is JsonValue value)
            {
                var text = value.ToString();
                if (!string.IsNullOrEmpty(text)) yield return text;
                continue;
            }

            if (node is not JsonObject obj) continue;
            if (!RuleEvaluator.Allowed(obj["rules"] as JsonArray, features)) continue;
            switch (obj["value"])
            {
                case JsonValue single:
                    yield return single.ToString();
                    break;
                case JsonArray many:
                    foreach (var item in many)
                    {
                        var text = item?.ToString();
                        if (!string.IsNullOrEmpty(text)) yield return text!;
                    }
                    break;
            }
        }
    }

    private static string Substitute(string input, IReadOnlyDictionary<string, string> variables)
    {
        if (!input.Contains("${")) return input;
        var result = input;
        foreach (var kv in variables)
        {
            var token = "${" + kv.Key + "}";
            if (result.Contains(token)) result = result.Replace(token, kv.Value);
        }
        return result;
    }
}
