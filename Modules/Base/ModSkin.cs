using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Qingyao;

/// <summary>
/// 账户头像：把玩家皮肤（64×64 或 64×32）的头部 8×8 放大成一块像素头像。
/// 正版账户从档案接口拿皮肤地址并缓存进配置，离线/外置账户拿不到皮肤时退回占位图。
/// </summary>
public static class ModSkin
{
    private static readonly Dictionary<string, Bitmap?> HeadCache = new();
    private const int SrcSize = 64;

    /// <summary>离线账户没有自带皮肤时，按名字去公共皮肤站（LittleSkin）找它上传的皮肤。</summary>
    private const string PublicSkinRoot = "https://littleskin.cn";

    /// <summary>直接取某个账户的头像：正版走 Mojang 档案，外置走它自己的认证服务器，离线先走公共皮肤站。</summary>
    public static async Task<Bitmap?> ResolveHeadAsync(HttpClient http, ModConfig cfg, AccountInfo account, CancellationToken ct = default)
    {
        var skinUrl = await ResolveSkinUrlAsync(http, cfg, account, ct).ConfigureAwait(false);
        return await LoadHeadAsync(http, skinUrl, ct).ConfigureAwait(false);
    }

    /// <summary>查皮肤地址：优先用配置里的缓存，其次按账户类型去对应服务器问一次并写回缓存。</summary>
    public static async Task<string> ResolveSkinUrlAsync(HttpClient http, ModConfig cfg, AccountInfo account, CancellationToken ct = default)
    {
        var cached = cfg.AccountSkinUrl(account.Id);
        if (!string.IsNullOrWhiteSpace(cached)) return cached;

        switch (account.Mode)
        {
            case "msa":
                return await ResolveMojangSkinAsync(http, cfg, account, ct).ConfigureAwait(false);
            case "external":
            {
                var root = cfg.AccountApiRoot(account.Id);
                var url = await CslSkinAsync(http, root, account.Name, "classic", ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(url))
                    url = await YggdrasilSkinAsync(http, root, account.Uuid, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(url))
                    url = await PublicSkinAsync(http, account.Name, "classic", ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(url)) cfg.SetAccountSkin(account.Id, url, "classic");
                return url;
            }
            default:
            {
                // 离线账户：按名字去公共皮肤站（LittleSkin）找它上传的皮肤
                var url = await PublicSkinAsync(http, account.Name, "classic", ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(url)) cfg.SetAccountSkin(account.Id, url, "classic");
                return url;
            }
        }
    }

    /// <summary>正版账户：问一次 Mojang 档案接口拿皮肤地址。</summary>
    private static async Task<string> ResolveMojangSkinAsync(HttpClient http, ModConfig cfg, AccountInfo account, CancellationToken ct)
    {
        var cred = cfg.Credential(account.Id);
        if (cred is null || string.IsNullOrWhiteSpace(cred.AccessToken)) return "";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cred.AccessToken);
            using var resp = await http.SendAsync(request, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return "";
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var json = JsonNode.Parse(text);
            var skins = json?["skins"] as JsonArray;
            if (skins is null || skins.Count == 0) return "";
            var first = skins[0];
            var url = first?["url"]?.ToString() ?? "";
            var model = first?["variant"]?.ToString() ?? "CLASSIC";
            if (string.IsNullOrWhiteSpace(url)) return "";
            cfg.SetAccountSkin(account.Id, url, model.Equals("SLIM", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic");
            return url;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// 从 Yggdrasil（authlib-injector）服务器读皮肤地址：profile 的 textures 属性里取 SKIN.url。
    /// LittleSkin、Blessing Skin 这类皮肤站都用这套接口。
    /// </summary>
    private static async Task<string> YggdrasilSkinAsync(HttpClient http, string apiRoot, string uuid, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiRoot) || string.IsNullOrWhiteSpace(uuid)) return "";
        try
        {
            var root = apiRoot.TrimEnd('/');
            var id = uuid.Replace("-", "");
            var url = $"{root}/sessionserver/session/minecraft/profile/{id}?unsigned=false";
            using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return "";
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var props = JsonNode.Parse(text)?["properties"] as JsonArray;
            if (props is null) return "";

            foreach (var node in props)
            {
                if (!string.Equals(node?["name"]?.ToString(), "textures", StringComparison.OrdinalIgnoreCase)) continue;
                var b64 = node?["value"]?.ToString() ?? "";
                if (b64.Length == 0) continue;
                var padded = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
                var raw = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(padded));
                var skin = JsonNode.Parse(raw)?["textures"]?["SKIN"]?["url"]?.ToString() ?? "";
                if (!string.IsNullOrWhiteSpace(skin)) return skin;
            }
            return "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>按 Yggdrasil 角色（认证服务器 API Root + 角色 UUID）取皮肤头部头像；取不到返回 null。</summary>
    public static async Task<Bitmap?> ResolveYggdrasilHeadAsync(
        HttpClient http, string apiRoot, string uuid, CancellationToken ct = default)
    {
        try
        {
            var skinUrl = await YggdrasilSkinAsync(http, apiRoot, uuid, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(skinUrl)) return null;
            return await LoadHeadAsync(http, skinUrl, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 皮肤站的 csl 接口（Blessing Skin / LittleSkin 通用）：{站点}/csl/{名字}.json 返回各模型皮肤 hash，
    /// 皮肤图在 {站点}/textures/{hash}。
    /// </summary>
    private static async Task<string> CslSkinAsync(HttpClient http, string siteRoot, string name, string model, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(siteRoot) || string.IsNullOrWhiteSpace(name)) return "";
        try
        {
            // api_root 常带 /api/yggdrasil 后缀，csl 在站点根上
            var root = siteRoot.TrimEnd('/');
            var idx = root.IndexOf("/api/", StringComparison.OrdinalIgnoreCase);
            var origin = idx > 0 ? root[..idx] : root;
            var url = $"{origin}/csl/{Uri.EscapeDataString(name)}.json";
            using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return "";
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var skins = JsonNode.Parse(text)?["skins"] as JsonObject;
            if (skins is null || skins.Count == 0) return "";

            var want = string.Equals(model, "slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "default";
            var hash = skins[want]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(hash))
            {
                foreach (var pair in skins)
                {
                    hash = pair.Value?.ToString() ?? "";
                    if (!string.IsNullOrWhiteSpace(hash)) break;
                }
            }
            if (string.IsNullOrWhiteSpace(hash)) return "";
            return $"{origin}/textures/{hash}";
        }
        catch
        {
            return "";
        }
    }

    private static Task<string> PublicSkinAsync(HttpClient http, string name, string model, CancellationToken ct)
        => CslSkinAsync(http, PublicSkinRoot, name, model, ct);

    /// <summary>按皮肤地址取头像位图（8×8 像素，交给界面按最近邻放大）。</summary>
    public static async Task<Bitmap?> LoadHeadAsync(HttpClient http, string skinUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(skinUrl)) return null;
        lock (HeadCache)
        {
            if (HeadCache.TryGetValue(skinUrl, out var hit)) return hit;
        }

        Bitmap? head = null;
        try
        {
            var bytes = await http.GetByteArrayAsync(Normalize(skinUrl), ct).ConfigureAwait(false);
            head = BuildHead(bytes);
        }
        catch
        {
            head = null;
        }

        lock (HeadCache) HeadCache[skinUrl] = head;
        return head;
    }

    /// <summary>皮肤 PNG → 8×8 头部（脸 + 帽子层叠上去），每个像素 4 字节 BGRA 预乘。</summary>
    public static Bitmap? BuildHead(byte[] png)
    {
        try
        {
            using var ms = new MemoryStream(png);
            using var src = new Bitmap(ms);
            var size = src.PixelSize;
            // 皮肤可能是 64、128 或 256 宽（皮肤站常给 256 的放大图），按倍数换算脸部像素坐标
            if (size.Width < SrcSize || size.Height < SrcSize / 2) return null;
            var k = Math.Max(1, size.Width / SrcSize);

            var stride = size.Width * 4;
            var buffer = new byte[stride * size.Height];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(buffer, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                src.CopyPixels(new PixelRect(0, 0, size.Width, size.Height), handle.AddrOfPinnedObject(), buffer.Length, stride);
            }
            finally
            {
                handle.Free();
            }

            var headData = new byte[8 * 8 * 4];
            // 不同解码器给的通道顺序/预乘状态不一样：统一按 premultiplied BGRA 读，否则蓝红会互换
            var rgba = src.Format == PixelFormat.Rgba8888;
            var unpremul = src.AlphaFormat == AlphaFormat.Unpremul;
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    ReadPixel(buffer, stride, (8 + x) * k, (8 + y) * k, rgba, unpremul, out var fr, out var fg, out var fb, out _);
                    ReadPixel(buffer, stride, (40 + x) * k, (8 + y) * k, rgba, unpremul, out var hr, out var hg, out var hb, out var ha);
                    // 帽子层压在脸上（premultiplied over）：out = 帽子 + 脸 × (1 − 帽子 alpha)
                    var o = (y * 8 + x) * 4;
                    if (ha > 0)
                    {
                        headData[o] = (byte)Math.Min(255, hb + fb * (255 - ha) / 255);
                        headData[o + 1] = (byte)Math.Min(255, hg + fg * (255 - ha) / 255);
                        headData[o + 2] = (byte)Math.Min(255, hr + fr * (255 - ha) / 255);
                    }
                    else
                    {
                        headData[o] = fb;
                        headData[o + 1] = fg;
                        headData[o + 2] = fr;
                    }
                    headData[o + 3] = 255;
                }
            }

            var head = new WriteableBitmap(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = head.Lock())
            {
                for (var y = 0; y < 8; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(headData, y * 32, fb.Address + y * fb.RowBytes, 32);
                }
            }
            return head;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读一个像素并归一化成 premultiplied RGB（源图是 RGBA 或非预乘时先换算）。</summary>
    private static void ReadPixel(byte[] buffer, int stride, int x, int y, bool rgba, bool unpremul,
        out byte r, out byte g, out byte b, out byte a)
    {
        var i = y * stride + x * 4;
        var c0 = buffer[i];
        var c1 = buffer[i + 1];
        var c2 = buffer[i + 2];
        a = buffer[i + 3];
        r = rgba ? c0 : c2;
        g = c1;
        b = rgba ? c2 : c0;
        if (unpremul && a != 255)
        {
            r = (byte)(r * a / 255);
            g = (byte)(g * a / 255);
            b = (byte)(b * a / 255);
        }
    }

    private static string Normalize(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? "https://" + url[7..]
            : url;
}
