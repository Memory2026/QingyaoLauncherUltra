using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · 查看日志：日志操作（导出 / 打开目录 / 清理）与本地日志列表。
/// 列表读 logs 目录，点一行就用系统默认程序打开那个文件。
/// </summary>
public sealed class PageSetupLog : UserControl, IRefreshablePage
{
    private readonly StackPanel _list = new() { Spacing = 0 };
    private readonly TextBlock _status = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    public PageSetupLog()
    {
        Content = Build();
        Reload();
    }

    private Control Build()
    {
        var infoCard = UiKit.Fold(ModLang.T("info.device"), new StackPanel
        {
            Spacing = 8,
            Children =
            {
                UiKit.Row(ModLang.T("info.k.os"), OperatingSystem.IsMacOS() ? "macOS " + ModSystemInfo.ProductVersion : Environment.OSVersion.ToString()),
                UiKit.Row(ModLang.T("info.k.model"), ModSystemInfo.Model.Length > 0 ? ModSystemInfo.Model : ModLang.T("info.unknown")),
                UiKit.Row(ModLang.T("info.sec.cpu"), ModSystemInfo.CpuName),
                UiKit.Row(ModLang.T("info.sec.mem"), ModSystemInfo.FormatGiB(ModSystemInfo.TotalMemoryBytes)),
                UiKit.Row("Java", JavaSummary()),
                UiKit.Row(ModLang.T("info.launcher"), $"Qingyao {ModBase.AppVersion}（{ModBase.BuildTag}）"),
                UiKit.Row(ModLang.T("info.k.gameDir"), ModServices.Shared.Config.GameRoot),
            },
        }, expanded: true);

        var actions = UiKit.Card(ModLang.T("log.card.actions"),
            UiKit.Buttons(
                UiKit.Button(ModLang.T("log.export"), async () =>
                {
                    var newest = NewestLog();
                    if (newest is null)
                    {
                        _status.Text = ModLang.T("log.noLogs");
                        return;
                    }

                    var target = await PageSetupActions.SaveFile(this, ModLang.T("log.export"), Path.GetFileName(newest), "log");
                    if (string.IsNullOrWhiteSpace(target)) return;
                    File.Copy(newest, target, overwrite: true);
                    _status.Text = ModLang.F("log.exported", target);
                }),
                UiKit.Button(ModLang.T("log.exportAll"), () => ZipLogs()),
                UiKit.Button(ModLang.T("log.openDir"), () => PageSetupActions.OpenPath(ModBase.LogsDir)),
                UiKit.Button(ModLang.T("log.clean"), () => Clean())),
            _status);

        var listCard = new Border { Classes = { "card" }, Padding = new Thickness(16, 14, 16, 15) };
        listCard.Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = ModLang.T("log.card.all"), Classes = { "h2" } },
                _list,
            },
        };

        return UiKit.Page(actions, infoCard, listCard);
    }

    private static string JavaSummary()
    {
        var cfg = ModServices.Shared.Config;
        if (cfg.JavaPath.Length > 0) return cfg.JavaPath;
        var detected = ModJava.Detect(cfg.GameRoot).FirstOrDefault();
        return detected is null ? ModLang.T("log.javaAuto") : ModLang.F("log.javaDetected", detected.Major.ToString(), detected.ExePath);
    }

    private string? NewestLog()
    {
        try
        {
            if (!Directory.Exists(ModBase.LogsDir)) return null;
            return new DirectoryInfo(ModBase.LogsDir).GetFiles("*.log")
                .OrderByDescending(f => f.LastWriteTime)
                .FirstOrDefault()?.FullName;
        }
        catch
        {
            return null;
        }
    }

    private void Reload()
    {
        _list.Children.Clear();
        FileInfo[] files;
        try
        {
            files = Directory.Exists(ModBase.LogsDir)
                ? new DirectoryInfo(ModBase.LogsDir).GetFiles("*.log")
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(40)
                    .ToArray()
                : Array.Empty<FileInfo>();
        }
        catch
        {
            files = Array.Empty<FileInfo>();
        }

        if (files.Length == 0)
        {
            _list.Children.Add(UiKit.Note(ModLang.T("log.empty")));
            return;
        }

        var newest = files[0].FullName;
        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var current = file.FullName == newest;
            var row = new Border
            {
                Padding = new Thickness(2, 7, 2, 7),
                BorderBrush = UiKit.Res("QaLineBrush", "#E6E6E6"),
                BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0),
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = file.LastWriteTime.ToString("yyyy/MM/dd HH:mm:ss") + (current ? ModLang.T("log.current") : ""),
                            FontSize = 12.5,
                            FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal,
                        },
                        new TextBlock
                        {
                            Text = file.FullName + "　·　" + PageSetupActions.Human(file.Length),
                            Classes = { "dim" },
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        },
                    },
                },
            };
            row.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
                try
                {
                    if (OperatingSystem.IsMacOS()) Process.Start("open", "\"" + file.FullName + "\"");
                    else Process.Start(new ProcessStartInfo(file.FullName) { UseShellExecute = true });
                    _status.Text = ModLang.F("log.opened", file.Name);
                }
                catch (Exception ex)
                {
                    _status.Text = ModLang.F("log.openFail", ex.Message);
                }
            };
            _list.Children.Add(row);
        }
    }

    private void ZipLogs()
    {
        try
        {
            var target = Path.Combine(Path.GetTempPath(), $"qingyao-logs-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            var sb = new StringBuilder();
            foreach (var file in new DirectoryInfo(ModBase.LogsDir).GetFiles("*.log").OrderByDescending(f => f.LastWriteTime).Take(10))
            {
                sb.AppendLine("===== " + file.Name + " =====");
                sb.AppendLine(File.ReadAllText(file.FullName));
                sb.AppendLine();
            }

            File.WriteAllText(target, sb.ToString(), new UTF8Encoding(false));
            PageSetupActions.RevealFile(target);
            _status.Text = ModLang.F("log.zipDone", target);
        }
        catch (Exception ex)
        {
            _status.Text = ModLang.F("log.zipFail", ex.Message);
        }
    }

    private void Clean()
    {
        try
        {
            if (!Directory.Exists(ModBase.LogsDir)) return;
            var files = new DirectoryInfo(ModBase.LogsDir).GetFiles("*.log")
                .OrderByDescending(f => f.LastWriteTime)
                .Skip(3)
                .ToArray();
            foreach (var file in files) file.Delete();
            _status.Text = ModLang.F("log.cleanDone", files.Length.ToString());
            Reload();
        }
        catch (Exception ex)
        {
            _status.Text = ModLang.F("log.cleanFail", ex.Message);
        }
    }

    public void OnShown() => Reload();
}
