using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 管理：游戏资源获取行为（下载源 / 目标文件夹 / 并发 / 速度限制）、
/// 社区资源获取行为、辅助功能。下载源与目标文件夹是真的在用，其余写进 config.json 供下载器读取。
/// </summary>
public sealed class PageSetupManage : UserControl, IRefreshablePage
{
    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly TextBlock _dirText = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sourceText = new() { Classes = { "dim" } };

    private static string[] Sources => new[]
    {
        ModLang.T("manage.src.mojangOfficial"), ModLang.T("manage.src.bmclapi"),
    };
    private static string[] Protocols => new[]
    {
        ModLang.T("manage.proto.auto"), "HTTPS", "HTTP",
    };
    private static string[] CommunitySources => new[]
    {
        ModLang.T("manage.community.modrinthFirst"), ModLang.T("manage.community.curseFirst"),
        ModLang.T("manage.community.modrinthOnly"), ModLang.T("manage.community.curseOnly"),
    };
    private static string[] NameFormats => new[]
    {
        ModLang.T("manage.name.tagged"), ModLang.T("manage.name.raw"),
    };
    private static string[] ModStyles => new[]
    {
        ModLang.T("manage.style.translated"), ModLang.T("manage.style.raw"),
    };
    private static string[] QuickDownload => new[]
    {
        ModLang.T("manage.quick.ask"), ModLang.T("manage.quick.current"), ModLang.T("manage.quick.detail"),
    };
    private static string[] LanguageModes => new[]
    {
        ModLang.T("manage.lang.launcher"), ModLang.T("manage.lang.english"), ModLang.T("manage.lang.keep"),
    };

    public PageSetupManage()
    {
        Content = Build();
        RefreshHints();
    }

    private void RefreshHints()
    {
        _dirText.Text = _cfg.GameRoot;
        _sourceText.Text = ModMirror.Id == ModMirror.MojangId ? ModLang.T("manage.now.mojang") : ModLang.T("manage.now.bmclapi");
    }

    private Control Build()
    {
        var sourceIndex = _cfg.DownloadSource == ModMirror.MojangId ? 0 : 1;

        var gameCard = UiKit.Card(ModLang.T("manage.game.title"),
            UiKit.Pick(ModLang.T("manage.game.source"), Sources, sourceIndex, index =>
            {
                _cfg.DownloadSource = index == 0 ? ModMirror.MojangId : "bmclapi";
                _cfg.Save();
                RefreshHints();
            }, 280),
            _sourceText,
            UiKit.Pick(ModLang.T("manage.game.versionSource"), Sources, sourceIndex, index =>
            {
                _cfg.SetText(index == 0 ? "mojang" : "bmclapi", "download", "version_list_source");
                _cfg.Save();
            }, 280),
            UiKit.Pick(ModLang.T("manage.game.protocol"), Protocols, _cfg.Number(0, "download", "protocol"), index =>
            {
                _cfg.SetNumber(index, "download", "protocol");
                _cfg.Save();
            }),
            UiKit.Slider(ModLang.T("manage.game.maxConn"), 1, 256, _cfg.Number(64, "download", "max_connections"),
                v => $"{(int)v}",
                v => { _cfg.SetNumber((int)v, "download", "max_connections"); _cfg.Save(); }),
            UiKit.Slider(ModLang.T("manage.game.perFile"), 1, 64, _cfg.Number(4, "download", "max_threads_per_file"),
                v => $"{(int)v}",
                v => { _cfg.SetNumber((int)v, "download", "max_threads_per_file"); _cfg.Save(); }),
            UiKit.Slider(ModLang.T("manage.game.speed"), 0, 50, _cfg.Number(0, "download", "speed_limit_mb"),
                v => v <= 0 ? ModLang.T("manage.game.noLimit") : $"{v:0} MB/s",
                v => { _cfg.SetNumber((int)v, "download", "speed_limit_mb"); _cfg.Save(); }),
            UiKit.Row(ModLang.T("manage.game.target"), new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    _dirText,
                    UiKit.Buttons(UiKit.Button(ModLang.T("manage.game.pick"), async () =>
                    {
                        var path = await PageSetupActions.PickFolder(this, ModLang.T("manage.game.pickTitle"));
                        if (string.IsNullOrWhiteSpace(path)) return;
                        _cfg.GameRoot = path;
                        _cfg.Save();
                        RefreshHints();
                    }), UiKit.Button(ModLang.T("manage.game.open"), () => PageSetupActions.OpenPath(_cfg.GameRoot))),
                },
            }),
            UiKit.Toggle(ModLang.T("manage.game.autoSelect"), _cfg.Flag(true, "download", "auto_select_after_install"),
                v => { _cfg.SetFlag(v, "download", "auto_select_after_install"); _cfg.Save(); }),
            UiKit.Toggle(ModLang.T("manage.game.clean"), _cfg.Flag(false, "download", "clean_on_reinstall"),
                v => { _cfg.SetFlag(v, "download", "clean_on_reinstall"); _cfg.Save(); }));

        var communityCard = UiKit.Card(ModLang.T("manage.community.title"),
            UiKit.Pick(ModLang.T("manage.community.source"), CommunitySources, _cfg.Number(0, "community", "source"), index =>
            {
                _cfg.SetNumber(index, "community", "source");
                _cfg.Save();
            }, 250),
            UiKit.Pick(ModLang.T("manage.community.nameFormat"), NameFormats, _cfg.Number(0, "community", "name_format"), index =>
            {
                _cfg.SetNumber(index, "community", "name_format");
                _cfg.Save();
            }, 250),
            UiKit.Pick(ModLang.T("manage.community.modStyle"), ModStyles, _cfg.Number(0, "community", "mod_style"), index =>
            {
                _cfg.SetNumber(index, "community", "mod_style");
                _cfg.Save();
            }, 280),
            UiKit.Pick(ModLang.T("manage.community.quick"), QuickDownload, _cfg.Number(0, "community", "quick_download"), index =>
            {
                _cfg.SetNumber(index, "community", "quick_download");
                _cfg.Save();
            }, 250),
            UiKit.Toggle(ModLang.T("manage.community.hideQuilt"), _cfg.Flag(true, "community", "hide_quilt"),
                v => { _cfg.SetFlag(v, "community", "hide_quilt"); _cfg.Save(); }),
            UiKit.Toggle(ModLang.T("manage.community.autoDeps"), _cfg.Flag(true, "community", "auto_deps"),
                v => { _cfg.SetFlag(v, "community", "auto_deps"); _cfg.Save(); },
                ModLang.T("manage.community.autoDepsNote")),
            UiKit.Note(ModLang.T("manage.community.note")));

        var assistCard = UiKit.Card(ModLang.T("manage.assist.title"),
            UiKit.Toggle(ModLang.T("manage.assist.updateTip"), _cfg.Flag(true, "assist", "update_tip"),
                v => { _cfg.SetFlag(v, "assist", "update_tip"); _cfg.Save(); }),
            UiKit.Toggle(ModLang.T("manage.assist.checkUpdate"), _cfg.Flag(true, "assist", "check_version_update"),
                v => { _cfg.SetFlag(v, "assist", "check_version_update"); _cfg.Save(); }),
            UiKit.Pick(ModLang.T("manage.assist.gameLang"), LanguageModes, _cfg.Number(0, "assist", "game_language"), index =>
            {
                _cfg.SetNumber(index, "assist", "game_language");
                _cfg.Save();
            }, 250),
            UiKit.Toggle(ModLang.T("manage.assist.clipboard"), _cfg.Flag(false, "assist", "clipboard_links"),
                v => { _cfg.SetFlag(v, "assist", "clipboard_links"); _cfg.Save(); }));

        return UiKit.Page(gameCard, communityCard, assistCard);
    }

    public void OnShown() => RefreshHints();
}
