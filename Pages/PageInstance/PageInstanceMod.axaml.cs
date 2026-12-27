using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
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
namespace Qingyao;

/// <summary>
/// 本地模组管理：扫描 <c>mods</c> 目录、安装 / 启用 / 禁用 / 删除。
/// 不做在线下载（CurseForge / Modrinth 还没迁移），只负责本地文件这一层。
/// </summary>
public partial class PageInstanceMod : UserControl
{
    private sealed record ModEntry(string Path, string Name, long Size, bool Enabled, bool IsDirectory);

    private readonly ModServices _services = ModServices.Shared;

    public PageInstanceMod()
    {
        AvaloniaXamlLoader.Load(this);

        C<Button>("RefreshModsButton")!.Click += (_, _) => Refresh();
        C<Button>("InstallModButton")!.Click += async (_, _) => await InstallAsync();
        C<Button>("OpenModsDirButton")!.Click += (_, _) => OpenModsDir();
        C<Button>("ModSearchButton")!.Click += async (_, _) => await SearchAsync();
        C<TextBox>("ModSearchBox")!.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) await SearchAsync();
        };

        Refresh();
    }

    private T? C<T>(string name) where T : Control => this.FindControl<T>(name);

    private string ModsDir
    {
        get
        {
            var dir = Path.Combine(ModInstance.Current(_services.Config), "mods");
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

    // ---------- Modrinth 在线搜索 / 下载 ----------
    private string GameVersion => string.IsNullOrWhiteSpace(_services.Config.SelectedVersion)
        ? "1.21.1"
        : _services.Config.SelectedVersion;

    private void SetSearchStatus(string text) => C<TextBlock>("ModSearchStatus")!.Text = text;

    private static string Human(long n) => n >= 1_000_000
        ? (n / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "M"
        : n >= 1_000 ? (n / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "k" : n.ToString(CultureInfo.InvariantCulture);

    private async Task SearchAsync()
    {
        var query = (C<TextBox>("ModSearchBox")!.Text ?? "").Trim();
        if (query.Length == 0)
        {
            SetSearchStatus("先输一个模组名字。");
            return;
        }

        var button = C<Button>("ModSearchButton")!;
        button.IsEnabled = false;
        SetSearchStatus($"正在 Modrinth 上搜「{query}」…");

        try
        {
            var url = "https://api.modrinth.com/v2/search?limit=12&query=" + Uri.EscapeDataString(query)
                      + "&facets=" + Uri.EscapeDataString("[[\"project_type:mod\"]]");
            var json = await _services.Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var hits = doc.RootElement.GetProperty("hits").EnumerateArray().ToList();

            var list = C<StackPanel>("ModResultList")!;
            list.Children.Clear();
            C<ScrollViewer>("ModResultScroll")!.IsVisible = hits.Count > 0;

            if (hits.Count == 0)
            {
                SetSearchStatus("没搜到相关模组，换个关键词试试。");
                return;
            }

            foreach (var hit in hits)
            {
                var id = hit.GetProperty("project_id").GetString() ?? "";
                var slug = hit.TryGetProperty("slug", out var sl) ? sl.GetString() ?? "" : "";
                var title = hit.GetProperty("title").GetString() ?? "未命名";
                var desc = hit.GetProperty("description").GetString() ?? "";
                var author = hit.GetProperty("author").GetString() ?? "";
                var downloads = hit.TryGetProperty("downloads", out var dl) ? dl.GetInt64() : 0;
                list.Children.Add(BuildResultRow(id, slug, title, desc, author, downloads));
            }

            SetSearchStatus($"找到 {hits.Count} 个结果 · 下载目标：mods 目录，优先匹配 {GameVersion}。");
        }
        catch (Exception ex)
        {
            SetSearchStatus($"搜索失败：{ex.Message}");
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private Control BuildResultRow(string id, string slug, string title, string desc, string author, long downloads)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Brush("QaTextBrush") });
        text.Children.Add(new TextBlock
        {
            Text = $"{author} · ↓{Human(downloads)} · {desc}",
            Classes = { "dim" },
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 560,
        });
        grid.Children.Add(text);

        var download = new Button
        {
            Content = "下载",
            Theme = Application.Current?.Resources["QaGhostButton"] as ControlTheme,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        Grid.SetColumn(download, 1);
        download.Click += async (_, _) => await DownloadModAsync(id, slug, title, download);
        grid.Children.Add(download);

        return new Border
        {
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 2),
            Child = grid,
        };
    }

    private static IBrush? Brush(string key) => Application.Current?.Resources[key] as IBrush;

    private async Task DownloadModAsync(string projectId, string slug, string title, Button button)
    {
        button.IsEnabled = false;
        button.Content = "…";
        SetSearchStatus($"正在找 {title} 的适配版本…");

        try
        {
            // 先按当前游戏版本挑，挑不到就退回这个模组最新的一个文件
            var candidates = new[]
            {
                $"https://api.modrinth.com/v2/project/{projectId}/version?game_versions=%5B%22{Uri.EscapeDataString(GameVersion)}%22%5D",
                $"https://api.modrinth.com/v2/project/{projectId}/version",
            };

            JsonDocument? picked = null;
            foreach (var url in candidates)
            {
                try
                {
                    var json = await _services.Http.GetStringAsync(url);
                    var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                    {
                        picked = doc;
                        break;
                    }
                    doc.Dispose();
                }
                catch { /* 换下一个来源 */ }
            }

            if (picked is null)
            {
                SetSearchStatus($"{title} 没有可下载的文件。");
                return;
            }

            using (picked)
            {
                var version = picked.RootElement[0];
                var files = version.GetProperty("files").EnumerateArray().ToList();
                var file = files.FirstOrDefault(f => f.TryGetProperty("primary", out var p) && p.GetBoolean());
                if (file.ValueKind == JsonValueKind.Undefined) file = files.FirstOrDefault();
                if (file.ValueKind == JsonValueKind.Undefined)
                {
                    SetSearchStatus($"{title} 这个版本没有附带 jar。");
                    return;
                }

                var fileName = file.GetProperty("filename").GetString() ?? $"{slug}.jar";
                var downloadUrl = file.GetProperty("url").GetString() ?? "";
                var versionName = version.TryGetProperty("version_number", out var vn) ? vn.GetString() ?? "" : "";

                var target = Path.Combine(ModsDir, fileName);
                var temp = target + ".part";
                SetSearchStatus($"正在下载 {fileName}（{versionName}）…");

                var bytes = await _services.Http.GetByteArrayAsync(downloadUrl);
                await File.WriteAllBytesAsync(temp, bytes);
                File.Move(temp, target, overwrite: true);

                SetSearchStatus($"已下载 {fileName} 到 mods 目录（{bytes.Length / 1024 / 1024d:0.0} MB），共 {bytes.Length:N0} 字节。");
                button.Content = "已下载";
                Refresh();
            }
        }
        catch (Exception ex)
        {
            SetSearchStatus($"下载失败：{ex.Message}");
            button.IsEnabled = true;
            button.Content = "下载";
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
