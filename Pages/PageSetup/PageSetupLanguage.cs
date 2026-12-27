using System;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 语言：从 Languages/*.json 里选界面词条（跟随系统 / 简中 / 繁中 / 英文）。
/// 选中后马上重建导航和当前页；没翻译到的键会回退简体中文。
/// </summary>
public sealed class PageSetupLanguage : UserControl, IRefreshablePage
{
    private static readonly string[] Regions =
    {
        "跟随系统区域格式",
        "zh-CN · 2026/12/27",
        "en-US · 12/27/2026",
    };

    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly TextBlock _status = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    public PageSetupLanguage()
    {
        Content = Build();
        UpdateStatus();
    }

    private Control Build()
    {
        var langs = new[]
        {
            ModLang.T("lang.opt.system"),
            ModLang.T("lang.opt.zh_hans"),
            ModLang.T("lang.opt.zh_hant"),
            ModLang.T("lang.opt.en"),
        };

        var card = UiKit.Card(ModLang.T("lang.title"),
            UiKit.Pick(ModLang.T("lang.ui"), langs, CurrentIndex(), OnLanguagePicked, 320),
            UiKit.Pick(ModLang.T("lang.region"), Regions, _cfg.Number(0, "language", "region"), index =>
            {
                _cfg.SetNumber(index, "language", "region");
                _cfg.Save();
                UpdateStatus();
            }, 260),
            _status);

        var intro = UiKit.Card(ModLang.T("lang.about"),
            UiKit.Note(ModLang.T("lang.intro")),
            UiKit.Note(ModLang.T("lang.note1")),
            UiKit.Note(ModLang.T("lang.note2")),
            UiKit.Buttons(
                UiKit.Button(ModLang.T("lang.open"), () =>
                    PageSetupActions.OpenPath(Path.Combine(AppContext.BaseDirectory, "Languages"))),
                UiKit.Button(ModLang.T("lang.check"), () =>
                    _status.Text = CultureInfo.CurrentUICulture.DisplayName + " · " + CultureInfo.CurrentUICulture.Name)));

        return UiKit.Page(card, intro);
    }

    private int CurrentIndex()
    {
        var index = _cfg.Number(0, "language", "ui");
        return index < 0 || index > 3 ? 0 : index;
    }

    private void OnLanguagePicked(int index)
    {
        _cfg.SetNumber(index, "language", "ui");
        _cfg.Save();

        // 0 跟随系统；1~3 直接对应词条文件。SetCode 会抛 Changed，主窗口据此换字并重建本页。
        ModLang.SetCode(index switch
        {
            1 => ModLang.ZhHans,
            2 => ModLang.ZhHant,
            3 => ModLang.En,
            _ => SystemLanguage(),
        });
    }

    private static string SystemLanguage()
    {
        var name = CultureInfo.CurrentUICulture.Name;
        if (!name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return name.Length == 0 ? ModLang.ZhHans : ModLang.En;
        return name.Contains("TW", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("HK", StringComparison.OrdinalIgnoreCase)
            ? ModLang.ZhHant
            : ModLang.ZhHans;
    }

    private void UpdateStatus()
    {
        _status.Text = ModLang.F("lang.now", ModLang.DisplayName(ModLang.Code), ModLang.Code);
    }

    public void OnShown() => UpdateStatus();
}
