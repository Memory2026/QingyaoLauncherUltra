using System;
using System.Collections.Generic;
using System.Linq;

namespace Qingyao;

/// <summary>
/// 下载源：Mojang 官方直连，或 PCL 同款的 BMCLAPI 国内镜像。
/// 选镜像时把清单、版本 json、客户端 jar、依赖库、资源对象、Fabric 元数据/maven 的地址
/// 统一改写到 bmclapi2.bangbang93.com（路径原样保留，镜像侧是对称的）。
/// </summary>
public static class ModMirror
{
    public sealed record MirrorSource(string Id, string Title, string Hint);

    public const string MojangId = "mojang";
    public const string BmclApiId = "bmclapi";
    public const string BmclApi = "https://bmclapi2.bangbang93.com";

    public static readonly MirrorSource[] Sources =
    {
        new(MojangId, "Mojang 官方源", "官方直连，海外服务器"),
        new(BmclApiId, "BMCLAPI 国内镜像", "国内加速，PCL 同款镜像"),
    };

    /// <summary>官方地址 → 镜像地址（选镜像时按顺序前缀替换）。</summary>
    private static readonly (string From, string To)[] Routes =
    {
        ("https://launchermeta.mojang.com", BmclApi),
        ("https://piston-meta.mojang.com", BmclApi),
        ("https://piston-data.mojang.com", BmclApi),
        ("https://launcher.mojang.com", BmclApi),
        ("https://libraries.minecraft.net", BmclApi + "/maven"),
        ("https://resources.download.minecraft.net", BmclApi + "/assets"),
        ("https://meta.fabricmc.net", BmclApi + "/fabric-meta"),
        ("https://maven.fabricmc.net", BmclApi + "/maven"),
        ("https://maven.minecraftforge.net", BmclApi + "/maven"),
        ("https://files.minecraftforge.net/maven", BmclApi + "/maven"),
    };

    private static string _id = MojangId;

    /// <summary>当前下载源 id（mozang / bmclapi），首次访问时从配置里读。</summary>
    public static string Id
    {
        get
        {
            if (!_loaded)
            {
                _loaded = true;
                var saved = ModConfig.Shared.DownloadSource;
                if (Sources.Any(s => s.Id == saved)) _id = saved;
            }
            return _id;
        }
    }

    private static bool _loaded;

    public static bool IsMirror => Id == BmclApiId;

    public static string Title => Sources.FirstOrDefault(s => s.Id == Id)?.Title ?? Sources[0].Title;

    /// <summary>切换下载源并落地到配置。</summary>
    public static void Set(string id)
    {
        if (!Sources.Any(s => s.Id == id)) return;
        _loaded = true;
        _id = id;
        ModConfig.Shared.DownloadSource = id;
        ModConfig.Shared.Save();
    }

    /// <summary>按当前下载源改写一个下载地址；镜像未启用或地址为空时原样返回。</summary>
    public static string Url(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !IsMirror) return url ?? "";
        foreach (var (from, to) in Routes)
        {
            if (url.StartsWith(from, StringComparison.OrdinalIgnoreCase))
                return to + url[from.Length..];
        }
        return url;
    }
}
