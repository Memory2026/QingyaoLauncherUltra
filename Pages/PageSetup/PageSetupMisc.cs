using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 杂项：系统（公告 / 日志行数 / 设置导入导出 / 重置提示）、网络（DoH / 代理）、调试选项。
/// 导入导出与打开配置文件是真做的，其余写进 config.json。
/// </summary>
public sealed class PageSetupMisc : UserControl, IRefreshablePage
{
    private static string[] Announcements => new[]
    {
        ModLang.T("misc.ann.all"), ModLang.T("misc.ann.important"), ModLang.T("misc.ann.none"),
    };
    private static string[] Proxies => new[]
    {
        ModLang.T("misc.proxy.none"), ModLang.T("misc.proxy.system"), ModLang.T("misc.proxy.custom"),
    };

    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly TextBlock _status = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    public PageSetupMisc()
    {
        Content = Build();
    }

    private Control Build()
    {
        var systemCard = UiKit.Card(ModLang.T("misc.card.system"),
            UiKit.Pick(ModLang.T("misc.announcement"), Announcements, _cfg.Number(1, "misc", "announcement"), index =>
            {
                _cfg.SetNumber(index, "misc", "announcement");
                _cfg.Save();
            }, 240),
            UiKit.Slider(ModLang.T("misc.logLines"), 50, 2000, _cfg.Number(300, "misc", "log_lines"),
                v => ModLang.F("misc.logLinesUnit", ((int)v).ToString()),
                v => { _cfg.SetNumber((int)v, "misc", "log_lines"); _cfg.Save(); }),
            UiKit.Toggle(ModLang.T("misc.noHwAccel"), _cfg.Flag(false, "misc", "disable_hwaccel"),
                v => { _cfg.SetFlag(v, "misc", "disable_hwaccel"); _cfg.Save(); },
                ModLang.T("misc.noHwAccelNote")),
            UiKit.Toggle(ModLang.T("misc.telemetry"), _cfg.Flag(false, "misc", "telemetry"),
                v => { _cfg.SetFlag(v, "misc", "telemetry"); _cfg.Save(); },
                ModLang.T("misc.telemetryNote")),
            UiKit.Buttons(
                UiKit.Button(ModLang.T("misc.export"), async () => await ExportAsync()),
                UiKit.Button(ModLang.T("misc.import"), async () => await ImportAsync()),
                UiKit.Button(ModLang.T("misc.openConfig"), () => PageSetupActions.RevealFile(ModBase.ConfigPath)),
                UiKit.Button(ModLang.T("misc.resetNotices"), () =>
                {
                    _cfg.Root.Remove("notices");
                    _cfg.Save();
                    _status.Text = ModLang.T("misc.resetDone");
                })),
            _status);

        var networkCard = UiKit.Card(ModLang.T("misc.card.network"),
            UiKit.Toggle(ModLang.T("misc.doh"), _cfg.Flag(false, "network", "doh"),
                v => { _cfg.SetFlag(v, "network", "doh"); _cfg.Save(); }),
            UiKit.Pick(ModLang.T("misc.proxy"), Proxies, _cfg.Number(0, "network", "proxy"), index =>
            {
                _cfg.SetNumber(index, "network", "proxy");
                _cfg.Save();
                _status.Text = index == 2 ? ModLang.T("misc.proxyCustomHint") : ModLang.F("misc.proxyNow", Proxies[index]);
            }, 220),
            UiKit.Field(ModLang.T("misc.proxyAddress"), _cfg.Text("", "network", "proxy_address"), "http://127.0.0.1:7890",
                text => { _cfg.SetText(text, "network", "proxy_address"); _cfg.Save(); }));

        var debugCard = UiKit.Fold(ModLang.T("misc.card.debug"), new StackPanel
        {
            Spacing = 10,
            Children =
            {
                UiKit.Slider(ModLang.T("misc.animSpeed"), 50, 200, _cfg.Number(100, "misc", "animation_speed"),
                    v => $"{v:0}%",
                    v => { _cfg.SetNumber((int)v, "misc", "animation_speed"); _cfg.Save(); }),
                UiKit.Toggle(ModLang.T("misc.noCopy"), _cfg.Flag(false, "debug", "no_copy"),
                    v => { _cfg.SetFlag(v, "debug", "no_copy"); _cfg.Save(); }),
                UiKit.Toggle(ModLang.T("misc.debugMode"), _cfg.Flag(false, "debug", "enabled"),
                    v => { _cfg.SetFlag(v, "debug", "enabled"); _cfg.Save(); },
                    ModLang.T("misc.debugModeNote")),
                UiKit.Toggle(ModLang.T("misc.addDelay"), _cfg.Flag(false, "debug", "add_delay"),
                    v => { _cfg.SetFlag(v, "debug", "add_delay"); _cfg.Save(); }),
            },
        });

        return UiKit.Page(systemCard, networkCard, debugCard);
    }

    private async System.Threading.Tasks.Task ExportAsync()
    {
        try
        {
            var target = await PageSetupActions.SaveFile(this, ModLang.T("misc.exportTitle"), "qingyao-config.json", "json");
            if (string.IsNullOrWhiteSpace(target)) return;
            _cfg.Save();
            File.Copy(ModBase.ConfigPath, target, overwrite: true);
            _status.Text = ModLang.F("misc.exported", target);
        }
        catch (Exception ex)
        {
            _status.Text = ModLang.F("misc.exportFail", ex.Message);
        }
    }

    private async System.Threading.Tasks.Task ImportAsync()
    {
        try
        {
            var source = await PageSetupActions.PickFile(this, ModLang.T("misc.importTitle"));
            if (string.IsNullOrWhiteSpace(source)) return;
            var text = File.ReadAllText(source);
            if (System.Text.Json.Nodes.JsonNode.Parse(text) is not System.Text.Json.Nodes.JsonObject)
            {
                _status.Text = ModLang.T("misc.importBad");
                return;
            }

            var backup = ModBase.ConfigPath + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            if (File.Exists(ModBase.ConfigPath)) File.Copy(ModBase.ConfigPath, backup, overwrite: true);
            File.Copy(source, ModBase.ConfigPath, overwrite: true);
            _status.Text = ModLang.F("misc.imported", Path.GetFileName(backup));
        }
        catch (Exception ex)
        {
            _status.Text = ModLang.F("misc.importFail", ex.Message);
        }
    }

    public void OnShown()
    {
    }
}
