using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Qingyao;

public sealed record SavedLogin(string ApiRoot, string Username, string ServerName);

/// <summary>
/// 外置登录保存的账户信息（API Root / 邮箱或用户名 / 密码）。
/// 密码用本机随机密钥做 AES-GCM 加密后再存进 config.json，密钥单独保存在 credentials.key（仅当前用户可读写），
/// 不把明文密码写进配置。
/// </summary>
public static class ModSavedLogins
{
    private const string KeyFileName = "credentials.key";
    private static readonly byte[] FallbackKey = RandomNumberGenerator.GetBytes(32);

    public static IReadOnlyList<SavedLogin> List(ModConfig cfg)
    {
        var list = new List<SavedLogin>();
        if (cfg.Root["auth"]?["external_saved_logins"] is not JsonArray arr) return list;
        foreach (var node in arr)
        {
            if (node is not JsonObject obj) continue;
            var apiRoot = obj["api_root"]?.ToString() ?? "";
            var username = obj["username"]?.ToString() ?? "";
            if (apiRoot.Length == 0 || username.Length == 0) continue;
            list.Add(new SavedLogin(apiRoot, username, obj["server_name"]?.ToString() ?? ""));
        }
        return list;
    }

    public static string? DecryptPassword(ModConfig cfg, string apiRoot, string username)
    {
        var obj = FindNode(cfg, apiRoot, username);
        var secret = obj?["secret"]?.ToString() ?? "";
        if (secret.Length == 0) return null;
        try
        {
            var blob = Convert.FromBase64String(secret);
            if (blob.Length < 29) return null;
            var key = ReadOrCreateKey();
            var plain = new byte[blob.Length - 28];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(ModConfig cfg, string apiRoot, string username, string password, string serverName = "")
    {
        if (apiRoot.Length == 0 || username.Length == 0 || password.Length == 0) return;

        var auth = cfg.Root["auth"] as JsonObject;
        if (auth is null)
        {
            auth = new JsonObject();
            cfg.Root["auth"] = auth;
        }
        if (auth["external_saved_logins"] is not JsonArray arr)
        {
            arr = new JsonArray();
            auth["external_saved_logins"] = arr;
        }

        var existing = FindNode(cfg, apiRoot, username);
        if (existing is null)
        {
            existing = new JsonObject();
            arr.Add(existing);
        }
        existing["api_root"] = apiRoot;
        existing["username"] = username;
        existing["server_name"] = serverName;
        existing["secret"] = Encrypt(password);
        cfg.Save();
    }

    public static void Remove(ModConfig cfg, string apiRoot, string username)
    {
        if (cfg.Root["auth"]?["external_saved_logins"] is not JsonArray arr) return;
        var changed = false;
        for (var i = arr.Count - 1; i >= 0; i--)
        {
            if (arr[i] is JsonObject obj && Match(obj, apiRoot, username))
            {
                arr.RemoveAt(i);
                changed = true;
            }
        }
        if (changed) cfg.Save();
    }

    private static JsonObject? FindNode(ModConfig cfg, string apiRoot, string username)
    {
        if (cfg.Root["auth"]?["external_saved_logins"] is not JsonArray arr) return null;
        foreach (var node in arr)
        {
            if (node is JsonObject obj && Match(obj, apiRoot, username)) return obj;
        }
        return null;
    }

    private static bool Match(JsonObject obj, string apiRoot, string username) =>
        string.Equals(obj["api_root"]?.ToString() ?? "", apiRoot, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(obj["username"]?.ToString() ?? "", username, StringComparison.OrdinalIgnoreCase);

    private static string Encrypt(string password)
    {
        var key = ReadOrCreateKey();
        var plain = Encoding.UTF8.GetBytes(password);
        var blob = new byte[12 + 16 + plain.Length];
        RandomNumberGenerator.Fill(blob.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(blob.AsSpan(0, 12), plain, blob.AsSpan(28), blob.AsSpan(12, 16));
        return Convert.ToBase64String(blob);
    }

    private static byte[] ReadOrCreateKey()
    {
        try
        {
            ModBase.EnsureDirs();
            var path = Path.Combine(ModBase.DataDir, KeyFileName);
            if (File.Exists(path))
            {
                var existing = File.ReadAllBytes(path);
                if (existing.Length == 32) return existing;
            }
            var key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(path, key);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                catch { /* 有些文件系统不支持设权限，忽略 */ }
            }
            return key;
        }
        catch
        {
            return FallbackKey;
        }
    }
}
