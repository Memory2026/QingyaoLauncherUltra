using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Qingyao;

/// <summary>
/// 实例设置里的资源页：模组 / 资源包 / 光影包 / 投影原图 / 存档 / 截图 / 服务器。
/// 版式照 PCL-CE：整宽搜索框 → 按钮行 → 单张白卡（胶囊 tab + 排序 + 图标行）。
/// </summary>
public sealed partial class PageInstanceSetup
{
    private enum ResKind { Mods, Packs, Shaders, Schematics }

    private static readonly Color InkGray = Color.Parse("#9A9EA3");
    private static readonly Color InkDeep = Color.Parse("#55595D");
    private static readonly Color InkFaint = Color.Parse("#A8ACB1");
    private static readonly Color ChipBack = Color.Parse("#F0F0F2");

    private static readonly HttpClient SrvHttp = new() { Timeout = TimeSpan.FromSeconds(7) };

    // ═══════════════════════════ 通用小件 ═══════════════════════════

    /// <summary>整宽搜索框：白底细边 + 放大镜 + 无边框输入（文字由 QaTextBox 模板垂直居中）。</summary>
    private static Control SearchBox(string watermark, Action<string> changed)
    {
        var box = new TextBox
        {
            Watermark = watermark,
            FontSize = 12.8,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinHeight = 34,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        box.TextChanged += (_, _) => changed(box.Text ?? "");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var icon = QaIcon.Make("search", 15, new SolidColorBrush(InkGray), 1.6);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 8, 0);
        grid.Children.Add(icon);
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);

        return new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(LineSoft),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 0, 12, 0),
            Height = 38,
            Child = grid,
        };
    }

    /// <summary>胶囊 tab：选中深色实心白字，未选浅灰底。</summary>
    private static Control PillTabs(IEnumerable<(string Text, int Value)> tabs, int current, Action<int> pick)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var (text, value) in tabs)
        {
            var active = value == current;
            var pill = new Border
            {
                CornerRadius = new CornerRadius(24),
                Padding = new Thickness(13, 4, 13, 5),
                Background = new SolidColorBrush(active ? TextDark : ChipBack),
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 12.2,
                    Foreground = new SolidColorBrush(active ? Colors.White : Color.Parse("#6E7276")),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            pill.Tapped += (_, e) => { e.Handled = true; pick(value); };
            panel.Children.Add(pill);
        }
        return panel;
    }

    /// <summary>右侧「⇅ 排序：xxx」，点一下换一种排法。</summary>
    private static Control SortChip(string text, Action click)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var ico = QaIcon.Make("sort", 13, new SolidColorBrush(InkGray), 1.6);
        ico.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(ico);
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11.8,
            Foreground = new SolidColorBrush(InkGray),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var chip = new Border
        {
            Padding = new Thickness(6, 3, 6, 3),
            CornerRadius = new CornerRadius(6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Background = Brushes.Transparent,
            Child = panel,
        };
        chip.PointerEntered += (_, _) => chip.Background = new SolidColorBrush(Color.Parse("#F4F4F6"));
        chip.PointerExited += (_, _) => chip.Background = Brushes.Transparent;
        chip.Tapped += (_, e) => { e.Handled = true; click(); };
        return chip;
    }

    /// <summary>行尾的小图标按钮（细线、hover 出浅底）。</summary>
    private static Control IconButton(string icon, string tip, Action click)
    {
        var border = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Child = QaIcon.Make(icon, 15, new SolidColorBrush(Color.Parse("#B4B8BD")), 1.6),
        };
        ToolTip.SetTip(border, tip);
        border.PointerEntered += (_, _) => border.Background = new SolidColorBrush(ChipBack);
        border.PointerExited += (_, _) => border.Background = Brushes.Transparent;
        border.Tapped += (_, e) => { e.Handled = true; click(); };
        return border;
    }

    private static TextBlock SingleLine(string text, double size, Color color, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = new SolidColorBrush(color),
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = weight ?? FontWeight.Normal,
    };

    /// <summary>资源行：图标 + 名称 + 版本小字 + 灰色描述 + 右侧图标。</summary>
    private static Control ResRow(string iconKey, string title, string? meta, string? desc, bool dim, Control[] actions)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.Parse("#F4F4F6")),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = QaIcon.Make(iconKey, 17, new SolidColorBrush(InkDeep), 1.5),
        };
        grid.Children.Add(icon);

        var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        head.Children.Add(SingleLine(title, 12.8, dim ? InkGray : TextDark));
        if (!string.IsNullOrWhiteSpace(meta))
        {
            head.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11,
                Foreground = new SolidColorBrush(InkFaint),
                VerticalAlignment = VerticalAlignment.Center,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        stack.Children.Add(head);
        if (!string.IsNullOrWhiteSpace(desc)) stack.Children.Add(SingleLine(desc!, 11.2, InkGray));
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        if (actions.Length > 0)
        {
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
            };
            foreach (var a in actions) bar.Children.Add(a);
            Grid.SetColumn(bar, 2);
            grid.Children.Add(bar);
        }
        return grid;
    }

    /// <summary>列表卡：顶部（tab + 排序）外面套一张白卡，行之间用 1px 细线。</summary>
    private static Border ListPanel(Control header, Control body)
    {
        return new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(10),
            BorderBrush = new SolidColorBrush(LineSoft),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 6),
            Child = new StackPanel { Children = { header, body } },
        };
    }

    private static Control ListHeader(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(2, 2, 2, 8) };
        left.VerticalAlignment = VerticalAlignment.Center;
        right.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private static Border RowShell(Control content, bool selected)
    {
        return new Border
        {
            Padding = new Thickness(6, 7, 6, 7),
            BorderBrush = new SolidColorBrush(LineSoft),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = new SolidColorBrush(selected ? Color.Parse("#F4F4F7") : Colors.Transparent),
            CornerRadius = new CornerRadius(6),
            Child = content,
        };
    }

    private static Control EmptyHint(string text) => new Border
    {
        Padding = new Thickness(6, 18, 6, 18),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 12.2,
            Foreground = new SolidColorBrush(InkGray),
            HorizontalAlignment = HorizontalAlignment.Center,
        },
    };

    // ═══════════════════════════ 模组 / 资源包 / 光影 / 投影 ═══════════════════════════

    private sealed class ResItem
    {
        public required string Path;
        public required string Name;
        public string Version = "";
        public string Desc = "";
        public long Size;
        public DateTime Time;
        public bool Enabled = true;
        public bool IsDir;
        public string Group = "";
        public string Search => Name + " " + Version + " " + Desc;
    }

    private static readonly Dictionary<string, (long Size, long Ticks, string Name, string Version, string Desc)> ModMetaCache = new();

    private void BuildResourcePage(StackPanel host, ResKind kind)
    {
        var (sub, icon, emptyText, canDownload) = kind switch
        {
            ResKind.Mods => ("mods", "box", "这里还没有模组。", true),
            ResKind.Packs => ("resourcepacks", "package", "这里还没有资源包。", true),
            ResKind.Shaders => ("shaderpacks", "sun", "这里还没有光影包。", true),
            _ => ("schematics", "folder", "这里还没有投影文件。", false),
        };

        var dir = Path.Combine(InstanceDir(), sub);
        Directory.CreateDirectory(dir);

        var query = "";
        var tab = 0;
        var sort = 0;
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var listHost = new StackPanel();

        void Rebuild()
        {
            listHost.Children.Clear();
            var all = LoadItems(kind, dir);
            var total = all.Count;
            var on = all.Count(i => i.Enabled);
            var groups = all.GroupBy(i => i.Group, StringComparer.OrdinalIgnoreCase).Count(g => g.Count() > 1);

            var tabs = new List<(string, int)>();
            if (kind == ResKind.Mods)
            {
                tabs.Add(($"全部 ({total})", 0));
                tabs.Add(($"启用 ({on})", 1));
                tabs.Add(($"禁用 ({total - on})", 2));
            }
            else if (kind is ResKind.Packs or ResKind.Shaders)
            {
                tabs.Add(($"全部 ({total})", 0));
                tabs.Add(($"重复 ({groups})", 1));
            }
            else
            {
                tabs.Add(($"全部 ({total})", 0));
            }

            var items = all;
            if (query.Trim().Length > 0)
            {
                var q = query.Trim();
                items = items.Where(i => i.Search.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            items = tab switch
            {
                1 when kind == ResKind.Mods => items.Where(i => i.Enabled).ToList(),
                2 when kind == ResKind.Mods => items.Where(i => !i.Enabled).ToList(),
                1 => items.Where(i => items.Count(x => string.Equals(x.Group, i.Group, StringComparison.OrdinalIgnoreCase)) > 1 && i.Group.Length > 0).ToList(),
                _ => items,
            };
            items = sort switch
            {
                1 => items.OrderByDescending(i => i.Time).ToList(),
                2 => items.OrderByDescending(i => i.Size).ToList(),
                _ => items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            };

            var sortName = sort switch { 1 => "修改时间", 2 => "文件大小", _ => "资源名称" };
            var header = ListHeader(
                PillTabs(tabs, tab, v => { tab = v; Rebuild(); }),
                SortChip($"排序：{sortName}", () =>
                {
                    sort = (sort + 1) % 3;
                    Rebuild();
                }));

            var body = new StackPanel();
            if (items.Count == 0)
            {
                body.Children.Add(EmptyHint(query.Trim().Length > 0 ? "没有搜到匹配的文件。" : emptyText));
            }
            else
            {
                foreach (var item in items)
                {
                    var path = item.Path;
                    var actions = new List<Control>();
                    if (kind == ResKind.Mods)
                    {
                        actions.Add(IconButton(item.Enabled ? "power" : "power", item.Enabled ? "禁用" : "启用", () =>
                        {
                            ToggleMod(path);
                            Rebuild();
                        }));
                    }
                    actions.Add(IconButton("info", "文件信息", () => QaMessageBox.Show(item.Name,
                        $"{item.Version}　·　{SizeText(item.Size)}　·　{(item.Enabled ? "已启用" : "已禁用")}\n{path}",
                        QaMessageBox.AccentBlue)));
                    actions.Add(IconButton("folder", "打开所在文件夹", () => RevealInFinder(path)));

                    var metaText = string.IsNullOrWhiteSpace(item.Version) || item.Name.Contains(item.Version, StringComparison.OrdinalIgnoreCase)
                        ? SizeText(item.Size)
                        : item.Version;
                    var desc = string.IsNullOrWhiteSpace(item.Desc)
                        ? $"{SizeText(item.Size)} · 修改于 {TimeText(item.Time)}"
                        : item.Desc;

                    var row = RowShell(ResRow(icon, item.Name, metaText, desc, !item.Enabled, actions.ToArray()),
                        selected.Contains(path));
                    row.Cursor = new Cursor(StandardCursorType.Hand);
                    row.Tapped += (_, e) =>
                    {
                        if (!selected.Add(path)) selected.Remove(path);
                        Rebuild();
                    };
                    body.Children.Add(row);
                }
            }

            listHost.Children.Add(ListPanel(header, body));
        }

        host.Children.Add(SearchBox("搜索资源：名称 / 描述 / 标签", q => { query = q; Rebuild(); }));

        var buttons = new List<Control>
        {
            FlatButton("打开文件夹", () => OpenFolder(dir)),
            FlatButton("从文件安装", async () => await InstallFromFileAsync(kind, dir, Rebuild)),
        };
        if (canDownload)
        {
            buttons.Add(FlatButton("下载新资源", () => WinMain.Current?.Navigate("download")));
        }
        buttons.Add(FlatButton("全选", () =>
        {
            var visible = LoadItems(kind, dir)
                .Where(i => query.Trim().Length == 0 || i.Search.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
                .Select(i => i.Path).ToList();
            if (visible.Count > 0 && visible.All(selected.Contains)) selected.Clear();
            else foreach (var p in visible) selected.Add(p);
            Rebuild();
        }));
        buttons.Add(FlatButton("导出信息", () => ExportInfo(kind, dir, selected)));

        host.Children.Add(ButtonRow(buttons.ToArray()));
        host.Children.Add(listHost);

        Rebuild();
    }

    private static List<ResItem> LoadItems(ResKind kind, string dir)
    {
        var list = new List<ResItem>();
        if (!Directory.Exists(dir)) return list;

        if (kind == ResKind.Mods)
        {
            foreach (var file in Directory.GetFiles(dir, "*.jar*"))
            {
                if (!file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                    !file.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var info = ReadMod(file);
                list.Add(info);
            }
            return list;
        }

        foreach (var file in Directory.GetFiles(dir))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith(".")) continue;
            if (kind is ResKind.Packs or ResKind.Shaders &&
                !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                !name.EndsWith(".zip.disabled", StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(Path.Combine(file, "pack.mcmeta")))
            {
                // 资源包 / 光影包只认 zip（以及 .disabled），其它杂项不列
                if (!name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) continue;
            }
            var fi = new FileInfo(file);
            var label = Regex.Replace(name, @"\.(zip|disabled)$", "", RegexOptions.IgnoreCase);
            list.Add(new ResItem
            {
                Path = file,
                Name = label,
                Size = fi.Length,
                Time = fi.LastWriteTime,
                Enabled = !name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase),
                Group = GroupKey(label),
                Desc = kind == ResKind.Packs ? ReadPackDesc(file) : "",
                Version = VersionOf(label),
            });
        }

        foreach (var sub in Directory.GetDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (name.StartsWith(".")) continue;
            if (kind is ResKind.Packs or ResKind.Shaders && !File.Exists(Path.Combine(sub, "pack.mcmeta"))) continue;
            list.Add(new ResItem
            {
                Path = sub,
                Name = name,
                Size = DirSize(sub),
                Time = Directory.GetLastWriteTime(sub),
                IsDir = true,
                Group = GroupKey(name),
                Desc = kind == ResKind.Packs ? ReadPackDesc(sub) : "",
            });
        }
        return list;
    }

    /// <summary>去掉版本号之后的「主名」，用来判断重复安装。</summary>
    private static string GroupKey(string name)
    {
        var key = Regex.Replace(name, @"[vV]?\d+(\.\d+)*([+\-_][\w.\-+]*)?$", "").Trim();
        key = Regex.Replace(key, @"[\s\-_·]+$", "");
        return key.Length == 0 ? name : key;
    }

    private static string VersionOf(string name)
    {
        var m = Regex.Match(name, @"v?(\d+(?:\.\d+){1,3}(?:[+\-][\w.\-]+)?)");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static long DirSize(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f =>
            {
                try { return new FileInfo(f).Length; } catch { return 0L; }
            });
        }
        catch { return 0; }
    }

    /// <summary>资源包的描述在 pack.mcmeta 里，去掉 § 色码换行合并。</summary>
    private static string ReadPackDesc(string path)
    {
        try
        {
            string? text = null;
            if (Directory.Exists(path))
            {
                var meta = Path.Combine(path, "pack.mcmeta");
                if (File.Exists(meta)) text = File.ReadAllText(meta);
            }
            else
            {
                using var zip = ZipFile.OpenRead(path);
                var entry = zip.GetEntry("pack.mcmeta");
                if (entry is not null)
                {
                    using var reader = new StreamReader(entry.Open());
                    text = reader.ReadToEnd();
                }
            }
            if (string.IsNullOrWhiteSpace(text)) return "";
            var node = JsonNode.Parse(text) as JsonObject;
            var desc = node?["pack"]?["description"];
            var raw = desc is JsonObject obj ? obj["text"]?.ToString() : desc?.ToString();
            if (string.IsNullOrWhiteSpace(raw)) return "";
            raw = Regex.Replace(raw!, "§.", "");
            raw = raw.Replace("\r", " ").Replace("\n", " ").Trim();
            return raw.Length > 160 ? raw[..160] : raw;
        }
        catch { return ""; }
    }

    /// <summary>读模组 jar 的名称 / 版本 / 描述（Fabric 看 fabric.mod.json，Forge 看 mods.toml）。</summary>
    private static ResItem ReadMod(string file)
    {
        var fi = new FileInfo(file);
        var enabled = !file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
        var baseName = Path.GetFileName(file);
        baseName = Regex.Replace(baseName, @"\.disabled$", "", RegexOptions.IgnoreCase);
        baseName = Regex.Replace(baseName, @"\.jar$", "", RegexOptions.IgnoreCase);
        var fallback = Regex.Replace(baseName, @"[-_ ]?v?\d+(\.\d+)+.*$", "");

        var key = file + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
        if (ModMetaCache.TryGetValue(key, out var cached))
        {
            return new ResItem
            {
                Path = file,
                Name = cached.Name,
                Version = cached.Version,
                Desc = cached.Desc,
                Size = fi.Length,
                Time = fi.LastWriteTime,
                Enabled = enabled,
                Group = GroupKey(baseName),
            };
        }

        string name = fallback.Length > 0 ? fallback : baseName;
        var version = VersionOf(baseName);
        var desc = "";
        try
        {
            using var zip = ZipFile.OpenRead(file);
            var fabric = zip.GetEntry("fabric.mod.json");
            if (fabric is not null)
            {
                using var reader = new StreamReader(fabric.Open());
                var node = JsonNode.Parse(reader.ReadToEnd()) as JsonObject;
                var n = node?["name"]?.ToString() ?? node?["id"]?.ToString();
                if (!string.IsNullOrWhiteSpace(n)) name = n!;
                var v = node?["version"]?.ToString();
                if (!string.IsNullOrWhiteSpace(v) && v != "${version}") version = v!;
                var d = node?["description"];
                desc = d is JsonObject dv ? dv["text"]?.ToString() ?? "" : d?.ToString() ?? "";
            }
            else
            {
                var tomlEntry = zip.GetEntry("META-INF/mods.toml") ?? zip.GetEntry("META-INF/neoforge.mods.toml");
                if (tomlEntry is not null)
                {
                    using var reader = new StreamReader(tomlEntry.Open());
                    var toml = reader.ReadToEnd();
                    var n = Regex.Match(toml, @"(?m)^\s*displayName\s*=\s*""(.+?)""");
                    if (n.Success) name = n.Groups[1].Value;
                    var v = Regex.Match(toml, @"(?m)^\s*version\s*=\s*""(.+?)""");
                    if (v.Success && !v.Groups[1].Value.Contains("${")) version = v.Groups[1].Value;
                    var d = Regex.Match(toml, @"(?ms)^\s*description\s*=\s*""""""(.+?)""""""");
                    if (!d.Success) d = Regex.Match(toml, @"(?m)^\s*description\s*=\s*""(.+?)""");
                    if (d.Success) desc = d.Groups[1].Value;
                }
            }
        }
        catch { /* 坏包就当文件名显示 */ }

        desc = Regex.Replace(desc, "§.", "");
        desc = desc.Replace("\r", " ").Replace("\n", " ").Trim();
        if (desc.Length > 180) desc = desc[..180];

        ModMetaCache[key] = (fi.Length, fi.LastWriteTimeUtc.Ticks, name, version, desc);
        return new ResItem
        {
            Path = file,
            Name = name,
            Version = version,
            Desc = desc,
            Size = fi.Length,
            Time = fi.LastWriteTime,
            Enabled = enabled,
            Group = GroupKey(baseName),
        };
    }

    private static void ToggleMod(string file)
    {
        try
        {
            if (file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            {
                File.Move(file, file[..^".disabled".Length]);
            }
            else
            {
                File.Move(file, file + ".disabled");
            }
        }
        catch (Exception ex)
        {
            QaMessageBox.Show("改不了这个模组", ex.Message, QaMessageBox.AccentBlue);
        }
    }

    private static void RevealInFinder(string path)
    {
        try
        {
            var target = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(target)) return;
            if (OperatingSystem.IsMacOS())
            {
                var psi = new System.Diagnostics.ProcessStartInfo("open", $"\"{target}\"") { UseShellExecute = false };
                System.Diagnostics.Process.Start(psi);
            }
            else
            {
                var psi = new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true };
                System.Diagnostics.Process.Start(psi);
            }
        }
        catch { /* 打不开就算了 */ }
    }

    private async Task InstallFromFileAsync(ResKind kind, string dir, Action done)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var options = new FilePickerOpenOptions
        {
            Title = "选择要装进实例的文件",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(kind == ResKind.Mods ? "模组 (*.jar)" : "压缩包 (*.zip)")
                {
                    Patterns = kind == ResKind.Mods ? new[] { "*.jar" } : new[] { "*.zip" },
                },
            },
        };
        var files = await top.StorageProvider.OpenFilePickerAsync(options);
        var copied = 0;
        foreach (var file in files)
        {
            var src = file.TryGetLocalPath();
            if (string.IsNullOrEmpty(src) || !File.Exists(src)) continue;
            var dest = UniquePath(Path.Combine(dir, Path.GetFileName(src)));
            File.Copy(src, dest);
            copied++;
        }
        if (copied > 0)
        {
            QaMessageBox.Show("已装进实例", $"复制了 {copied} 个文件到 {dir}。", QaMessageBox.AccentBlue);
            done();
        }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; i < 9990; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        return path;
    }

    private void ExportInfo(ResKind kind, string dir, HashSet<string> selected)
    {
        try
        {
            var items = LoadItems(kind, dir);
            var picked = selected.Count > 0 ? items.Where(i => selected.Contains(i.Path)).ToList() : items;
            var sb = new StringBuilder();
            sb.AppendLine($"# {InstanceTitle()} · {kind switch { ResKind.Mods => "模组", ResKind.Packs => "资源包", ResKind.Shaders => "光影包", _ => "投影原图" }} 列表");
            sb.AppendLine($"# 导出时间：{DateTime.Now:yyyy/MM/dd HH:mm}，共 {picked.Count} 项");
            sb.AppendLine();
            foreach (var i in picked)
            {
                sb.AppendLine($"{i.Name}\t{i.Version}\t{SizeText(i.Size)}\t{(i.Enabled ? "启用" : "禁用")}\t{i.Path}");
                if (!string.IsNullOrWhiteSpace(i.Desc)) sb.AppendLine($"\t{i.Desc}");
            }
            var outFile = Path.Combine(dir, $"导出信息-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(outFile, sb.ToString(), Encoding.UTF8);
            QaMessageBox.Show("信息已导出", $"写到：{outFile}", QaMessageBox.AccentBlue);
        }
        catch (Exception ex)
        {
            QaMessageBox.Show("导出失败", ex.Message, QaMessageBox.AccentBlue);
        }
    }

    // ═══════════════════════════ 存档 ═══════════════════════════

    private void BuildSaves(StackPanel host)
    {
        var dir = Path.Combine(InstanceDir(), "saves");
        Directory.CreateDirectory(dir);

        var query = "";
        var sort = 0;
        var listHost = new StackPanel();

        void Rebuild()
        {
            listHost.Children.Clear();
            var worlds = Directory.GetDirectories(dir)
                .Where(d => !Path.GetFileName(d).StartsWith("."))
                .ToList();

            IEnumerable<string> view = worlds;
            if (query.Trim().Length > 0)
            {
                view = view.Where(d => Path.GetFileName(d).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            view = sort switch
            {
                1 => view.OrderBy(d => Path.GetFileName(d), StringComparer.CurrentCultureIgnoreCase),
                _ => view.OrderByDescending(d => Directory.GetLastWriteTime(d)),
            };
            var list = view.ToList();

            var sortName = sort switch { 1 => "文件名", _ => "最后修改时间" };
            var header = ListHeader(
                new TextBlock
                {
                    Text = $"存档列表 ({worlds.Count})",
                    FontSize = 12.4,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(TextDark),
                    VerticalAlignment = VerticalAlignment.Center,
                },
                SortChip($"排序：{sortName}", () => { sort = (sort + 1) % 2; Rebuild(); }));

            var body = new StackPanel();
            if (list.Count == 0)
            {
                body.Children.Add(EmptyHint(query.Trim().Length > 0 ? "没有搜到匹配的存档。" : "这里还没有存档。"));
            }
            else
            {
                foreach (var world in list)
                {
                    var path = world;
                    var icon = LoadWorldIcon(world);
                    Control thumb = icon is not null
                        ? new Border
                        {
                            Width = 40, Height = 40, CornerRadius = new CornerRadius(8),
                            ClipToBounds = true, Margin = new Thickness(0, 0, 10, 0),
                            Child = new Image { Source = icon, Stretch = Stretch.UniformToFill },
                        }
                        : new Border
                        {
                            Width = 40, Height = 40, CornerRadius = new CornerRadius(8),
                            Background = new SolidColorBrush(Color.Parse("#F4F4F6")),
                            Margin = new Thickness(0, 0, 10, 0),
                            Child = QaIcon.Make("folder", 18, new SolidColorBrush(InkDeep), 1.5),
                        };

                    var created = Directory.GetCreationTime(world);
                    var modified = Directory.GetLastWriteTime(world);
                    var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    text.Children.Add(SingleLine(Path.GetFileName(world), 12.8, TextDark));
                    text.Children.Add(SingleLine($"创建时间：{TimeText(created)}。最后修改时间：{TimeText(modified)}", 11.2, InkGray));

                    var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
                    grid.Children.Add(thumb);
                    Grid.SetColumn(text, 1);
                    grid.Children.Add(text);
                    var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    actions.Children.Add(IconButton("folder", "打开存档文件夹", () => OpenFolder(path)));
                    Grid.SetColumn(actions, 2);
                    grid.Children.Add(actions);

                    var row = RowShell(grid, false);
                    row.Cursor = new Cursor(StandardCursorType.Hand);
                    row.Tapped += (_, _) => OpenFolder(path);
                    body.Children.Add(row);
                }
            }

            listHost.Children.Add(ListPanel(header, body));
        }

        host.Children.Add(SearchBox("搜索存档名称", q => { query = q; Rebuild(); }));
        host.Children.Add(Card("快捷操作", new Control[]
        {
            ButtonRow(
                FlatButton("打开存档文件夹", () => OpenFolder(dir)),
                FlatButton("下载新资源", () => WinMain.Current?.Navigate("download")),
                FlatButton("粘贴剪贴板文件", async () => await PasteWorldAsync(dir, Rebuild))),
        }));
        host.Children.Add(listHost);
        Rebuild();
    }

    private static Bitmap? LoadWorldIcon(string world)
    {
        foreach (var name in new[] { "icon.png", "level.png", "world_icon.png" })
        {
            var file = Path.Combine(world, name);
            if (!File.Exists(file)) continue;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return Bitmap.DecodeToWidth(stream, 80);
            }
            catch { /* 图坏了就退到线条图标 */ }
        }
        return null;
    }

    private async Task PasteWorldAsync(string dir, Action done)
    {
        var top = TopLevel.GetTopLevel(this);
        var clip = top?.Clipboard;
        if (clip is null) return;
        var transfer = await clip.TryGetDataAsync();
        var text = (transfer is null ? "" : await transfer.TryGetTextAsync() ?? "").Trim();
        if (text.Length == 0)
        {
            QaMessageBox.Show("剪贴板是空的", "先复制一个存档文件夹或者 .zip 的路径，再点这个按钮。", QaMessageBox.AccentBlue);
            return;
        }
        var src = text.Trim('"');
        try
        {
            if (Directory.Exists(src))
            {
                var dest = UniquePath(Path.Combine(dir, Path.GetFileName(src.TrimEnd('/', '\\'))));
                CopyDir(src, dest);
                QaMessageBox.Show("已经粘进来", $"存档「{Path.GetFileName(dest)}」已复制到实例里。", QaMessageBox.AccentBlue);
                done();
                return;
            }
            if (File.Exists(src) && src.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var stage = Path.Combine(Path.GetTempPath(), "qingyao-paste-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(stage);
                ZipFile.ExtractToDirectory(src, stage);
                // 压缩包里可能还套一层文件夹
                var root = Directory.GetDirectories(stage).Length == 1 && Directory.GetFiles(stage).Length == 0
                    ? Directory.GetDirectories(stage)[0]
                    : stage;
                var dest = UniquePath(Path.Combine(dir, Path.GetFileName(root.TrimEnd('/', '\\'))));
                CopyDir(root, dest);
                try { Directory.Delete(stage, true); } catch { }
                QaMessageBox.Show("已经粘进来", $"存档「{Path.GetFileName(dest)}」已解压到实例里。", QaMessageBox.AccentBlue);
                done();
                return;
            }
        }
        catch (Exception ex)
        {
            QaMessageBox.Show("粘贴失败", ex.Message, QaMessageBox.AccentBlue);
            return;
        }
        QaMessageBox.Show("这个路径用不了", "只支持存档文件夹，或者 .zip 压缩包。", QaMessageBox.AccentBlue);
    }

    private static void CopyDir(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(src))
        {
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
        }
        foreach (var sub in Directory.GetDirectories(src))
        {
            CopyDir(sub, Path.Combine(dest, Path.GetFileName(sub)));
        }
    }

    // ═══════════════════════════ 截图 ═══════════════════════════

    private void BuildScreenshots(StackPanel host)
    {
        var dir = Path.Combine(InstanceDir(), "screenshots");
        Directory.CreateDirectory(dir);

        var query = "";
        var sort = 0;
        var listHost = new StackPanel();

        void Rebuild()
        {
            listHost.Children.Clear();
            var shots = Directory.GetFiles(dir)
                .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                .ToList();

            IEnumerable<string> view = shots;
            if (query.Trim().Length > 0)
            {
                view = view.Where(f => Path.GetFileName(f).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            view = sort switch
            {
                1 => view.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase),
                _ => view.OrderByDescending(File.GetLastWriteTime),
            };
            var list = view.ToList();

            var sortName = sort switch { 1 => "文件名", _ => "修改时间" };
            var header = ListHeader(
                PillTabs(new[] { ($"全部 ({shots.Count})", 0) }, 0, _ => { }),
                SortChip($"排序：{sortName}", () => { sort = (sort + 1) % 2; Rebuild(); }));

            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            var empty = list.Count == 0;
            if (empty)
            {
                wrap.Children.Add(EmptyHint(query.Trim().Length > 0 ? "没有搜到匹配的截图。" : "这里还没有截图。"));
                wrap.Width = double.NaN;
            }
            else
            {
                foreach (var file in list)
                {
                    var target = file;
                    var bitmap = LoadThumb(file, 396);
                    Control visual = bitmap is not null
                        ? new Image { Source = bitmap, Stretch = Stretch.UniformToFill }
                        : (Control)new Border
                        {
                            Background = new SolidColorBrush(Color.Parse("#F4F4F6")),
                            Child = QaIcon.Make("info", 22, new SolidColorBrush(InkDeep), 1.5),
                        };
                    var thumb = new Border
                    {
                        Width = 198,
                        Height = 118,
                        Margin = new Thickness(0, 0, 10, 10),
                        CornerRadius = new CornerRadius(7),
                        ClipToBounds = true,
                        Background = new SolidColorBrush(Color.Parse("#F4F4F6")),
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Child = visual,
                    };
                    ToolTip.SetTip(thumb, Path.GetFileName(file));
                    thumb.Tapped += (_, _) => OpenFolder(target);
                    wrap.Children.Add(thumb);
                }
            }

            if (empty)
            {
                listHost.Children.Add(ListPanel(header, new StackPanel { Children = { EmptyHint("这里还没有截图。") } }));
            }
            else
            {
                listHost.Children.Add(ListPanel(header, new Border { Padding = new Thickness(2, 6, 2, 0), Child = wrap }));
            }
        }

        host.Children.Add(SearchBox("搜索截图名称", q => { query = q; Rebuild(); }));
        host.Children.Add(ButtonRow(
            FlatButton("打开截图文件夹", () => OpenFolder(dir)),
            FlatButton("刷新", Rebuild)));
        host.Children.Add(listHost);
        Rebuild();
    }

    private static Bitmap? LoadThumb(string path, int width)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Bitmap.DecodeToWidth(stream, width);
        }
        catch { return null; }
    }

    // ═══════════════════════════ 服务器 ═══════════════════════════

    private void BuildServers(StackPanel host)
    {
        var instDir = InstanceDir();
        var servers = MiniNbt.ReadServers(Path.Combine(instDir, "servers.dat"));

        var rows = new List<(string Name, string Ip, TextBlock Status, TextBlock Players, TextBlock Motd)>();

        var body = new StackPanel();
        if (servers.Count == 0)
        {
            body.Children.Add(EmptyHint("servers.dat 里还没有服务器，进游戏加一个就会出现在这里。"));
        }
        else
        {
            foreach (var (name, ip) in servers)
            {
                var label = string.IsNullOrWhiteSpace(name) ? ip : name;

                var status = new TextBlock
                {
                    Text = "正在连接...",
                    FontSize = 11.2,
                    Foreground = new SolidColorBrush(InkGray),
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var players = new TextBlock
                {
                    Text = "",
                    FontSize = 11.2,
                    Foreground = new SolidColorBrush(InkGray),
                    MaxLines = 1,
                };
                var motd = new TextBlock
                {
                    Text = ip,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(InkGray),
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };

                var info = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                head.Children.Add(SingleLine(label, 12.8, TextDark));
                head.Children.Add(players);
                info.Children.Add(head);
                info.Children.Add(status);
                info.Children.Add(motd);

                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
                var iconBorder = new Border
                {
                    Width = 32, Height = 32, CornerRadius = new CornerRadius(7),
                    Background = new SolidColorBrush(Color.Parse("#F4F4F6")),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = QaIcon.Make("server", 17, new SolidColorBrush(InkDeep), 1.5),
                };
                grid.Children.Add(iconBorder);
                Grid.SetColumn(info, 1);
                grid.Children.Add(info);
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                actions.Children.Add(IconButton("play", "启动并用这个服务器进入游戏", () =>
                    QaMessageBox.Show("进服务器", $"先在游戏里用「{label}」进一次，启动器这边只负责读 servers.dat。", QaMessageBox.AccentBlue)));
                Grid.SetColumn(actions, 2);
                grid.Children.Add(actions);

                body.Children.Add(RowShell(grid, false));
                rows.Add((label, ip, status, players, motd));
            }
        }

        var header = ListHeader(
            new TextBlock
            {
                Text = $"服务器列表 ({servers.Count})",
                FontSize = 12.4,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(TextDark),
                VerticalAlignment = VerticalAlignment.Center,
            },
            new Border());

        host.Children.Add(ButtonRow(
            FlatButton("刷新所有服务器", () => Reload()),
            FlatButton("添加新服务器", () =>
                QaMessageBox.Show("添加服务器", "服务器的增删还是得在游戏里的「多人游戏」列表里做。启动器这边只能读你加过的。", QaMessageBox.AccentBlue))));
        host.Children.Add(ListPanel(header, body));

        _ = PingServersAsync(rows);
    }

    private async Task PingServersAsync(List<(string Name, string Ip, TextBlock Status, TextBlock Players, TextBlock Motd)> rows)
    {
        foreach (var row in rows)
        {
            var ip = row.Ip;
            if (ip.EndsWith(":25565")) ip = ip[..^6];
            try
            {
                var json = await SrvHttp.GetStringAsync("https://api.mcsrvstat.us/3/" + Uri.EscapeDataString(ip));
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var online = root.TryGetProperty("online", out var onlineEl) && onlineEl.ValueKind == JsonValueKind.True;
                if (!online)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        row.Status.Text = "无法连接";
                        row.Players.Text = "";
                    });
                    continue;
                }

                var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var on = 0;
                var max = 0;
                if (root.TryGetProperty("players", out var p))
                {
                    if (p.TryGetProperty("online", out var o) && o.ValueKind == JsonValueKind.Number) on = o.GetInt32();
                    if (p.TryGetProperty("max", out var m) && m.ValueKind == JsonValueKind.Number) max = m.GetInt32();
                }

                var motdText = "";
                if (root.TryGetProperty("motd", out var motd) && motd.TryGetProperty("clean", out var clean) && clean.ValueKind == JsonValueKind.Array)
                {
                    motdText = string.Join(" ", clean.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)));
                }

                Dispatcher.UIThread.Post(() =>
                {
                    row.Status.Text = "在线";
                    row.Players.Text = max > 0 ? $"{on} / {max}" : "";
                    row.Motd.Text = string.IsNullOrWhiteSpace(version) ? motdText : $"{(motdText.Length > 0 ? motdText + "　·　" : "")}{version}";
                });
            }
            catch
            {
                Dispatcher.UIThread.Post(() => row.Status.Text = "无法连接");
            }
            await Task.Delay(180);
        }
    }
}
