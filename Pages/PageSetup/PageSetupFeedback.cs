using System;
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 反馈：把「出问题该怎么把信息给到开发者」做成一步就能完成的事——复制诊断信息、打包日志。
/// </summary>
public sealed class PageSetupFeedback : UserControl, IRefreshablePage
{
    private readonly TextBlock _status = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    public PageSetupFeedback()
    {
        Content = Build();
    }

    private Control Build()
    {
        var card = UiKit.Card(ModLang.T("fb.card.title"),
            UiKit.Note(ModLang.T("fb.note")),
            UiKit.Buttons(
                UiKit.Button(ModLang.T("fb.copy"), async () =>
                {
                    var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                    if (clipboard is null) return;
                    await clipboard.SetTextAsync(Diagnostic());
                    _status.Text = ModLang.T("fb.copied");
                }, primary: true),
                UiKit.Button(ModLang.T("fb.packLogs"), () => PageSetupActions.OpenPath(ModBase.LogsDir)),
                UiKit.Button(ModLang.T("fb.openData"), () => PageSetupActions.OpenPath(ModBase.DataDir))),
            _status,
            UiKit.Hint(ModLang.T("fb.hint")));

        var diagCard = UiKit.Card(ModLang.T("fb.diag.title"),
            new TextBox
            {
                Text = Diagnostic(),
                IsReadOnly = true,
                AcceptsReturn = true,
                Height = 190,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("SF Mono,Menlo,Consolas,monospace"),
                FontSize = 11.5,
                VerticalContentAlignment = VerticalAlignment.Top,
            });

        return UiKit.Page(card, diagCard);
    }

    private static string Diagnostic()
    {
        var cfg = ModServices.Shared.Config;
        var sb = new StringBuilder();
        sb.AppendLine(ModLang.F("fb.diag.header", ModBase.AppVersion, ModBase.BuildTag));
        sb.AppendLine(ModLang.F("fb.diag.os",
            OperatingSystem.IsMacOS() ? "macOS " + ModSystemInfo.ProductVersion : Environment.OSVersion.ToString(),
            ModSystemInfo.Model));
        sb.AppendLine(ModLang.F("fb.diag.cpu", ModSystemInfo.CpuName, Environment.ProcessorCount.ToString()));
        sb.AppendLine(ModLang.F("fb.diag.mem", ModSystemInfo.FormatGiB(ModSystemInfo.TotalMemoryBytes)));
        sb.AppendLine(ModLang.F("fb.diag.runtime", Environment.Version.ToString(),
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString()));
        sb.AppendLine(ModLang.F("fb.diag.gameRoot", cfg.GameRoot));
        sb.AppendLine(ModLang.F("fb.diag.version",
            cfg.SelectedVersion.Length > 0 ? cfg.SelectedVersion : ModLang.T("fb.diag.none")));
        sb.AppendLine(ModLang.F("fb.diag.java",
            cfg.JavaPath.Length > 0 ? cfg.JavaPath : ModLang.T("fb.diag.auto"), cfg.MemoryMb.ToString()));
        sb.AppendLine(ModLang.F("fb.diag.accounts", cfg.Accounts.Count.ToString(),
            cfg.ActiveAccount?.Name ?? ModLang.T("fb.diag.noAccount")));
        sb.AppendLine(ModLang.F("fb.diag.config", ModBase.ConfigPath));
        sb.AppendLine(ModLang.F("fb.diag.logs", ModBase.LogsDir));
        return sb.ToString();
    }

    public void OnShown()
    {
    }
}
