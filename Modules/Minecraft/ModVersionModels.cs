using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Qingyao;

/// <summary>版本清单（version_manifest_v2.json）里的一条。</summary>
public sealed class ManifestVersion
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string Url { get; init; } = "";
    public string ReleaseTime { get; init; } = "";

    /// <summary>清单里是 ISO 时间戳，界面只显示日期。</summary>
    public string ReleaseDate =>
        DateTime.TryParse(ReleaseTime, out var t) ? t.ToLocalTime().ToString("yyyy-MM-dd") : ReleaseTime;
    public string Time { get; init; } = "";
    public string Sha1 { get; init; } = "";

    public string TypeLabel => Type switch
    {
        "release" => "正式版",
        "snapshot" => "快照",
        "old_beta" => "远古 Beta",
        "old_alpha" => "远古 Alpha",
        _ => Type,
    };
}

public sealed class DownloadArtifact
{
    public string Path { get; init; } = "";
    public string Url { get; init; } = "";
    public string Sha1 { get; init; } = "";
    public long Size { get; init; }

    public static DownloadArtifact? FromNode(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        var url = obj["url"]?.ToString() ?? "";
        if (string.IsNullOrEmpty(url)) return null;
        return new DownloadArtifact
        {
            Path = obj["path"]?.ToString() ?? "",
            Url = url,
            Sha1 = obj["sha1"]?.ToString() ?? "",
            Size = obj["size"]?.GetValue<long>() ?? 0,
        };
    }
}

public sealed class LibraryEntry
{
    public string Name { get; init; } = "";
    public JsonArray? Rules { get; init; }
    public DownloadArtifact? Artifact { get; init; }
    /// <summary>1.8 时代的老式 natives 映射：os 名 → classifier。</summary>
    public Dictionary<string, string>? Natives { get; init; }
    /// <summary>老式 natives jar 的下载信息（按 classifier 索引）。</summary>
    public Dictionary<string, DownloadArtifact>? Classifiers { get; init; }

    public string[] MavenPath
    {
        get
        {
            // group:artifact:version[:classifier][@ext]
            var raw = Name;
            var ext = "jar";
            var at = raw.IndexOf('@');
            if (at >= 0)
            {
                ext = raw[(at + 1)..];
                raw = raw[..at];
            }

            var parts = raw.Split(':');
            if (parts.Length < 3) return Array.Empty<string>();
            var group = parts[0].Replace('.', '/');
            var artifact = parts[1];
            var version = parts[2];
            var classifier = parts.Length > 3 ? parts[3] : "";
            var file = classifier.Length > 0
                ? $"{artifact}-{version}-{classifier}.{ext}"
                : $"{artifact}-{version}.{ext}";
            return new[] { group, artifact, version, file };
        }
    }
}

public sealed class LoggingConfig
{
    public string Argument { get; init; } = "";
    public string FileId { get; init; } = "";
    public string FileUrl { get; init; } = "";
    public string FileSha1 { get; init; } = "";
}

/// <summary>合并 inheritsFrom 之后的版本定义。</summary>
public sealed class VersionDetail
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "release";
    public string MainClass { get; set; } = "net.minecraft.client.main.Main";
    public string AssetsIndexId { get; set; } = "legacy";
    public string AssetsIndexUrl { get; set; } = "";
    public string AssetsIndexSha1 { get; set; } = "";
    public DownloadArtifact? Client { get; set; }
    public int JavaMajor { get; set; } = 8;
    public string JavaComponent { get; set; } = "";
    public List<LibraryEntry> Libraries { get; } = new();
    public JsonArray GameArguments { get; } = new();
    public JsonArray JvmArguments { get; } = new();
    public string LegacyArguments { get; set; } = "";
    public LoggingConfig? Logging { get; set; }
    public string JsonPath { get; set; } = "";
    /// <summary>该版本定义所在的目录名（客户端 jar 与 natives 都放在这里）。</summary>
    public string VersionDirName { get; set; } = "";
    public int MinimumLauncherVersion { get; set; }

    public bool HasModernArguments => GameArguments.Count > 0 || JvmArguments.Count > 0;
}

/// <summary>本机已安装的版本（versions 下存在可用的 json）。</summary>
public sealed class LocalVersion
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string JsonPath { get; init; } = "";
    public string Dir { get; init; } = "";
    public bool HasClientJar { get; init; }
    /// <summary>加载器种类：none / fabric / forge / neoforge / optifine。图标按它取，跟下载页保持一致。</summary>
    public string Loader { get; init; } = "none";
    public bool Broken { get; init; }
    public string Note { get; init; } = "";
}
