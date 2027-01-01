using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Qingyao;

public sealed record AccountInfo(string Id, string Mode, string Name, string Uuid);

/// <summary>账户的登录凭据（正版存微软刷新令牌，外置存 authlib-injector 的 accessToken）。</summary>
public sealed record AccountCredential(
    string Id,
    string Mode,
    string Name,
    string Uuid,
    string AccessToken,
    string RefreshToken,
    long ExpiresAt,
    string Xuid,
    string ApiRoot,
    string ClientToken);


/// <summary>
/// 配置读写层。设计要点：
/// 1. 直接读写 Python 版同一个 config.json，未识别的键原样保留（JsonObject 往返），
///    因此 Avalonia 版和 PySide6 版可以交替打开而不互相清空设置；
/// 2. 写盘用「临时文件 + 原子 rename」，崩溃不会留下半截 JSON；
/// 3. 只暴露这一版真正用到的键，其余键由 Python 版继续管理。
/// </summary>
public sealed class ModConfig
{
    public static ModConfig Shared { get; } = new();

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private JsonObject _root = new();

    public event Action? Changed;

    public JsonObject Root => _root;

    public string? LoadError { get; private set; }

    public void Load()
    {
        ModBase.EnsureDirs();
        try
        {
            if (File.Exists(ModBase.ConfigPath))
            {
                var text = File.ReadAllText(ModBase.ConfigPath, Encoding.UTF8);
                var node = JsonNode.Parse(text) as JsonObject;
                if (node is not null)
                {
                    _root = node;
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            LoadError = ex.Message;
        }

        _root = new JsonObject
        {
            ["active_instance_id"] = "default",
            ["instances"] = new JsonArray(),
            ["auth"] = new JsonObject(),
            ["java"] = new JsonObject(),
            ["version"] = new JsonObject(),
            ["launch"] = new JsonObject(),
            ["download"] = new JsonObject(),
            ["appearance"] = new JsonObject(),
        };
    }

    public void Save()
    {
        try
        {
            ModBase.EnsureDirs();
            var json = _root.ToJsonString(WriteOptions);
            var tmp = ModBase.ConfigPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, ModBase.ConfigPath, overwrite: true);
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            LoadError = $"保存配置失败：{ex.Message}";
        }
    }

    private JsonNode? GetNode(params string[] path)
    {
        JsonNode? cur = _root;
        foreach (var key in path)
        {
            if (cur is not JsonObject obj) return null;
            cur = obj.TryGetPropertyValue(key, out var next) ? next : null;
        }
        return cur;
    }

    private JsonObject EnsureObject(params string[] path)
    {
        JsonObject cur = _root;
        foreach (var key in path)
        {
            if (cur[key] is not JsonObject obj)
            {
                obj = new JsonObject();
                cur[key] = obj;
            }
            cur = obj;
        }
        return cur;
    }

    private string GetString(string fallback, params string[] path)
    {
        var node = GetNode(path);
        if (node is null) return fallback;
        try { return node.GetValue<string>() ?? fallback; }
        catch { return fallback; }
    }

    private int GetInt(int fallback, params string[] path)
    {
        var node = GetNode(path);
        if (node is null) return fallback;
        try { return node.GetValue<int>(); }
        catch
        {
            try { return int.Parse(node.ToString()); }
            catch { return fallback; }
        }
    }

    private void SetValue(JsonNode? value, params string[] path)
    {
        if (path.Length == 0) return;
        var parent = EnsureObject(path[..^1]);
        parent[path[^1]] = value;
    }

    // ---- 游戏目录 ----
    public string GameRoot
    {
        get
        {
            var custom = GetString("", "download", "install_game_dir").Trim();
            if (!string.IsNullOrEmpty(custom)) return custom;
            // 兼容 Python 版实例目录配置
            var inst = ActiveInstanceGameDir();
            if (!string.IsNullOrEmpty(inst)) return inst;
            return ModBase.DefaultGameRoot;
        }
        set => SetValue(value, "download", "install_game_dir");
    }

    /// <summary>下载源：mojang（官方直连）/ bmclapi（BMCLAPI 国内镜像）。</summary>
    public string DownloadSource
    {
        get
        {
            var v = GetString(ModMirror.MojangId, "download", "source").Trim();
            return v.Length == 0 ? ModMirror.MojangId : v;
        }
        set => SetValue(value, "download", "source");
    }

    private string ActiveInstanceGameDir()
    {
        var activeId = GetString("default", "active_instance_id");
        if (GetNode("instances") is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is not JsonObject obj) continue;
                var id = obj["id"]?.ToString() ?? "";
                if (id != activeId) continue;
                return (obj["game_directory"]?.ToString() ?? "").Trim();
            }
        }
        return "";
    }

    // ---- 启动设置 ----
    public string SelectedVersion
    {
        get => GetString("", "version", "selected");
        set => SetValue(value, "version", "selected");
    }

    public int MemoryMb
    {
        get
        {
            var v = GetInt(2048, "launch", "memory_mb");
            return Math.Clamp(v, 512, 65536);
        }
        set => SetValue(Math.Clamp(value, 512, 65536), "launch", "memory_mb");
    }

    public string JavaPath
    {
        get => GetString("", "java", "executable_path");
        set => SetValue(value ?? "", "java", "executable_path");
    }

    public string JvmArguments
    {
        get
        {
            var node = GetNode("launch", "jvm_arguments");
            if (node is JsonArray arr)
                return string.Join(' ', arr.Select(n => n?.ToString() ?? "").Where(s => s.Length > 0));
            if (node is null) return "";
            return node.ToString();
        }
        set
        {
            var parts = (value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var arr = new JsonArray();
            foreach (var p in parts) arr.Add(p);
            SetValue(arr, "launch", "jvm_arguments");
        }
    }

    public string Theme
    {
        get
        {
            var theme = GetString("bright", "appearance", "theme");
            return theme switch
            {
                "dark" => "dark",
                "blue" => "blue",
                "mist" => "mist",
                _ => "bright",
            };
        }
        set => SetValue(value, "appearance", "theme");
    }

    /// <summary>主题色（PCL 的「主题色」）：ink 跟随主题黑白，blue / green / violet / orange 为彩色强调。</summary>
    public string Accent
    {
        get => GetString("ink", "appearance", "accent");
        set => SetValue(string.IsNullOrWhiteSpace(value) ? "ink" : value, "appearance", "accent");
    }

    // ---- 窗口 ----
    public (double Width, double Height) WindowSize
    {
        get
        {
            var w = GetInt(1180, "ui", "window_width");
            var h = GetInt(720, "ui", "window_height");
            return (Math.Clamp(w, 960, 4000), Math.Clamp(h, 620, 3000));
        }
        set
        {
            SetValue((int)value.Width, "ui", "window_width");
            SetValue((int)value.Height, "ui", "window_height");
        }
    }

    // ---- 账户 ----
    public IReadOnlyList<AccountInfo> Accounts
    {
        get
        {
            var list = new List<AccountInfo>();
            if (GetNode("auth", "accounts") is JsonArray arr)
            {
                foreach (var node in arr)
                {
                    if (node is not JsonObject obj) continue;
                    var id = obj["id"]?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    list.Add(new AccountInfo(
                        id,
                        obj["mode"]?.ToString() ?? "offline",
                        obj["name"]?.ToString() ?? "",
                        obj["uuid"]?.ToString() ?? ""));
                }
            }
            return list;
        }
    }

    public string ActiveAccountId
    {
        get => GetString("", "auth", "active_account_id");
        set => SetValue(value, "auth", "active_account_id");
    }

    public AccountInfo? ActiveAccount
    {
        get
        {
            var accounts = Accounts;
            var id = ActiveAccountId;
            var found = accounts.FirstOrDefault(a => a.Id == id);
            if (found is not null) return found;
            // 没设置 active_account_id 时，取第一个有用户名的离线账户
            return accounts.FirstOrDefault(a => a.Mode == "offline" && !string.IsNullOrWhiteSpace(a.Name))
                ?? accounts.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Name));
        }
    }

    /// <summary>微软登录使用的客户端 ID，默认用官方启动器公开的那个，可自定义。</summary>
    public string MicrosoftClientId
    {
        get
        {
            var v = GetString("", "auth", "ms_client_id").Trim();
            return v.Length > 0 ? v : ModAuthMs.DefaultClientId;
        }
        set => SetValue((value ?? "").Trim(), "auth", "ms_client_id");
    }

    /// <summary>读某个账户的登录凭据；离线账户返回 null。</summary>
    public AccountCredential? Credential(string id)
    {
        if (GetNode("auth", "accounts") is not JsonArray arr) return null;
        foreach (var node in arr)
        {
            if (node is not JsonObject obj) continue;
            if ((obj["id"]?.ToString() ?? "") != id) continue;
            long expires = 0;
            long.TryParse(obj["expires_at"]?.ToString(), out expires);
            return new AccountCredential(
                id,
                obj["mode"]?.ToString() ?? "offline",
                obj["name"]?.ToString() ?? "",
                obj["uuid"]?.ToString() ?? "",
                obj["access_token"]?.ToString() ?? "",
                obj["refresh_token"]?.ToString() ?? "",
                expires,
                obj["xuid"]?.ToString() ?? "",
                obj["api_root"]?.ToString() ?? "",
                obj["client_token"]?.ToString() ?? "");
        }
        return null;
    }

    private JsonObject UpsertAccount(JsonObject values)
    {
        var id = values["id"]?.ToString() ?? "";
        if (string.IsNullOrEmpty(id)) throw new ArgumentException("账户缺少 id。", nameof(values));

        var auth = EnsureObject("auth");
        if (auth["accounts"] is not JsonArray arr)
        {
            arr = new JsonArray();
            auth["accounts"] = arr;
        }

        JsonObject? existing = null;
        foreach (var node in arr)
        {
            if (node is JsonObject obj && (obj["id"]?.ToString() ?? "") == id)
            {
                existing = obj;
                break;
            }
        }

        if (existing is null)
        {
            existing = new JsonObject();
            arr.Add(existing);
        }

        foreach (var kv in values)
            existing[kv.Key] = kv.Value?.DeepClone();

        return existing;
    }

    /// <summary>保存微软正版账户并设为当前账户。</summary>
    public AccountInfo SaveMicrosoftAccount(string name, string uuid, string accessToken,
        string refreshToken, long expiresAt, string xuid)
    {
        var id = "msa-" + uuid.Replace("-", "").ToLowerInvariant();
        var values = new JsonObject
        {
            ["id"] = id,
            ["mode"] = "msa",
            ["name"] = name,
            ["uuid"] = uuid,
            ["access_token"] = accessToken,
            ["refresh_token"] = refreshToken,
            ["expires_at"] = expiresAt,
            ["xuid"] = xuid,
            ["skin_url"] = "",
            ["model"] = "classic",
            ["cape_url"] = "",
        };
        UpsertAccount(values);

        var auth = EnsureObject("auth");
        auth["mode"] = "msa";
        auth["active_account_id"] = id;
        auth["offline_username"] = "";
        auth["offline_uuid"] = "";
        Save();
        return new AccountInfo(id, "msa", name, uuid);
    }

    /// <summary>更新微软账户的访问令牌（刷新后回写）。</summary>
    public void UpdateMicrosoftToken(string id, string accessToken, long expiresAt, string? refreshToken = null)
    {
        if (GetNode("auth", "accounts") is not JsonArray arr) return;
        foreach (var node in arr)
        {
            if (node is not JsonObject obj) continue;
            if ((obj["id"]?.ToString() ?? "") != id) continue;
            obj["access_token"] = accessToken;
            obj["expires_at"] = expiresAt;
            if (!string.IsNullOrEmpty(refreshToken)) obj["refresh_token"] = refreshToken;
            Save();
            return;
        }
    }

    /// <summary>保存外置登录账户并设为当前账户。</summary>
    public AccountInfo SaveExternalAccount(string apiRoot, string serverName, string name, string uuid,
        string accessToken, string clientToken)
    {
        var id = "external-" + apiRoot.Replace("https://", "").Replace("http://", "")
            .Replace("/", "_").Replace(".", "_").Replace(":", "_").ToLowerInvariant() + "-" + name.ToLowerInvariant();
        var values = new JsonObject
        {
            ["id"] = id,
            ["mode"] = "external",
            ["name"] = name,
            ["uuid"] = uuid,
            ["access_token"] = accessToken,
            ["client_token"] = clientToken,
            ["api_root"] = apiRoot,
            ["server_name"] = serverName,
            ["skin_url"] = "",
            ["model"] = "classic",
            ["cape_url"] = "",
        };
        UpsertAccount(values);

        var auth = EnsureObject("auth");
        auth["mode"] = "external";
        auth["active_account_id"] = id;
        auth["offline_username"] = "";
        auth["offline_uuid"] = "";
        Save();
        return new AccountInfo(id, "external", name, uuid);
    }

    /// <summary>保存/更新一个离线账户，并把它设为当前账户。返回账户信息。</summary>
    public AccountInfo SaveOfflineAccount(string name)
    {
        name = (name ?? "").Trim();
        if (string.IsNullOrEmpty(name)) throw new ArgumentException("用户名不能为空。", nameof(name));

        var uuid = OfflineUuid.ForPlayer(name);
        var id = "offline-" + name.ToLowerInvariant();
        var accounts = EnsureObject("auth");
        if (accounts["accounts"] is not JsonArray arr)
        {
            arr = new JsonArray();
            accounts["accounts"] = arr;
        }

        JsonObject? existing = null;
        foreach (var node in arr)
        {
            if (node is JsonObject obj && (obj["id"]?.ToString() ?? "") == id)
            {
                existing = obj;
                break;
            }
        }

        if (existing is null)
        {
            existing = new JsonObject();
            arr.Add(existing);
        }

        existing["id"] = id;
        existing["mode"] = "offline";
        existing["name"] = name;
        existing["uuid"] = uuid;
        existing["skin_url"] = existing["skin_url"]?.ToString() ?? "";
        existing["model"] = existing["model"]?.ToString() ?? "classic";
        existing["cape_url"] = existing["cape_url"]?.ToString() ?? "";

        accounts["mode"] = "offline";
        accounts["active_account_id"] = id;
        accounts["offline_username"] = name;
        accounts["offline_uuid"] = uuid;

        Save();
        return new AccountInfo(id, "offline", name, uuid);
    }

    /// <summary>外置登录账户所属认证服务器的显示名（LittleSkin 这类），离线/正版返回空串。</summary>
    public string AccountServerName(string id)
    {
        if (GetNode("auth", "accounts") is not JsonArray arr) return "";
        foreach (var node in arr)
        {
            if (node is JsonObject obj && (obj["id"]?.ToString() ?? "") == id)
                return obj["server_name"]?.ToString() ?? "";
        }
        return "";
    }

    /// <summary>外置登录账户的 API Root（查皮肤、注入 authlib-injector 用）。</summary>
    public string AccountApiRoot(string id)
    {
        if (GetNode("auth", "accounts") is not JsonArray arr) return "";
        foreach (var node in arr)
        {
            if (node is JsonObject obj && (obj["id"]?.ToString() ?? "") == id)
                return obj["api_root"]?.ToString() ?? "";
        }
        return "";
    }

    /// <summary>读某个账户缓存的皮肤地址（没有就返回空串）。</summary>
    public string AccountSkinUrl(string id)
    {
        if (GetNode("auth", "accounts") is not JsonArray arr) return "";
        foreach (var node in arr)
        {
            if (node is JsonObject obj && (obj["id"]?.ToString() ?? "") == id)
                return obj["skin_url"]?.ToString() ?? "";
        }
        return "";
    }

    /// <summary>把查到的皮肤地址写回账户，下次启动不用再请求档案接口。</summary>
    public void SetAccountSkin(string id, string skinUrl, string model = "classic")
    {
        if (GetNode("auth", "accounts") is not JsonArray arr) return;
        foreach (var node in arr)
        {
            if (node is not JsonObject obj || (obj["id"]?.ToString() ?? "") != id) continue;
            obj["skin_url"] = skinUrl ?? "";
            obj["model"] = string.IsNullOrWhiteSpace(model) ? "classic" : model;
            Save();
            return;
        }
    }

    public void RemoveAccount(string id)
    {
        if (GetNode("auth", "accounts") is not JsonArray arr) return;
        for (var i = 0; i < arr.Count; i++)
        {
            if (arr[i] is JsonObject obj && (obj["id"]?.ToString() ?? "") == id)
            {
                arr.RemoveAt(i);
                break;
            }
        }
        if (ActiveAccountId == id) ActiveAccountId = "";
        Save();
    }

    /// <summary>退出登录：只清掉「当前账户」，账户本身保留在列表里，下次可直接切回。</summary>
    public void ClearActiveAccount()
    {
        var auth = EnsureObject("auth");
        auth["active_account_id"] = "";
        auth["offline_username"] = "";
        auth["offline_uuid"] = "";
        Save();
    }

    public void SetActiveAccount(string id)
    {
        ActiveAccountId = id;
        var account = Accounts.FirstOrDefault(a => a.Id == id);
        if (account is not null)
        {
            var auth = EnsureObject("auth");
            auth["mode"] = account.Mode;
            if (account.Mode == "offline")
            {
                auth["offline_username"] = account.Name;
                auth["offline_uuid"] = account.Uuid;
            }
            else
            {
                auth["offline_username"] = "";
                auth["offline_uuid"] = "";
            }
        }
        Save();
    }

    // ---- 通用键访问：设置页里那些 PCL 式选项直接写 config.json，未接入的键原样保留 ----
    public string Text(string fallback, params string[] path) => GetString(fallback, path);

    public int Number(int fallback, params string[] path) => GetInt(fallback, path);

    public bool Flag(bool fallback, params string[] path)
    {
        var node = GetNode(path);
        if (node is null) return fallback;
        if (node.GetValueKind() == System.Text.Json.JsonValueKind.True) return true;
        if (node.GetValueKind() == System.Text.Json.JsonValueKind.False) return false;
        var text = node.ToString().Trim().ToLowerInvariant();
        return text switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => fallback,
        };
    }

    public void SetText(string value, params string[] path) => SetValue(value, path);

    public void SetNumber(int value, params string[] path) => SetValue(value, path);

    public void SetFlag(bool value, params string[] path) => SetValue(value, path);
}

/// <summary>Java 的 OfflinePlayer UUID：MD5("OfflinePlayer:name") 再按 v3 改写版本位。</summary>
public static class OfflineUuid
{
    public static string ForPlayer(string name)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x30); // version 3
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // variant
        var hex = Convert.ToHexString(bytes).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }
}
