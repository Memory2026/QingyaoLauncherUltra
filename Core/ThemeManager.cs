using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Qingyao.Core;

/// <summary>配色切换：4 套预设与 Python 版 appearance.theme 对应（bright / mist / dark / blue）。</summary>
public static class ThemeManager
{
    private sealed record Palette(
        string Base, string Surface, string Surface2, string Chrome, string Line, string LineStrong,
        string Text, string TextDim, string Muted, string Accent, string AccentHover, string AccentDim,
        string OnAccent, string Hover, bool Dark);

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

    public static string Current { get; private set; } = "bright";

    /// <summary>主题切换后触发，供代码里手工上色的控件（例如自绘导航）重新取色。</summary>
    public static event Action<string>? ThemeChanged;

    public static void Apply(string? mode)
    {
        var key = Palettes.ContainsKey(mode ?? "") ? mode! : "bright";
        Current = key;
        var p = Palettes[key];

        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = p.Dark ? ThemeVariant.Dark : ThemeVariant.Light;

        void Set(string name, string hex) => app.Resources[name] = new SolidColorBrush(Color.Parse(hex));

        Set("QaBaseBrush", p.Base);
        Set("QaSurfaceBrush", p.Surface);
        Set("QaSurface2Brush", p.Surface2);
        Set("QaChromeBrush", p.Chrome);
        Set("QaLineBrush", p.Line);
        Set("QaLineStrongBrush", p.LineStrong);
        Set("QaTextBrush", p.Text);
        Set("QaTextDimBrush", p.TextDim);
        Set("QaMutedBrush", p.Muted);
        Set("QaAccentBrush", p.Accent);
        Set("QaAccentHoverBrush", p.AccentHover);
        Set("QaAccentDimBrush", p.AccentDim);
        Set("QaOnAccentBrush", p.OnAccent);
        Set("QaHoverBrush", p.Hover);
        ThemeChanged?.Invoke(key);
    }
}
