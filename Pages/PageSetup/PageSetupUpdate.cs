using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 软件更新：更新通道与当前版本。这一版没有内置更新源（不联网检查），
/// 所以这里如实显示本地版本，并给出「查看更新日志 / 打开安装目录」这类能做的事。
/// </summary>
public sealed class PageSetupUpdate : UserControl, IRefreshablePage
{
    private static string[] Channels => new[]
    {
        ModLang.T("update.ch.release"), ModLang.T("update.ch.beta"), ModLang.T("update.ch.snapshot"),
    };

    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly TextBlock _status = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    public PageSetupUpdate()
    {
        Content = Build();
        UpdateStatus();
    }

    private Control Build()
    {
        var channelCard = UiKit.Card(ModLang.T("update.card.channel"),
            UiKit.Pick(ModLang.T("update.channel"), Channels, _cfg.Number(0, "update", "channel"), index =>
            {
                _cfg.SetNumber(index, "update", "channel");
                _cfg.Save();
                UpdateStatus();
            }, 220),
            UiKit.Pick(ModLang.T("update.autoTitle"), new[] { ModLang.T("update.auto.download"), ModLang.T("update.auto.prompt"), ModLang.T("update.auto.off") },
                _cfg.Number(0, "update", "auto"), index =>
                {
                    _cfg.SetNumber(index, "update", "auto");
                    _cfg.Save();
                }, 220),
            UiKit.Note(ModLang.T("update.note")));

        var versionCard = UiKit.Card("Qingyao", 
            new TextBlock
            {
                Text = $"Qingyao {ModBase.AppVersion}（{ModBase.BuildTag}）",
                FontSize = 16,
                FontWeight = FontWeight.SemiBold,
            },
            _status,
            UiKit.Buttons(
                UiKit.Button(ModLang.T("update.check"), () =>
                {
                    UpdateStatus();
                    ModNotify.Info(ModLang.T("update.infoTitle"), ModLang.T("update.infoBody"));
                }),
                UiKit.Button(ModLang.T("update.openBuild"), () => PageSetupActions.OpenPath(AppContext.BaseDirectory)),
                UiKit.Button(ModLang.T("update.openProject"), () => PageSetupActions.OpenPath(ModBase.HomeDir))));

        return UiKit.Page(channelCard, versionCard);
    }

    private void UpdateStatus()
    {
        var channel = Channels[Math.Clamp(_cfg.Number(0, "update", "channel"), 0, Channels.Length - 1)];
        var build = System.IO.File.GetLastWriteTime(Environment.ProcessPath ?? "").ToString("yyyy/MM/dd HH:mm");
        _status.Text = ModLang.F("update.status", channel, build);
    }

    public void OnShown() => UpdateStatus();
}
