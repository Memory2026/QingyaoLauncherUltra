using System;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 联机：这一版没有内置大厅后端，这里放「下次启动直接进服务器」这类真能用的东西，
/// 并把大厅入口指向工具页。
/// </summary>
public sealed class PageSetupLink : UserControl, IRefreshablePage
{
    private static string[] Modes => new[] { ModLang.T("link.mode.none"), ModLang.T("link.mode.auto") };

    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly TextBlock _status = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    public PageSetupLink()
    {
        Content = Build();
        UpdateStatus();
    }

    private Control Build()
    {
        var serverCard = UiKit.Card(ModLang.T("link.card.server"),
            UiKit.Pick(ModLang.T("link.mode"), Modes, _cfg.Flag(false, "launch", "auto_server") ? 1 : 0, index =>
            {
                _cfg.SetFlag(index == 1, "launch", "auto_server");
                if (index == 0) _cfg.SetText("", "launch", "server");
                _cfg.Save();
                UpdateStatus();
            }, 300),
            UiKit.Field(ModLang.T("link.address"), _cfg.Text("", "launch", "server"), ModLang.T("link.addressHint"),
                text =>
                {
                    _cfg.SetText(text, "launch", "server");
                    _cfg.Save();
                    UpdateStatus();
                }),
            _status,
            UiKit.Note(ModLang.T("link.note")));

        var hallCard = UiKit.Card(ModLang.T("link.card.hall"),
            UiKit.Note(ModLang.T("link.hall.note")),
            UiKit.Buttons(
                UiKit.Button(ModLang.T("link.goto"), () => ModNotify.Info(ModLang.T("link.gotoTitle"), ModLang.T("link.gotoBody"))),
                UiKit.Button(ModLang.T("link.copyIp"), async () =>
                {
                    var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                    if (clipboard is null) return;
                    await clipboard.SetTextAsync("查看本机公网地址：https://ip.sb");
                    _status.Text = ModLang.T("link.copiedIp");
                })));

        return UiKit.Page(serverCard, hallCard);
    }

    private void UpdateStatus()
    {
        var on = _cfg.Flag(false, "launch", "auto_server");
        var server = _cfg.Text("", "launch", "server").Trim();
        _status.Text = on && server.Length > 0
            ? ModLang.F("link.status.on", server)
            : ModLang.T("link.status.off");
    }

    public void OnShown() => UpdateStatus();
}
