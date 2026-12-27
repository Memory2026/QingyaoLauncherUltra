using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

public sealed record DeviceCodeInfo(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    int Interval,
    int ExpiresIn);

public sealed record MicrosoftAccount(
    string Name,
    string Uuid,
    string AccessToken,
    string RefreshToken,
    long ExpiresAtUnix,
    string Xuid);

/// <summary>
/// 微软正版登录：设备码流程（和官方启动器一样，在 microsoft.com/link 输入代码）。
/// 链路：Live 设备码 → Xbox Live → XSTS → Minecraft 服务 → 玩家档案。
/// </summary>
public static class ModAuthMs
{
    /// <summary>官方启动器公开的客户端 ID，无需自己注册 Azure 应用。</summary>
    public const string DefaultClientId = "00000000402b5328";

    private const string Scope = "service::user.auth.xboxlive.com::MBI_SSL";
    private const string DeviceEndpoint = "https://login.live.com/oauth20_connect.srf";
    private const string TokenEndpoint = "https://login.live.com/oauth20_token.srf";
    private const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";

    public static async Task<DeviceCodeInfo> RequestDeviceCodeAsync(
        HttpClient http, string clientId, CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["scope"] = Scope,
            ["response_type"] = "device_code",
        });
        using var resp = await http.PostAsync(DeviceEndpoint, form, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"申请设备码失败（HTTP {(int)resp.StatusCode}）：{Short(text)}");

        var node = JsonNode.Parse(text) ?? throw new InvalidOperationException("微软返回的设备码无法解析。");
        return new DeviceCodeInfo(
            node["device_code"]?.ToString() ?? "",
            node["user_code"]?.ToString() ?? "",
            node["verification_uri"]?.ToString() ?? "https://microsoft.com/link",
            int.TryParse(node["interval"]?.ToString(), out var interval) ? interval : 5,
            int.TryParse(node["expires_in"]?.ToString(), out var expires) ? expires : 900);
    }

    /// <summary>
    /// 登录网页地址：在 verification_uri 后面挂 otc=授权码，微软页面会直接把码填进输入框
    /// （实测 https://www.microsoft.com/link?otc=XXXX 打开后输入框里已经是这个码）。
    /// </summary>
    public static string DeviceCodeUrl(DeviceCodeInfo? code)
    {
        const string fallback = "https://www.microsoft.com/link";
        var uri = string.IsNullOrEmpty(code?.VerificationUri) ? fallback : code!.VerificationUri;
        if (string.IsNullOrEmpty(code?.UserCode)) return uri;
        var separator = uri.Contains('?') ? '&' : '?';
        return $"{uri}{separator}otc={Uri.EscapeDataString(code!.UserCode)}";
    }

    /// <summary>轮询授权结果，成功返回令牌；用户取消返回 null。</summary>
    public static async Task<(string AccessToken, string RefreshToken, int ExpiresIn)?> PollForTokenAsync(
        HttpClient http, string clientId, DeviceCodeInfo code,
        Action<string>? progress, CancellationToken ct)
    {
        var interval = Math.Max(1, code.Interval);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, code.ExpiresIn));
        var pendingRounds = 0;

        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
            pendingRounds++;
            if (pendingRounds % 6 == 0) progress?.Invoke("还在等你完成微软页面上的授权…");

            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["device_code"] = code.DeviceCode,
                ["grant_type"] = DeviceGrant,
                ["scope"] = Scope,
            });
            using var resp = await http.PostAsync(TokenEndpoint, form, ct).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            JsonNode? node = null;
            try { node = JsonNode.Parse(text); } catch { /* 忽略非 JSON 响应 */ }

            if (resp.IsSuccessStatusCode && node is not null)
            {
                var access = node["access_token"]?.ToString() ?? "";
                var refresh = node["refresh_token"]?.ToString() ?? "";
                if (access.Length == 0) throw new InvalidOperationException("微软没有返回访问令牌。");
                return (access, refresh, int.TryParse(node["expires_in"]?.ToString(), out var exp) ? exp : 3600);
            }

            var error = node?["error"]?.ToString() ?? "";
            switch (error)
            {
                case "authorization_pending":
                    continue;
                case "slow_down":
                    interval += 5;
                    continue;
                case "expired_token":
                    throw new InvalidOperationException("设备码已过期，请重新登录。");
                case "authorization_declined":
                case "access_denied":
                    return null;
                default:
                    var desc = node?["error_description"]?.ToString() ?? Short(text);
                    if (error.Length == 0 && resp.StatusCode == System.Net.HttpStatusCode.BadRequest) continue;
                    throw new InvalidOperationException($"微软授权失败：{desc}");
            }
        }

        throw new InvalidOperationException("等待超时，设备码已过期，请重新登录。");
    }

    /// <summary>用 Live 访问令牌换取 Xbox / Minecraft 令牌并读取玩家档案。</summary>
    public static async Task<MicrosoftAccount> AuthenticateMinecraftAsync(
        HttpClient http, string msaAccessToken, string refreshToken,
        Action<string>? progress, CancellationToken ct)
    {
        progress?.Invoke("正在登录 Xbox Live…");
        var (xblToken, xblUhs, xblXid) = await XboxLiveAsync(http, msaAccessToken, ct).ConfigureAwait(false);

        progress?.Invoke("正在获取 XSTS 授权…");
        var (xstsToken, xstsUhs) = await XstsAsync(http, xblToken, ct).ConfigureAwait(false);
        var uhs = string.IsNullOrEmpty(xstsUhs) ? xblUhs : xstsUhs;

        progress?.Invoke("正在登录 Minecraft 服务…");
        var mcToken = await MinecraftLoginAsync(http, $"XBL3.0 x={uhs};{xstsToken}", ct).ConfigureAwait(false);

        progress?.Invoke("正在读取玩家档案…");
        var (name, uuid) = await MinecraftProfileAsync(http, mcToken, ct).ConfigureAwait(false);

        var xuid = string.IsNullOrEmpty(xblXid) ? "0" : xblXid;
        var expiresAt = DateTimeOffset.UtcNow.AddSeconds(3500).ToUnixTimeSeconds();
        return new MicrosoftAccount(name, uuid, mcToken, refreshToken, expiresAt, xuid);
    }

    public static async Task<(string AccessToken, string RefreshToken, int ExpiresIn)> RefreshAsync(
        HttpClient http, string clientId, string refreshToken, CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
            ["scope"] = Scope,
        });
        using var resp = await http.PostAsync(TokenEndpoint, form, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var node = TryParse(text);
            throw new InvalidOperationException($"刷新微软令牌失败：{node?["error"]?.ToString() ?? Short(text)}");
        }

        var json = TryParse(text) ?? throw new InvalidOperationException("刷新微软令牌失败：返回内容无法解析。");
        return (
            json["access_token"]?.ToString() ?? "",
            json["refresh_token"]?.ToString() ?? refreshToken,
            int.TryParse(json["expires_in"]?.ToString(), out var exp) ? exp : 3600);
    }

    private static async Task<(string Token, string Uhs, string Xid)> XboxLiveAsync(
        HttpClient http, string msaAccessToken, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["Properties"] = new JsonObject
            {
                ["AuthMethod"] = "RPS",
                ["SiteName"] = "user.auth.xboxlive.com",
                ["RpsTicket"] = "d=" + msaAccessToken,
            },
            ["RelyingParty"] = "http://auth.xboxlive.com",
            ["TokenType"] = "JWT",
        };

        using var content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync("https://user.auth.xboxlive.com/user/authenticate", content, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Xbox Live 登录失败（HTTP {(int)resp.StatusCode}）：{Short(text)}");

        var json = TryParse(text) ?? throw new InvalidOperationException("Xbox Live 返回内容无法解析。");
        var token = json["Token"]?.ToString() ?? "";
        var claims = json["DisplayClaims"]?["xui"] as JsonArray;
        var uhs = claims is { Count: > 0 } ? claims[0]?["uhs"]?.ToString() ?? "" : "";
        var xid = claims is { Count: > 0 } ? claims[0]?["xid"]?.ToString() ?? "" : "";
        if (token.Length == 0) throw new InvalidOperationException("Xbox Live 没有返回令牌。");
        return (token, uhs, xid);
    }

    private static async Task<(string Token, string Uhs)> XstsAsync(
        HttpClient http, string xblToken, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["Properties"] = new JsonObject
            {
                ["SandboxId"] = "RETAIL",
                ["UserTokens"] = new JsonArray { xblToken },
            },
            ["RelyingParty"] = "rp://api.minecraftservices.com/",
            ["TokenType"] = "JWT",
        };

        using var content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync("https://xsts.auth.xboxlive.com/xsts/authorize", content, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var json = TryParse(text);

        if (!resp.IsSuccessStatusCode)
        {
            var xerr = json?["XErr"]?.ToString() ?? "";
            throw new InvalidOperationException(xerr switch
            {
                "2148916233" => "这个微软账户还没有 Xbox 账户：请先在 xbox.com 上创建一次档案再登录。",
                "2148916235" => "这个账户所在的国家/地区不支持 Xbox Live。",
                "2148916238" => "这是未成年账户：需要先由家长加入 Microsoft 家庭组。",
                _ => $"XSTS 授权失败（HTTP {(int)resp.StatusCode}，XErr {xerr}）：{Short(text)}",
            });
        }

        var token = json?["Token"]?.ToString() ?? "";
        var claims = json?["DisplayClaims"]?["xui"] as JsonArray;
        var uhs = claims is { Count: > 0 } ? claims[0]?["uhs"]?.ToString() ?? "" : "";
        if (token.Length == 0) throw new InvalidOperationException("XSTS 没有返回令牌。");
        return (token, uhs);
    }

    private static async Task<string> MinecraftLoginAsync(HttpClient http, string identityToken, CancellationToken ct)
    {
        var body = new JsonObject { ["identityToken"] = identityToken };
        using var content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync("https://api.minecraftservices.com/authentication/login_with_xbox", content, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"登录 Minecraft 服务失败（HTTP {(int)resp.StatusCode}）：{Short(text)}");

        var json = TryParse(text) ?? throw new InvalidOperationException("Minecraft 服务返回内容无法解析。");
        var token = json["access_token"]?.ToString() ?? "";
        if (token.Length == 0) throw new InvalidOperationException("Minecraft 服务没有返回令牌。");
        return token;
    }

    private static async Task<(string Name, string Uuid)> MinecraftProfileAsync(
        HttpClient http, string mcToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
        using var resp = await http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("这个微软账户没有 Minecraft Java 版（或还没创建游戏档案）。");
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"读取玩家档案失败（HTTP {(int)resp.StatusCode}）：{Short(text)}");

        var json = TryParse(text) ?? throw new InvalidOperationException("玩家档案无法解析。");
        var name = json["name"]?.ToString() ?? "";
        var uuid = json["id"]?.ToString() ?? "";
        if (name.Length == 0 || uuid.Length == 0)
            throw new InvalidOperationException("玩家档案里没有名字或 UUID。");
        return (name, WithDashes(uuid));
    }

    private static string WithDashes(string id)
    {
        var hex = id.Replace("-", "");
        if (hex.Length != 32) return id;
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    private static JsonNode? TryParse(string text)
    {
        try { return JsonNode.Parse(text); } catch { return null; }
    }

    private static string Short(string text)
    {
        text = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= 220 ? text : text[..220] + "…";
    }
}
