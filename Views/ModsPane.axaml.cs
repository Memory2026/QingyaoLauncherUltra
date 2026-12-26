using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Qingyao.Core;

namespace Qingyao.Views;

/// <summary>
/// 本地模组管理：扫描 <c>mods</c> 目录、安装 / 启用 / 禁用 / 删除。
/// 不做在线下载（CurseForge / Modrinth 还没迁移），只负责本地文件这一层。
/// </summary>
public partial class ModsPane : UserControl
{
    private sealed record ModEntry(string Path, string Name, long Size, bool Enabled, bool IsDirectory);

    private readonly AppServices _services = AppServices.Shared;

    public ModsPane()
    {
        AvaloniaXamlLoader.Load(this);

        C<Button>("RefreshModsButton")!.Click += (_, _) => Refresh();
        C<Button>("InstallModButton")!.Click += async (_, _) => await InstallAsync();
        C<Button>("OpenModsDirButton")!.Click += (_, _) => OpenModsDir();

        Refresh();
    }

    private T? C<T>(string name) where T : Control => this.FindControl<T>(name);

    private string ModsDir
    {
        get
        {
            var dir = Path.Combine(_services.Config.GameRoot, "mods");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public void Refresh()
    {
        var dir = ModsDir;
        C<TextBlock>("ModsPathText")!.Text = $"目录：{dir}";

        var list = C<StackPanel>("ModList")!;
        list.Children.Clear();

        ModEntry[] entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(dir)
                .Where(p => !Path.GetFileName(p).StartsWith(".", StringComparison.Ordinal))
                .Select(p =>
                {
                    var name = Path.GetFileName(p);
                    var enabled = !name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                    var isDir = Directory.Exists(p);
                    long size = 0;
                    if (!isDir)
                    {
                        try { size = new FileInfo(p).Length; } catch { }
                    }
                    var display = enabled ? name : name[..^".disabled".Length];
                    return new ModEntry(p, display, size, enabled, isDir);
                })
                .OrderByDescending(e => e.Enabled)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            C<TextBlock>("ModsStatus")!.Text = $"读取 mods 目录失败：{ex.Message}";
            return;
        }

        C<TextBlock>("ModsTitle")!.Text = entries.Length == 0 ? "本机模组" : $"本机模组（{entries.Length}）";

        if (entries.Length == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = "这个 mods 目录还是空的。点右上角「安装模组…」挑一个 .jar，或者直接把文件拖到目录里。",
                Classes = { "dim" },
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 10),
            });
            C<TextBlock>("ModsStatus")!.Text = "已启用 0 个。";
            return;
        }

        foreach (var entry in entries)
            list.Children.Add(BuildRow(entry));

        var enabledCount = entries.Count(e => e.Enabled);
        C<TextBlock>("ModsStatus")!.Text = $"已启用 {enabledCount} 个，已禁用 {entries.Length - enabledCount} 个。";
    }

    private Control BuildRow(ModEntry entry)
    {
        var name = new TextBlock
        {
            Text = entry.Name,
            FontSize = 14,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = entry.Enabled
                ? (IBrush?)Application.Current?.Resources["QaTextBrush"]
                : (IBrush?)Application.Current?.Resources["QaMutedBrush"],
        };

        var meta = new TextBlock
        {
            Text = $"{FormatSize(entry.Size)}　{(entry.Enabled ? "已启用" : "已禁用")}",
            Classes = { "dim" },
            FontSize = 12,
        };

        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { name, meta } };

        var toggle = new Button
        {
            Content = entry.Enabled ? "禁用" : "启用",
            Theme = (ControlTheme?)Application.Current?.Resources["QaButton"],
            Height = 30,
            MinWidth = 62,
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.Click += (_, _) => Toggle(entry);

        var open = new Button
        {
            Content = "定位",
            Theme = (ControlTheme?)Application.Current?.Resources["QaGhostButton"],
            Height = 30,
            MinWidth = 54,
            VerticalAlignment = VerticalAlignment.Center,
        };
        open.Click += (_, _) => Reveal(entry.Path);

        var del = new Button
        {
            Content = "删除",
            Theme = (ControlTheme?)Application.Current?.Resources["QaGhostButton"],
            Height = 30,
            MinWidth = 54,
            VerticalAlignment = VerticalAlignment.Center,
        };
        del.Click += (_, _) => Delete(entry);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"),
            ColumnSpacing = 6,
            Margin = new Thickness(6, 3),
        };
        grid.Children.Add(info);
        Grid.SetColumn(toggle, 1);
        Grid.SetColumn(open, 2);
        Grid.SetColumn(del, 3);
        grid.Children.Add(toggle);
        grid.Children.Add(open);
        grid.Children.Add(del);

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = (IBrush?)Application.Current?.Resources["QaSurface2Brush"],
            Padding = new Thickness(10, 6),
            Child = grid,
        };
    }

    private void Toggle(ModEntry entry)
    {
        try
        {
            if (entry.Enabled)
            {
                File.Move(entry.Path, entry.Path + ".disabled");
            }
            else
            {
                var target = entry.Path[..^".disabled".Length];
                File.Move(entry.Path, target);
            }
            Refresh();
        }
        catch (Exception ex)
        {
            C<TextBlock>("ModsStatus")!.Text = $"操作失败：{ex.Message}";
        }
    }

    private void Delete(ModEntry entry)
    {
        try
        {
            if (entry.IsDirectory) Directory.Delete(entry.Path, true);
            else File.Delete(entry.Path);
            Refresh();
        }
        catch (Exception ex)
        {
            C<TextBlock>("ModsStatus")!.Text = $"删除失败：{ex.Message}";
        }
    }

    private void Reveal(string path)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                System.Diagnostics.Process.Start("open", new[] { "-R", path });
            else if (OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start("explorer.exe", new[] { $"/select,\"{path}\"" });
            else
                System.Diagnostics.Process.Start("xdg-open", new[] { Path.GetDirectoryName(path)! });
        }
        catch (Exception ex)
        {
            C<TextBlock>("ModsStatus")!.Text = $"打开失败：{ex.Message}";
        }
    }

    private void OpenModsDir()
    {
        var dir = ModsDir;
        try
        {
            if (OperatingSystem.IsMacOS()) System.Diagnostics.Process.Start("open", new[] { dir });
            else if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start("explorer.exe", new[] { dir });
            else System.Diagnostics.Process.Start("xdg-open", new[] { dir });
        }
        catch (Exception ex)
        {
            C<TextBlock>("ModsStatus")!.Text = $"打开失败：{ex.Message}";
        }
    }

    private async Task InstallAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is not { } storage)
        {
            C<TextBlock>("ModsStatus")!.Text = "当前窗口不支持文件选择。";
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要安装的模组",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Minecraft 模组") { Patterns = new[] { "*.jar" } },
                FilePickerFileTypes.All,
            },
        });

        if (files.Count == 0) return;

        var dir = ModsDir;
        var copied = 0;
        var skipped = 0;
        foreach (var file in files)
        {
            var source = file.TryGetLocalPath();
            if (string.IsNullOrEmpty(source)) { skipped++; continue; }
            try
            {
                var target = Path.Combine(dir, Path.GetFileName(source));
                File.Copy(source, target, overwrite: true);
                copied++;
            }
            catch
            {
                skipped++;
            }
        }

        Refresh();
        var note = skipped > 0 ? $"（{skipped} 个没拷成功）" : "";
        C<TextBlock>("ModsStatus")!.Text = $"已安装 {copied} 个模组到 mods 目录{note}。";
    }

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "—";
        string[] units = { "B", "KB", "MB", "GB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString(unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[unit];
    }
}
