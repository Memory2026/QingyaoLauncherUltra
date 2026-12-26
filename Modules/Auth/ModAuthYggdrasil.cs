using System;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Qingyao;

public sealed record YggdrasilAccount(
    string ApiRoot,
    string ServerName,
    string Name,
    string Uuid,
    string AccessToken,
    string ClientToken);

/// <summary>
/// 外置登录（authlib-injector / Yggdrasil API）：向认证服务器登录，拿到 accessToken 与角色档案。
/// 启动时还需要把 authlib-injector 作为 javaagent 注入，见 ModAuthInjector。
/// </summary>
public static class ModAuthYggdrasil
{
    /// <summary>把用户输入的地址规范成 API Root（去掉 /authserver、/sessionserver 等后缀）。</summary>
    public static string NormalizeRoot(string input)
    {
        var root = (input ?? "").Trim();
        if (root.Length == 0) throw new ArgumentException("认证服务器地址不能为空。");
        if (!root.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !root.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            root = "https://" + root;

        while (root.EndsWith("/", StringComparison.Ordinal)) root = root[..^1];
        foreach (var suffix in new[] { "/authserver", "/sessionserver", "/api/profiles" })
        {
            if (root.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                root = root[..^suffix.Length];
                break;
            }
        }
        return root;
    }

    /// <summary>读取服务器元数据里的服务器名（失败不影响登录）。</summary>
    public static async Task<string> ProbeServerNameAsync(HttpClient http, string apiRoot, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, apiRoot);
            request.Headers.Accept.ParseAdd("application/json");
            using var resp = await http.SendAsync(request, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return "";
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var json = JsonNode.Parse(text);
            var name = json?["meta"]?["serverName"]?.ToString();
            if (!string.IsNullOrWhiteSpace(name)) return name!;
            return json?["meta"]?["implementationName"]?.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    public static async Task<YggdrasilAccount> LoginAsync(
        HttpClient http, string apiRootInput, string username, string password, CancellationToken ct)
    {
        var apiRoot = NormalizeRoot(apiRootInput);
        if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("请填邮箱 / 用户名。");
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("请填密码。");

        var clientToken = Guid.NewGuid().ToString("N");
        var body = new JsonObject
        {
            ["username"] = username.Trim(),
            ["password"] = password,
            ["clientToken"] = clientToken,
            ["agent"] = new JsonObject { ["name"] = "Minecraft", ["version"] = 1 },
            ["requestUser"] = false,
        };

        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync(apiRoot + "/authserver/authenticate", content, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        JsonNode? json = null;
        try { json = JsonNode.Parse(text); } catch { /* 非 JSON 响应 */ }

        if (!resp.IsSuccessStatusCode)
        {
            var error = json?["error"]?.ToString() ?? "";
            var message = json?["errorMessage"]?.ToString() ?? "";
            var hint = error switch
            {
                "ForbiddenOperationException" => "用户名或密码错误，或该账户需要先完成邮箱验证。",
                "IllegalArgumentException" => "认证服务器拒绝了这次请求（参数不合法）。",
                _ => $"认证服务器返回 HTTP {(int)resp.StatusCode}：{Short(text)}",
            };
            throw new InvalidOperationException(message.Length > 0 ? $"{hint}\n服务器原话：{message}" : hint);
        }

        if (json is null) throw new InvalidOperationException("认证服务器返回内容无法解析。");

        var accessToken = json["accessToken"]?.ToString() ?? "";
        var returnedClientToken = json["clientToken"]?.ToString() ?? clientToken;
        if (accessToken.Length == 0) throw new InvalidOperationException("认证服务器没有返回 accessToken。");

        var profile = json["selectedProfile"];
        string name = profile?["name"]?.ToString() ?? "";
        string uuid = profile?["id"]?.ToString() ?? "";

        // 没选角色时，挑第一个可用角色
        if ((name.Length == 0 || uuid.Length == 0) && json["availableProfiles"] is JsonArray profiles && profiles.Count > 0)
        {
            name = profiles[0]?["name"]?.ToString() ?? "";
            uuid = profiles[0]?["id"]?.ToString() ?? "";
        }

        if (name.Length == 0 || uuid.Length == 0)
            throw new InvalidOperationException("这个账户在该服务器下还没有创建角色，请先在服务器网页上创建角色。");

        var serverName = await ProbeServerNameAsync(http, apiRoot, ct).ConfigureAwait(false);
        var host = new Uri(apiRoot).Host;
        return new YggdrasilAccount(apiRoot, serverName.Length > 0 ? serverName : host, name, WithDashes(uuid), accessToken, returnedClientToken);
    }

    public static string WithDashes(string id)
    {
        var hex = id.Replace("-", "");
        if (hex.Length != 32) return id;
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    private static string Short(string text)
    {
        text = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= 200 ? text : text[..200] + "…";
    }
}
