using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Qingyao;

/// <summary>配色切换：4 套预设与 Python 版 appearance.theme 对应（bright / mist / dark / blue），
/// 外加 PCL 风格的「主题色」（appearance.accent），两套设置组合出最终配色。</summary>
public static class ModTheme
{
    private sealed record Palette(
        string Base, string Surface, string Surface2, string Chrome, string Line, string LineStrong,
        string Text, string TextDim, string Muted, string Accent, string AccentHover, string AccentDim,
        string OnAccent, string Hover, bool Dark);

    private sealed record AccentDef(string Label, string Color, string Hover);

    private static readonly Dictionary<string, Palette> Palettes = new()
    {
        ["bright"] = new("#FFFFFF", "#FFFFFF", "#F5F5F5", "#F7F7F7", "#E6E6E6", "#D2D2D2",
            "#1B1B1B", "#3D3D3D", "#6B7280", "#2B2F33", "#1F2226", "#E7E9EB", "#FFFFFF", "#F0F0F0", false),
        ["mist"] = new("#F0F0F0", "#FAFAFA", "#E9E9E9", "#EAEAEA", "#DFDFDF", "#CBCBCB",
            "#1B1B1B", "#3D3D3D", "#6B7280", "#2B2F33", "#1F2226", "#DDE0E3", "#FFFFFF", "#E1E1E1", false),
        ["dark"] = new("#171717", "#1E1E1E", "#242424", "#191919", "#2C2C2C", "#3A3A3A",
            "#E8E8E8", "#C6C6C6", "#9A9A9A", "#E8EAEC", "#FFFFFF", "#313131", "#151515", "#262626", true),
        ["blue"] = new("#FFFFFF", "#FFFFFF", "#F4F4F4", "#F7F7F7", "#E3E3E3", "#D0D0D0",
            "#1B1B1B", "#3D3D3D", "#6B7280", "#5B7C99", "#4C6A85", "#E7EDF3", "#FFFFFF", "#F0F0F0", false),
    };

    /// <summary>主题色：ink 沿用各主题自己的强调色（黑白系），其余在各主题里保持同一个彩色强调。</summary>
    private static readonly Dictionary<string, AccentDef> Accents = new()
    {
        ["ink"] = new("默认", "", ""),
        ["blue"] = new("海蓝", "#2563EB", "#1D4ED8"),
        ["green"] = new("森绿", "#15803D", "#166534"),
        ["violet"] = new("暮紫", "#6D28D9", "#5B21B6"),
        ["orange"] = new("暖橙", "#C2410C", "#9A3412"),
    };

    /// <summary>主题色选择顺序（界面按这个顺序摆色块）。</summary>
    public static readonly string[] AccentKeys = { "ink", "blue", "green", "violet", "orange" };

    public static string Current { get; private set; } = "bright";

    public static string CurrentAccent { get; private set; } = "ink";

    public static bool IsDark { get; private set; }

    /// <summary>主题切换后触发，供代码里手工上色的控件（例如自绘导航）重新取色。</summary>
    public static event Action<string>? ThemeChanged;

    public static bool IsValidAccent(string? key) => key is not null && Accents.ContainsKey(key);

    /// <summary>主题色色块展示用颜色（ink 显示当前主题的默认强调色）。</summary>
    public static Color AccentSwatch(string key)
    {
        var p = Palettes[Current];
        if (key == "ink" || !Accents.TryGetValue(key, out var def)) return Parse(p.Accent);
        return Parse(def.Color);
    }

    public static void Apply(string? mode, string? accent = null)
    {
        var key = Palettes.ContainsKey(mode ?? "") ? mode! : "bright";
        var accentKey = IsValidAccent(accent) ? accent! : "ink";
        Current = key;
        CurrentAccent = accentKey;
        var p = Palettes[key];
        IsDark = p.Dark;

        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = p.Dark ? ThemeVariant.Dark : ThemeVariant.Light;

        string accentHex, hoverHex, dimHex, onAccentHex;
        if (accentKey == "ink")
        {
            accentHex = p.Accent;
            hoverHex = p.AccentHover;
            dimHex = p.AccentDim;
            onAccentHex = p.OnAccent;
        }
        else
        {
            var a = Accents[accentKey];
            accentHex = a.Color;
            hoverHex = a.Hover;
            dimHex = ToHex(Mix(Parse(p.Base), Parse(a.Color), p.Dark ? 0.26 : 0.14));
            onAccentHex = "#FFFFFF";
        }

        void Set(string name, string hex) => app.Resources[name] = new SolidColorBrush(Parse(hex));

        Set("QaBaseBrush", p.Base);
        Set("QaSurfaceBrush", p.Surface);
        Set("QaSurface2Brush", p.Surface2);
        Set("QaChromeBrush", p.Chrome);
        Set("QaLineBrush", p.Line);
        Set("QaLineStrongBrush", p.LineStrong);
        Set("QaTextBrush", p.Text);
        Set("QaTextDimBrush", p.TextDim);
        Set("QaMutedBrush", p.Muted);
        Set("QaAccentBrush", accentHex);
        Set("QaAccentHoverBrush", hoverHex);
        Set("QaAccentDimBrush", dimHex);
        Set("QaOnAccentBrush", onAccentHex);
        Set("QaHoverBrush", p.Hover);

        // 玻璃层：卡片保持较高不透明度，设置 / 工具的整页表面则留出更多背景可见区域
        Set("QaGlassBrush", WithAlpha(p.Surface, p.Dark ? 0.80 : 0.86));
        Set("QaPageGlassBrush", WithAlpha(p.Surface, p.Dark ? 0.68 : 0.62));
        Set("QaGlass2Brush", WithAlpha(p.Surface2, p.Dark ? 0.72 : 0.80));
        Set("QaGlassInsetBrush", WithAlpha(p.Surface2, p.Dark ? 0.66 : 0.76));

        // Fluent 控件（滑块、勾选、光标）也跟着强调色走，避免切换主题色后还是系统蓝
        var accColor = Parse(accentHex);
        app.Resources["SystemAccentColor"] = accColor;
        app.Resources["SystemAccentColorLight1"] = Mix(accColor, Colors.White, 0.14);
        app.Resources["SystemAccentColorLight2"] = Mix(accColor, Colors.White, 0.28);
        app.Resources["SystemAccentColorLight3"] = Mix(accColor, Colors.White, 0.42);
        app.Resources["SystemAccentColorDark1"] = Mix(accColor, Colors.Black, 0.12);
        app.Resources["SystemAccentColorDark2"] = Mix(accColor, Colors.Black, 0.24);
        app.Resources["SystemAccentColorDark3"] = Mix(accColor, Colors.Black, 0.36);

        ThemeChanged?.Invoke(key);
    }

    /// <summary>从当前应用资源里取色；资源不存在时回退到给定的十六进制色。</summary>
    public static Color ColorResource(string key, string fallback)
    {
        if (Application.Current?.TryGetResource(key, null, out var value) == true)
        {
            if (value is ISolidColorBrush brush) return brush.Color;
            if (value is Color color) return color;
        }
        return Parse(fallback);
    }

    /// <summary>从当前应用资源里取画刷；资源不存在时回退到给定的十六进制色。</summary>
    public static IBrush BrushResource(string key, string fallback)
    {
        if (Application.Current?.TryGetResource(key, null, out var value) == true && value is IBrush brush)
            return brush;
        return new SolidColorBrush(Parse(fallback));
    }

    private static Color Parse(string hex)
    {
        try { return Color.Parse(hex); }
        catch { return Colors.Transparent; }
    }

    /// <summary>按 weight 把 from 往 to 混（0 = from，1 = to）。</summary>
    private static Color Mix(Color from, Color to, double weight)
    {
        weight = Math.Clamp(weight, 0, 1);
        return Color.FromArgb(
            (byte)Math.Round(from.A + (to.A - from.A) * weight),
            (byte)Math.Round(from.R + (to.R - from.R) * weight),
            (byte)Math.Round(from.G + (to.G - from.G) * weight),
            (byte)Math.Round(from.B + (to.B - from.B) * weight));
    }

    private static string WithAlpha(string hex, double alpha)
    {
        var c = Parse(hex);
        return $"#{((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255)):X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
