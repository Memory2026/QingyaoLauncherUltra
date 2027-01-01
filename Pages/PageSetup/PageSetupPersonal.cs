using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 个性化：外观模式 / 主题色 / 不透明度 / 锁定大小 / 字体 / 背景 / 标题栏 / 主页 / 功能隐藏。
/// 主题、不透明度、锁定大小、字体是真的即时生效；背景与标题栏这类还没接的写进 config.json。
/// </summary>
public sealed class PageSetupPersonal : UserControl, IRefreshablePage
{
    private sealed record Swatch(string Key, string Label, string Description, string Base, string Accent, string Line);

    private static Swatch[] Themes => new[]
    {
        new Swatch("bright", ModLang.T("personal.theme.bright"), ModLang.T("personal.theme.brightDesc"),
            "#FFFFFF", "#2B2F33", "#E6E6E6"),
        new Swatch("mist", ModLang.T("personal.theme.mist"), ModLang.T("personal.theme.mistDesc"),
            "#F0F0F0", "#2B2F33", "#DFDFDF"),
        new Swatch("dark", ModLang.T("personal.theme.dark"), ModLang.T("personal.theme.darkDesc"),
            "#171717", "#E8EAEC", "#2C2C2C"),
        new Swatch("blue", ModLang.T("personal.theme.blue"), ModLang.T("personal.theme.blueDesc"),
            "#FFFFFF", "#5B7C99", "#E3E3E3"),
    };

    private static string[] FontOptions => new[]
    {
        ModLang.T("personal.font.default"),
        ModLang.T("personal.font.songti"),
        ModLang.T("personal.font.heiti"),
        ModLang.T("personal.font.mono"),
    };

    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly StackPanel _swatchHost = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
    private readonly Dictionary<string, Border> _swatchBorders = new();
    private readonly StackPanel _accentHost = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Dictionary<string, Border> _accentBorders = new();
    private readonly TextBlock _bgName = new() { Classes = { "body" }, TextWrapping = TextWrapping.Wrap };

    public PageSetupPersonal()
    {
        Content = Build();
        Highlight();
    }

    private Control Build()
    {
        var themeCard = new Border { Classes = { "card" }, Padding = new Thickness(16, 14, 16, 15) };
        var themeStack = new StackPanel { Spacing = 10 };
        themeStack.Children.Add(new TextBlock { Text = ModLang.T("personal.theme.title"), Classes = { "h2" } });
        themeStack.Children.Add(UiKit.Segmented(ModLang.T("personal.mode"), new[] { ModLang.T("personal.mode.system"), ModLang.T("personal.mode.light"), ModLang.T("personal.mode.dark") }, AppearanceIndex(), index =>
        {
            _cfg.SetText(index switch { 1 => "light", 2 => "dark", _ => "system" }, "appearance", "mode");
            _cfg.Save();
            if (index == 1) Apply("bright");
            if (index == 2) Apply("dark");
        }));
        themeStack.Children.Add(UiKit.Row(ModLang.T("personal.theme"), _swatchHost));
        themeStack.Children.Add(UiKit.Row(ModLang.T("personal.accent"), _accentHost));
        themeCard.Child = themeStack;

        var basicCard = UiKit.Card(ModLang.T("personal.basic.title"),
            UiKit.Slider(ModLang.T("personal.opacity"), 60, 100, _cfg.Number(100, "appearance", "opacity"),
                v => $"{v:0}%",
                v =>
                {
                    _cfg.SetNumber((int)v, "appearance", "opacity");
                    if (TopLevel.GetTopLevel(this) is Window window) window.Opacity = Math.Clamp(v / 100.0, 0.6, 1);
                    _cfg.Save();
                }),
            UiKit.Toggle(ModLang.T("personal.lockSize"), _cfg.Flag(false, "appearance", "lock_size"),
                v =>
                {
                    _cfg.SetFlag(v, "appearance", "lock_size");
                    ApplyLockSize(v);
                    _cfg.Save();
                },
                ModLang.T("personal.lockSizeNote")),
            UiKit.Toggle(ModLang.T("personal.tips"), _cfg.Flag(true, "appearance", "loading_tips"),
                v => { _cfg.SetFlag(v, "appearance", "loading_tips"); _cfg.Save(); }),
            UiKit.Toggle(ModLang.T("personal.acrylic"), _cfg.Flag(false, "appearance", "acrylic"),
                v => { _cfg.SetFlag(v, "appearance", "acrylic"); _cfg.Save(); },
                ModLang.T("personal.acrylicNote")),
            UiKit.Slider(ModLang.T("personal.blur"), 0, 32, _cfg.Number(0, "appearance", "blur_radius"),
                v => $"{v:0} px",
                v => { _cfg.SetNumber((int)v, "appearance", "blur_radius"); _cfg.Save(); }));

        var fontCard = UiKit.Card(ModLang.T("personal.font.title"),
            UiKit.Pick(ModLang.T("personal.font.global"), FontOptions, _cfg.Number(0, "appearance", "font"), index =>
            {
                _cfg.SetNumber(index, "appearance", "font");
                ApplyFont(index);
                _cfg.Save();
            }, 260),
            UiKit.Note(ModLang.T("personal.font.note")));

        var backgroundCard = UiKit.Card(ModLang.T("personal.bg.title"),
            UiKit.Row(ModLang.T("personal.bg.image"), new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    _bgName,
                    UiKit.Buttons(
                        UiKit.Button(ModLang.T("personal.bg.pick"), PickBackground),
                        UiKit.Button(ModLang.T("personal.bg.clear"), ClearBackground)),
                },
            }),
            UiKit.Slider(ModLang.T("personal.bg.opacity"), 0, 100, _cfg.Number(40, "appearance", "background_opacity"),
                v => $"{v:0}%",
                v => { _cfg.SetNumber((int)v, "appearance", "background_opacity"); _cfg.Save(); }),
            UiKit.Slider(ModLang.T("personal.bg.blur"), 0, 24, _cfg.Number(0, "appearance", "background_blur"),
                v => $"{v:0} px",
                v => { _cfg.SetNumber((int)v, "appearance", "background_blur"); _cfg.Save(); }),
            UiKit.Note(ModLang.T("personal.bg.imageNote")),
            UiKit.Toggle(ModLang.T("personal.bg.videoHw"), _cfg.Flag(true, "appearance", "video_hwaccel"),
                v => { _cfg.SetFlag(v, "appearance", "video_hwaccel"); _cfg.Save(); }),
            UiKit.Toggle(ModLang.T("personal.bg.overlay"), _cfg.Flag(false, "appearance", "color_overlay"),
                v => { _cfg.SetFlag(v, "appearance", "color_overlay"); _cfg.Save(); }),
            UiKit.Row(ModLang.T("personal.bg.ffmpeg"), new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock
                    {
                        Text = DetectFfmpeg(),
                        Classes = { "body" },
                        TextWrapping = TextWrapping.Wrap,
                    },
                    UiKit.Buttons(
                        UiKit.Button(ModLang.T("personal.bg.open"), () => PageSetupActions.OpenPath(System.IO.Path.Combine(ModBase.DataDir, "background"))),
                        UiKit.Button(ModLang.T("personal.bg.refresh"), () => ModNotify.Info(ModLang.T("personal.bg.refreshed"), ModLang.T("personal.bg.refreshedBody")))),
                },
            }));

        var titleCard = UiKit.Card(ModLang.T("personal.titlebar.title"),
            UiKit.Segmented(ModLang.T("personal.titlebar.style"), new[] { ModLang.T("personal.titlebar.none"), ModLang.T("personal.titlebar.default"), ModLang.T("personal.titlebar.text"), ModLang.T("personal.titlebar.image") }, _cfg.Number(1, "appearance", "titlebar_style"), index =>
            {
                _cfg.SetNumber(index, "appearance", "titlebar_style");
                _cfg.Save();
            }),
            UiKit.Segmented(ModLang.T("personal.titlebar.macos"), new[] { ModLang.T("personal.titlebar.merged"), ModLang.T("personal.titlebar.separate") }, _cfg.Number(0, "appearance", "macos_titlebar"), index =>
            {
                _cfg.SetNumber(index, "appearance", "macos_titlebar");
                _cfg.Save();
            }));

        var hideCard = UiKit.Card(ModLang.T("personal.hide.title"),
            new TextBlock { Text = ModLang.T("personal.hide.main"), Classes = { "body" }, Margin = new Thickness(0, 2, 0, 0) },
            HideToggle(ModLang.T("personal.hide.install"), "hide.install"),
            HideToggle(ModLang.T("personal.hide.versions"), "hide.versions"),
            new TextBlock { Text = ModLang.T("personal.hide.tools"), Classes = { "body" }, Margin = new Thickness(0, 6, 0, 0) },
            HideToggle(ModLang.T("personal.hide.hall"), "hide.tools_hall"),
            HideToggle(ModLang.T("personal.hide.box"), "hide.tools_test"),
            new TextBlock { Text = ModLang.T("personal.hide.instance"), Classes = { "body" }, Margin = new Thickness(0, 6, 0, 0) },
            HideToggle(ModLang.T("personal.hide.mods"), "hide.instance_mods"),
            HideToggle(ModLang.T("personal.hide.worlds"), "hide.instance_worlds"),
            UiKit.Note(ModLang.T("personal.hide.note")));

        return UiKit.Page(themeCard, basicCard, fontCard, backgroundCard, titleCard, hideCard);
    }

    private Control HideToggle(string label, string key) =>
        UiKit.Toggle(label, _cfg.Flag(false, "appearance", key),
            v => { _cfg.SetFlag(v, "appearance", key); _cfg.Save(); });

    private int AppearanceIndex() => _cfg.Text("system", "appearance", "mode") switch
    {
        "light" => 1,
        "dark" => 2,
        _ => 0,
    };

    private string DetectFfmpeg()
    {
        var path = ModSystemInfo.Run("which", "ffmpeg");
        return path.Length > 0 ? ModLang.F("personal.bg.detected", path) : ModLang.T("personal.bg.notFound");
    }

    private void Highlight()
    {
        _swatchHost.Children.Clear();
        _swatchBorders.Clear();
        foreach (var theme in Themes)
        {
            var swatch = new Border
            {
                Height = 48,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.Parse(theme.Base)),
                BorderBrush = new SolidColorBrush(Color.Parse(theme.Line)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8),
                Child = new StackPanel
                {
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new Border
                        {
                            Height = 8, Width = 62, CornerRadius = new CornerRadius(3),
                            Background = new SolidColorBrush(Color.Parse(theme.Accent)),
                            HorizontalAlignment = HorizontalAlignment.Left,
                        },
                        new Border
                        {
                            Height = 5, Width = 42, CornerRadius = new CornerRadius(3),
                            Background = new SolidColorBrush(Color.Parse(theme.Line)),
                            HorizontalAlignment = HorizontalAlignment.Left,
                        },
                    },
                },
            };

            var card = new Border
            {
                Width = 148,
                Height = 116,
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1.6),
                BorderBrush = Brushes.Transparent,
                Child = new StackPanel
                {
                    Spacing = 5,
                    Children =
                    {
                        swatch,
                        new TextBlock { Text = theme.Label, FontSize = 12.5, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = theme.Description, Classes = { "dim" }, TextWrapping = TextWrapping.Wrap },
                    },
                },
            };
            card.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
                Apply(theme.Key);
            };

            _swatchBorders[theme.Key] = card;
            _swatchHost.Children.Add(card);
        }

        var current = ModTheme.Current;
        foreach (var (key, card) in _swatchBorders)
            card.BorderBrush = key == current ? UiKit.Res("QaAccentBrush", "#2B2F33") : Brushes.Transparent;

        HighlightAccents();
    }

    private void PickBackground()
    {
        _ = PickBackgroundAsync();
    }

    private async System.Threading.Tasks.Task PickBackgroundAsync()
    {
        var path = await PageSetupActions.PickFile(this, ModLang.T("personal.bg.pickTitle"));
        if (string.IsNullOrWhiteSpace(path)) return;
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp"))
        {
            ModNotify.Warning(ModLang.T("personal.bg.badType"), path);
            return;
        }
        _cfg.SetText(path, "appearance", "background_image");
        _cfg.Save();
        UpdateBackgroundName();
        ModNotify.Success(ModLang.T("personal.bg.saved"), ModLang.T("personal.bg.savedBody"));
    }

    private void ClearBackground()
    {
        _cfg.SetText("", "appearance", "background_image");
        _cfg.Save();
        UpdateBackgroundName();
        ModNotify.Info(ModLang.T("personal.bg.cleared"), "");
    }

    private void UpdateBackgroundName()
    {
        var path = _cfg.Text("", "appearance", "background_image").Trim();
        if (path.Length == 0 || !System.IO.File.Exists(path))
        {
            _bgName.Text = ModLang.T("personal.bg.none");
            return;
        }
        _bgName.Text = ModLang.F("personal.bg.current", System.IO.Path.GetFileName(path));
        ToolTip.SetTip(_bgName, path);
    }

    private void HighlightAccents()
    {
        _accentHost.Children.Clear();
        _accentBorders.Clear();
        foreach (var key in ModTheme.AccentKeys)
        {
            var color = ModTheme.AccentSwatch(key);
            var ring = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                Child = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(color),
                },
            };
            ToolTip.SetTip(ring, ModLang.T("personal.accent." + key));
            ring.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(ring).Properties.IsLeftButtonPressed) return;
                _cfg.Accent = key;
                ModTheme.Apply(_cfg.Theme, key);
                _cfg.Save();
                HighlightAccents();
            };
            _accentBorders[key] = ring;
            _accentHost.Children.Add(ring);
        }

        var current = ModTheme.CurrentAccent;
        foreach (var (key, ring) in _accentBorders)
            ring.BorderBrush = key == current ? UiKit.Res("QaTextBrush", "#1B1B1B") : Brushes.Transparent;
    }

    private void Apply(string key)
    {
        ModTheme.Apply(key, _cfg.Accent);
        _cfg.Theme = key;
        _cfg.Save();
        Highlight();
    }

    private void ApplyLockSize(bool locked)
    {
        if (TopLevel.GetTopLevel(this) is not Window window) return;
        if (locked)
        {
            window.MinWidth = window.Width;
            window.MaxWidth = window.Width;
            window.MinHeight = window.Height;
            window.MaxHeight = window.Height;
            window.CanResize = false;
        }
        else
        {
            window.MinWidth = 960;
            window.MinHeight = 620;
            window.MaxWidth = double.PositiveInfinity;
            window.MaxHeight = double.PositiveInfinity;
            window.CanResize = true;
        }
    }

    private void ApplyFont(int index)
    {
        if (TopLevel.GetTopLevel(this) is not Window window) return;
        window.FontFamily = index switch
        {
            1 => new FontFamily("Songti SC,SimSun,serif"),
            2 => new FontFamily("Heiti SC,SimHei,sans-serif"),
            3 => new FontFamily("SF Mono,Menlo,Consolas,monospace"),
            _ => new FontFamily("PingFang SC,Microsoft YaHei UI,Microsoft YaHei,Inter,Noto Sans CJK SC,sans-serif"),
        };
    }

    public void OnShown()
    {
        Highlight();
        UpdateBackgroundName();
    }
}
