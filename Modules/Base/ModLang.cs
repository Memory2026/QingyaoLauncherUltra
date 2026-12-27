using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Qingyao;

/// <summary>
/// 界面词条：Languages/&lt;代码&gt;.json 里的扁平键值表。
/// 切语言只重建「菜单 / 侧栏 / 工具页」这些已接入词条的部分，缺词条一律回退简体中文，
/// 不会出现空字符串把界面挖出洞。
/// </summary>
public static class ModLang
{
    public const string ZhHans = "zh-CN";
    public const string ZhHant = "zh-TW";
    public const string En = "en-US";

    private static Dictionary<string, string> _current = new(StringComparer.Ordinal);
    private static Dictionary<string, string> _fallback = new(StringComparer.Ordinal);

    /// <summary>带占位符的词条编译成的模板：把「已启动 26.4」这类运行时拼出来的句子也换成译文。</summary>
    private static List<(Regex Pattern, string Format)> _templates = new();
    private static bool _inited;

    public static string Code { get; private set; } = ZhHans;

    /// <summary>语言变了：主窗口据此刷新导航并重建当前页。</summary>
    public static event Action? Changed;

    public static void Init()
    {
        if (_inited) return;
        _inited = true;
        _fallback = Load(ZhHans);
        ApplyPreference();
    }

    /// <summary>按配置里的 language/ui（0 跟随系统 / 1 简中 / 2 繁中 / 3 英文）选一套词条。</summary>
    public static void ApplyPreference()
    {
        var index = ModServices.Shared.Config.Number(0, "language", "ui");
        SetCode(index switch
        {
            1 => ZhHans,
            2 => ZhHant,
            3 => En,
            _ => FromSystem(),
        }, notify: false);
    }

    public static void SetCode(string code, bool notify = true)
    {
        Code = code;
        _current = code == ZhHans ? _fallback : Load(code);
        _templates = BuildTemplates(_current);
        if (notify) Changed?.Invoke();
    }

    private static string FromSystem()
    {
        var name = CultureInfo.CurrentUICulture.Name;
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return name.Contains("TW", StringComparison.OrdinalIgnoreCase) ||
                   name.Contains("HK", StringComparison.OrdinalIgnoreCase) ||
                   name.Contains("MO", StringComparison.OrdinalIgnoreCase) ||
                   name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                ? ZhHant
                : ZhHans;
        }

        return name.Length == 0 ? ZhHans : En;
    }

    private static Dictionary<string, string> Load(string code)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Languages", code + ".json");
            if (!File.Exists(path)) return map;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                    map[prop.Name] = prop.Value.GetString() ?? "";
            }
        }
        catch
        {
            // 词条坏了就当没有，界面回退中文，不影响启动
        }

        return map;
    }

    /// <summary>取词条；没有就回退简体中文，再没有就把键名原样露出来（方便补词条时定位）。</summary>
    public static string T(string key)
    {
        if (_current.TryGetValue(key, out var text) && text.Length > 0) return text;
        if (_fallback.TryGetValue(key, out var cn) && cn.Length > 0) return cn;
        return FromTemplate(key) ?? key;
    }

    /// <summary>把运行时拼出来的中文句子对着「… {0} …」模板翻一遍；对不上就返回 null。</summary>
    private static string? FromTemplate(string text)
    {
        if (_templates.Count == 0 || text.Length < 2) return null;
        foreach (var (pattern, format) in _templates)
        {
            var match = pattern.Match(text);
            if (!match.Success) continue;
            var args = new object?[match.Groups.Count - 1];
            for (var i = 1; i < match.Groups.Count; i++) args[i - 1] = match.Groups[i].Value;
            try { return string.Format(format, args); }
            catch { return null; }
        }

        return null;
    }

    private static List<(Regex Pattern, string Format)> BuildTemplates(Dictionary<string, string> map)
    {
        var list = new List<(Regex, string)>();
        foreach (var pair in map)
        {
            // 键里要有占位符才能当模板；译文里同样要留下 {0}，否则插值就没地方放
            if (pair.Key.IndexOf('{') < 0) continue;
            var parts = Regex.Split(pair.Key, @"\{\d+\}");
            if (parts.Length < 2) continue;
            var sb = new StringBuilder("^");
            for (var i = 0; i < parts.Length; i++)
            {
                sb.Append(Regex.Escape(parts[i]));
                if (i < parts.Length - 1) sb.Append("(.+?)");
            }

            sb.Append('$');
            list.Add((new Regex(sb.ToString(), RegexOptions.Singleline), pair.Value));
        }

        list.Sort((a, b) => b.Item1.ToString().Length.CompareTo(a.Item1.ToString().Length));
        return list;
    }

    public static string F(string key, params object?[] args)
    {
        try { return string.Format(T(key), args); }
        catch { return T(key); }
    }

    /// <summary>语言在菜单里的显示名。</summary>
    public static string DisplayName(string code) => code switch
    {
        ZhHant => "繁體中文",
        En => "English",
        _ => "简体中文",
    };
}
