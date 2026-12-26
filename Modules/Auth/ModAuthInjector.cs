using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

/// <summary>authlib-injector 的下载与定位：外置登录启动时必须挂 -javaagent。</summary>
public static class ModAuthInjector
{
    private const string LatestUrl = "https://authlib-injector.yushi.moe/artifact/latest.json";

    /// <summary>返回可用的 authlib-injector jar 路径；不存在则自动下载到游戏目录。</summary>
    public static async Task<string> EnsureAsync(
        HttpClient http, string gameRoot, Action<string>? log, CancellationToken ct)
    {
        var dir = gameRoot;
        System.IO.Directory.CreateDirectory(dir);

        // 已经在游戏目录里放了就直接用
        foreach (var existing in System.IO.Directory.GetFiles(dir, "authlib-injector*.jar"))
        {
            if (new System.IO.FileInfo(existing).Length > 50 * 1024) return existing;
        }

        var target = System.IO.Path.Combine(dir, "authlib-injector.jar");
        if (System.IO.File.Exists(target) && new System.IO.FileInfo(target).Length > 50 * 1024)
            return target;

        log?.Invoke("正在下载 authlib-injector（外置登录必需）…");
        using var metaResp = await http.GetAsync(LatestUrl, ct).ConfigureAwait(false);
        metaResp.EnsureSuccessStatusCode();
        var metaText = await metaResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var meta = JsonNode.Parse(metaText) ?? throw new InvalidOperationException("authlib-injector 版本信息无法解析。");
        var version = meta["version"]?.ToString() ?? "";
        var downloadUrl = meta["download_url"]?.ToString() ?? "";
        var sha256 = meta["checksums"]?["sha256"]?.ToString() ?? "";
        if (downloadUrl.Length == 0) throw new InvalidOperationException("authlib-injector 下载地址为空。");

        var bytes = await http.GetByteArrayAsync(downloadUrl, ct).ConfigureAwait(false);
        if (bytes.Length < 50 * 1024) throw new InvalidOperationException("authlib-injector 下载不完整。");
        if (sha256.Length > 0)
        {
            var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("authlib-injector 校验失败（SHA-256 不匹配）。");
        }

        var tmp = target + ".tmp";
        await System.IO.File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
        System.IO.File.Move(tmp, target, overwrite: true);
        log?.Invoke($"authlib-injector {version} 已保存到 {target}");
        return target;
    }
}
