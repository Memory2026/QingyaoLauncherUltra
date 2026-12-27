using System;
using System.Collections.Generic;
using System.Linq;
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

/// <summary>认证服务器上的一个游戏角色（同一个号在皮肤站可以有好几个角色）。</summary>
public sealed record YggdrasilRole(string Name, string Uuid)
{
    public string ShortUuid => Uuid.Length > 8 ? Uuid[..8] : Uuid;
}

/// <summary>一次成功认证的结果：令牌 + 这个号下所有角色，交给界面去挑用哪个。</summary>
public sealed class YggdrasilSession
{
    public required string ApiRoot { get; init; }
    public required string ServerName { get; init; }
    public required string AccessToken { get; init; }
    public required string ClientToken { get; init; }
    public List<YggdrasilRole> Roles { get; } = new();
    /// <summary>服务器默认选中的那个角色（可能为空）。</summary>
    public YggdrasilRole? Selected { get; set; }
}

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

    /// <summary>只要一个账户（多角色时用服务器默认/first 那个）。</summary>
    public static async Task<YggdrasilAccount> LoginAsync(
        HttpClient http, string apiRootInput, string username, string password, CancellationToken ct)
    {
        var session = await LoginWithRolesAsync(http, apiRootInput, username, password, ct).ConfigureAwait(false);
        var role = session.Selected ?? session.Roles.FirstOrDefault()
                   ?? throw new InvalidOperationException("这个账户在该服务器下还没有创建角色，请先在服务器网页上创建角色。");
        return await PickRoleAsync(http, session, role, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 登录并把这个号下的所有角色都返回；调用方可以拿 roles 让用户挑，
    /// 再用 <see cref="PickRoleAsync"/> 把令牌切到选中的角色上。
    /// </summary>
    public static async Task<YggdrasilSession> LoginWithRolesAsync(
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

        var serverName = await ProbeServerNameAsync(http, apiRoot, ct).ConfigureAwait(false);
        var host = Uri.TryCreate(apiRoot, UriKind.Absolute, out var parsed) ? parsed.Host : apiRoot;
        var session = new YggdrasilSession
        {
            ApiRoot = apiRoot,
            ServerName = serverName.Length > 0 ? serverName : host,
            AccessToken = accessToken,
            ClientToken = returnedClientToken,
        };

        void AddRole(JsonNode? node)
        {
            var n = node?["name"]?.ToString() ?? "";
            var id = node?["id"]?.ToString() ?? "";
            if (n.Length == 0 || id.Length == 0) return;
            var uuid = WithDashes(id);
            if (session.Roles.Any(r => string.Equals(r.Uuid, uuid, StringComparison.OrdinalIgnoreCase))) return;
            session.Roles.Add(new YggdrasilRole(n, uuid));
        }

        if (json["availableProfiles"] is JsonArray profiles)
            foreach (var p in profiles) AddRole(p);
        if (json["selectedProfile"] is JsonObject selected)
        {
            AddRole(selected);
            var id = WithDashes(selected["id"]?.ToString() ?? "");
            session.Selected = session.Roles.FirstOrDefault(r =>
                string.Equals(r.Uuid, id, StringComparison.OrdinalIgnoreCase));
        }

        if (session.Roles.Count == 0)
            throw new InvalidOperationException("这个账户在该服务器下还没有创建角色，请先在服务器网页上创建角色。");

        return session;
    }

    /// <summary>
    /// 把令牌切到指定角色（/authserver/refresh），返回可直接存档的账户。
    /// 切换失败（有些皮肤站不支持 refresh）就退回用 authenticate 拿到的令牌 + 该角色信息。
    /// </summary>
    public static async Task<YggdrasilAccount> PickRoleAsync(
        HttpClient http, YggdrasilSession session, YggdrasilRole role, CancellationToken ct)
    {
        var accessToken = session.AccessToken;
        var clientToken = session.ClientToken;

        if (session.Selected is null ||
            !string.Equals(session.Selected.Uuid, role.Uuid, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var body = new JsonObject
                {
                    ["accessToken"] = session.AccessToken,
                    ["clientToken"] = session.ClientToken,
                    ["selectedProfile"] = new JsonObject
                    {
                        ["name"] = role.Name,
                        ["id"] = role.Uuid.Replace("-", ""),
                    },
                    ["requestUser"] = false,
                };
                using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                using var resp = await http.PostAsync(session.ApiRoot + "/authserver/refresh", content, ct)
                    .ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    var token = json?["accessToken"]?.ToString() ?? "";
                    if (token.Length > 0) accessToken = token;
                    var ct2 = json?["clientToken"]?.ToString() ?? "";
                    if (ct2.Length > 0) clientToken = ct2;
                }
            }
            catch
            {
                // refresh 不支持也不要紧：authenticate 的令牌本来就能用全部角色
            }
        }

        return new YggdrasilAccount(session.ApiRoot, session.ServerName, role.Name, role.Uuid, accessToken, clientToken);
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
