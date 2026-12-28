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
using Avalonia.Input.Platform;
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
            var label = new TextBlock
            {
                Text = text,
                FontSize = 12.2,
                Foreground = new SolidColorBrush(active ? Colors.White : Color.Parse("#6E7276")),
                VerticalAlignment = VerticalAlignment.Center,
                Transitions = new Avalonia.Animation.Transitions
                {
                    new Avalonia.Animation.BrushTransition
                    {
                        Property = TextBlock.ForegroundProperty,
                        Duration = TimeSpan.FromMilliseconds(140),
                        Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                    },
                },
            };
            var pill = new Border
            {
                CornerRadius = new CornerRadius(24),
                Padding = new Thickness(13, 4, 13, 5),
                Background = new SolidColorBrush(active ? TextDark : ChipBack),
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
                Child = label,
                Transitions = new Avalonia.Animation.Transitions
                {
                    new Avalonia.Animation.BrushTransition
                    {
                        Property = Border.BackgroundProperty,
                        Duration = TimeSpan.FromMilliseconds(140),
                        Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                    },
                },
            };
            if (!active)
            {
                pill.PointerEntered += (_, _) => pill.Background = new SolidColorBrush(Color.Parse("#E7E7EA"));
                pill.PointerExited += (_, _) => pill.Background = new SolidColorBrush(ChipBack);
            }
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

    /// <summary>行尾的小圆图标按钮（细线、hover 出浅底），照 PCL 行内那几个圆钮。</summary>
    private static Border CircleButton(string icon, string tip, Color ink, Action click, double thickness = 1.7)
    {
        var border = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Child = QaIcon.Make(icon, 14, new SolidColorBrush(ink), thickness),
        };
        ToolTip.SetTip(border, tip);
        border.PointerEntered += (_, _) => border.Background = new SolidColorBrush(Color.Parse("#ECECEF"));
        border.PointerExited += (_, _) => border.Background = Brushes.Transparent;
        border.Tapped += (_, e) => { e.Handled = true; click(); };
        return border;
    }

    private static Control IconButton(string icon, string tip, Action click)
        => CircleButton(icon, tip, Color.Parse("#B4B8BD"), click);

    /// <summary>删除钮：第一下只把图标点红，再点一下才真删（PCL 的二次确认感，不用额外弹窗）。</summary>
    private static Control DeleteButton(string path, Action after)
    {
        var armed = false;
        var hot = new SolidColorBrush(Color.Parse("#FBEDEC"));
        var border = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Child = QaIcon.Make("trash", 14, new SolidColorBrush(Color.Parse("#B4B8BD")), 1.7),
        };
        ToolTip.SetTip(border, "删除");
        border.PointerEntered += (_, _) => border.Background = armed ? hot : new SolidColorBrush(ChipBack);
        border.PointerExited += (_, _) => border.Background = armed ? hot : Brushes.Transparent;
        border.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (!armed)
            {
                armed = true;
                border.Child = QaIcon.Make("trash", 14, new SolidColorBrush(Color.Parse("#D7564F")), 1.9);
                border.Background = hot;
                ToolTip.SetTip(border, "再点一次就删掉");
                return;
            }

            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else File.Delete(path);
            }
            catch (Exception ex)
            {
                QaMessageBox.Show("删不掉这个文件", ex.Message, QaMessageBox.AccentBlue);
            }
            after();
        };
        return border;
    }

    /// <summary>
    /// 行尾按钮平时藏起来（opacity 0，占位不跳），鼠标进到整行才淡出来。
    /// 节奏照 PCL 的 MyLocalModItem.RefreshColor：进 84 ms 带 36 ms 延迟，出 72 ms；
    /// 行的底色 120 / 180 ms 渐变，缓动统一用三次方缓出（PCL 的 AniEaseOutFluent）。
    /// </summary>
    private static void HoverReveal(Control row, Control bar)
    {
        bar.Opacity = 0;
        bar.IsHitTestVisible = false;

        static Avalonia.Animation.Transitions Fade(int ms, int delay) => new()
        {
            new Avalonia.Animation.DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(ms),
                Delay = TimeSpan.FromMilliseconds(delay),
                Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
            },
        };

        var fadeIn = Fade(84, 36);
        var fadeOut = Fade(72, 0);
        bar.Transitions = fadeOut;

        var baseBack = (row as Border)?.Background;
        var hoverBack = new SolidColorBrush(Color.Parse("#F7F7F9"));

        if (row is Border b0)
        {
            b0.Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.BrushTransition
                {
                    Property = Border.BackgroundProperty,
                    Duration = TimeSpan.FromMilliseconds(120),
                    Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                },
            };
        }

        void To(int ms)
        {
            if (row is not Border b) return;
            b.Transitions![0] = new Avalonia.Animation.BrushTransition
            {
                Property = Border.BackgroundProperty,
                Duration = TimeSpan.FromMilliseconds(ms),
                Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
            };
        }

        row.PointerEntered += (_, _) =>
        {
            bar.Transitions = fadeIn;
            bar.Opacity = 1;
            bar.IsHitTestVisible = true;
            if (row is Border b && baseBack is SolidColorBrush s && s.Color.A == 0)
            {
                To(120);
                b.Background = hoverBack;
            }
        };
        row.PointerExited += (_, _) =>
        {
            bar.Transitions = fadeOut;
            bar.Opacity = 0;
            bar.IsHitTestVisible = false;
            if (row is Border b && baseBack is SolidColorBrush s && s.Color.A == 0)
            {
                To(180);
                b.Background = baseBack;
            }
        };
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

    /// <summary>资源行：图标（含禁用角标）+ 名称 | 版本 + 「有新版」图标 + 分类标签 + 描述 + 右侧图标（HoverReveal 负责平时隐身）。</summary>
    private static Control ResRow(string iconKey, string title, string? meta, string? desc, bool dim, Control[] actions,
        Control? descPrefix, Action? onMetaClick, out Control? actionBar, out Border iconBox, out Control? updateMark)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        iconBox = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.Parse("#F4F4F6")),
            VerticalAlignment = VerticalAlignment.Center,
            Child = QaIcon.Make(iconKey, 17, new SolidColorBrush(InkDeep), 1.5),
        };

        var iconWrap = new Grid
        {
            Width = 32,
            Height = 32,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        iconWrap.Children.Add(iconBox);
        if (dim)
        {
            // 禁用标记：图标右下角压一个深灰圆，里面一道白色减号
            iconWrap.Children.Add(new Border
            {
                Width = 13,
                Height = 13,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.Parse("#6B7076")),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -2, -2),
                Child = QaIcon.Make("minus", 7, Brushes.White, 2.4),
            });
        }
        grid.Children.Add(iconWrap);

        var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var titleBlock = SingleLine(title, 12.8, dim ? InkGray : TextDark);
        // PCL：模组被禁用时，名字上划一道横线
        if (dim) titleBlock.TextDecorations = TextDecorations.Strikethrough;
        head.Children.Add(titleBlock);
        updateMark = null;
        if (!string.IsNullOrWhiteSpace(meta))
        {
            // PCL 的写法：名称 | 版本号，中间一根很淡的竖线
            head.Children.Add(new TextBlock
            {
                Text = "|",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.Parse("#DCDCE0")),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 0, 0),
            });
            head.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11,
                Foreground = new SolidColorBrush(InkFaint),
                VerticalAlignment = VerticalAlignment.Center,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (onMetaClick is not null)
            {

                // 「有新版」提示：跟 PCL 一样贴在版本号右边，平时不显示
                var mark = BuildUpdateMark();
                mark.Cursor = new Cursor(StandardCursorType.Hand);
                mark.Tapped += (_, e) => { e.Handled = true; onMetaClick(); };
                head.Children.Add(mark);
                updateMark = mark;

                // 版本号后面那个小图标：点开这个模组的外部页面
                var jump = new Border
                {
                    Width = 15,
                    Height = 15,
                    CornerRadius = new CornerRadius(4),
                    Background = Brushes.Transparent,
                    Cursor = new Cursor(StandardCursorType.Hand),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = QaIcon.Make("link", 10, new SolidColorBrush(Color.Parse("#C2C6CB")), 1.8),
                };
                ToolTip.SetTip(jump, "打开这个模组的页面");
                jump.PointerEntered += (_, _) => jump.Background = new SolidColorBrush(Color.Parse("#ECECEF"));
                jump.PointerExited += (_, _) => jump.Background = Brushes.Transparent;
                jump.Tapped += (_, e) => { e.Handled = true; onMetaClick(); };
                head.Children.Add(jump);
            }
        }
        stack.Children.Add(head);

        if (!string.IsNullOrWhiteSpace(desc) || descPrefix is not null)
        {
            var descLine = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            if (descPrefix is not null)
            {
                descPrefix.Margin = new Thickness(0, 0, 6, 0);
                descPrefix.VerticalAlignment = VerticalAlignment.Center;
                descLine.Children.Add(descPrefix);
            }
            var descText = SingleLine(desc ?? "", 11.2, InkGray);
            Grid.SetColumn(descText, 1);
            descLine.Children.Add(descText);
            stack.Children.Add(descLine);
        }
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        actionBar = null;
        if (actions.Length > 0)
        {
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            foreach (var a in actions) bar.Children.Add(a);
            Grid.SetColumn(bar, 2);
            grid.Children.Add(bar);
            actionBar = bar;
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
        Control child = content;
        if (selected)
        {
            // 选中态：行首一条蓝竖条（PCL 的选择标记），行底再铺一层很淡的底
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var bar = new Border
            {
                Width = 3,
                Height = 22,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.Parse("#3B82D6")),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(bar, 0);
            Grid.SetColumn(content, 1);
            grid.Children.Add(bar);
            grid.Children.Add(content);
            child = grid;
        }

        return new Border
        {
            Padding = new Thickness(8, 7, 10, 7),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(selected ? Color.Parse("#F4F4F7") : Colors.Transparent),
            CornerRadius = new CornerRadius(6),
            Child = child,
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
        public string? IconEntry;
        public string ModId = "";
        /// <summary>CurseForge 文件指纹（0 表示还没算过）。</summary>
        public uint Fingerprint;
        /// <summary>指纹缓存的键：路径 + 大小 + 修改时间，重装/改名即失效。</summary>
        public string CacheKey = "";
        public string Search => Name + " " + Version + " " + Desc;
    }

    private static readonly Dictionary<string, (long Size, long Ticks, string Name, string Version, string Desc, string? Icon, string ModId)> ModMetaCache = new();

    /// <summary>jar 内图标解出来的位图缓存，key 带修改时间，重装即失效。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Bitmap?> ModIconCache = new();
    private static readonly System.Threading.SemaphoreSlim ModIconGate = new(6);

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

        // 先把分类缓存（含 CurseForge 指纹→modId 那份）读进内存，行构建时才能直接对上指纹
        EnsureCatCache();
        EnsureFavMods(Path.Combine(Path.GetDirectoryName(ModInfoPath()) ?? "", FavFileName));

        var query = "";
        var tab = 0;
        var sort = 0;
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var listHost = new StackPanel();
        // 选中态工具条（PCL 的「已选择 N 个文件 + 更新/启用/禁用/收藏/分享/删除/取消选择」）
        var selHost = new ContentControl { IsVisible = false };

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
                tabs.Add(($"收藏 ({all.Count(i => FavMods.Contains(ModKeyOf(i)))})", 3));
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
                3 when kind == ResKind.Mods => items.Where(i => FavMods.Contains(ModKeyOf(i))).ToList(),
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
                        actions.Add(CircleButton(item.Enabled ? "minus" : "check", item.Enabled ? "禁用" : "启用",
                            Color.Parse("#B4B8BD"), () =>
                        {
                            ToggleMod(path);
                            Rebuild();
                        }, 2.2));
                    }
                    actions.Add(IconButton("info", "文件信息", () => QaMessageBox.Show(item.Name,
                        $"{item.Version}　·　{SizeText(item.Size)}　·　{(item.Enabled ? "已启用" : "已禁用")}\n{path}",
                        QaMessageBox.AccentBlue)));
                    actions.Add(IconButton("folder", "打开所在文件夹", () => RevealInFinder(path)));
                    actions.Add(DeleteButton(path, Rebuild));

                    var metaText = string.IsNullOrWhiteSpace(item.Version) || item.Name.Contains(item.Version, StringComparison.OrdinalIgnoreCase)
                        ? SizeText(item.Size)
                        : item.Version;
                    var desc = string.IsNullOrWhiteSpace(item.Desc)
                        ? $"{SizeText(item.Size)} · 修改于 {TimeText(item.Time)}"
                        : item.Desc;

                    Control? catLine = null;
                    if (kind == ResKind.Mods && !item.IsDir)
                    {
                        catLine = BuildCatLine(item.ModId, item.Fingerprint);
                    }

                    var content = ResRow(item.IsDir ? "folder" : icon, item.Name, metaText, desc, !item.Enabled, actions.ToArray(),
                        catLine, kind == ResKind.Mods && !item.IsDir ? () => OpenModPage(item.ModId, item.Name, item.Fingerprint) : null,
                        out var actionBar, out var iconBox, out var updateMark);
                    if (kind == ResKind.Mods && !item.IsDir)
                    {
                        // key 用 CacheKey（路径|大小|时间），跟 FileFp 同一把钥匙，后台算完指纹后能就地换到真指纹
                        var catKey = item.CacheKey.Length > 0 ? item.CacheKey : path;
                        CatTargets[catKey] = ((TextBlock)catLine!, updateMark, item.ModId, item.Fingerprint);
                        // 缓存里已经有结论的行，建出来就能直接亮
                        if (updateMark is not null)
                        {
                            var newer = HasNewer(item.Fingerprint);
                            updateMark.IsVisible = newer;
                            if (newer && ModCurseForgeLocal.ByFp.TryGetValue(item.Fingerprint, out var cfNow) && cfNow.LatestName.Length > 0)
                                ToolTip.SetTip(updateMark, $"有新版本：{cfNow.LatestName}\n点击可在 CurseForge 上打开");
                        }
                    }
                    var row = RowShell(content, selected.Contains(path));
                    if (actionBar is not null) HoverReveal(row, actionBar);
                    if (kind == ResKind.Mods && !item.IsDir && !string.IsNullOrWhiteSpace(item.IconEntry))
                        LoadIconInto(iconBox, path, item.IconEntry);
                    row.Cursor = new Cursor(StandardCursorType.Hand);
                    // 左键：进/出选择态（连着点几行就是多选）；右键：进这个模组的版本下载界面（PCL 的行为）
                    row.PointerPressed += (_, e) =>
                    {
                        var props = e.GetCurrentPoint(row).Properties;
                        if (props.IsRightButtonPressed)
                        {
                            e.Handled = true;
                            OpenDownloadForMod(item);
                            return;
                        }
                        if (!props.IsLeftButtonPressed) return;
                        e.Handled = true;
                        if (!selected.Add(path)) selected.Remove(path);
                        Dispatcher.UIThread.Post(Rebuild);
                    };
                    body.Children.Add(row);
                }
            }

            // 选中态工具条：有选中就浮出来，跟 PCL 一样说明「已选择 N 个文件」
            var chosen = items.Where(i => selected.Contains(i.Path)).ToList();
            if (chosen.Count == 0)
            {
                selHost.Content = null;
                selHost.IsVisible = false;
            }
            else
            {
                selHost.Content = MakeSelBar(chosen);
                selHost.IsVisible = true;
            }

            listHost.Children.Add(ListPanel(header, body));
            QueueCategoryFetch(items.Where(i => !i.IsDir).ToList());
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
        host.Children.Add(selHost);
        host.Children.Add(listHost);

        Rebuild();

        // ───────── 选中态工具条与批量操作（照 PCL 的「已选择 N 个文件」那一条）─────────

        Control BarBtn(string icon, string text, Action click)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(QaIcon.Make(icon, 13, new SolidColorBrush(TextDark), 1.7));
            content.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(TextDark),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var btn = new Border
            {
                Child = content,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 6, 10, 6),
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            btn.Tapped += (_, _) => click();
            btn.PointerEntered += (_, _) => btn.Background = new SolidColorBrush(Color.Parse("#E7E8EA"));
            btn.PointerExited += (_, _) => btn.Background = Brushes.Transparent;
            return btn;
        }

        Control MakeSelBar(List<ResItem> chosen)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var label = new TextBlock
            {
                Text = $"已选择 {chosen.Count} 个文件",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(TextDark),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 12, 0),
            };
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            actions.Children.Add(BarBtn("refresh", "更新", () => BulkUpdate(chosen)));
            actions.Children.Add(BarBtn("power", "启用", () => SetEnabledBatch(chosen, true)));
            actions.Children.Add(BarBtn("minus", "禁用", () => SetEnabledBatch(chosen, false)));
            actions.Children.Add(BarBtn("heart", "收藏", () => BulkFavorite(chosen)));
            actions.Children.Add(BarBtn("share", "分享所选", () => BulkShare(chosen)));
            actions.Children.Add(BarBtn("trash", "删除", () => BulkDelete(chosen)));
            actions.Children.Add(BarBtn("close", "取消选择", () =>
            {
                selected.Clear();
                Rebuild();
            }));
            Grid.SetColumn(label, 0);
            Grid.SetColumn(actions, 2);
            grid.Children.Add(label);
            grid.Children.Add(actions);
            return new Border
            {
                Child = grid,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.Parse("#F4F5F6")),
                BorderBrush = new SolidColorBrush(LineSoft),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 6),
                Margin = new Thickness(0, 8, 0, 8),
            };
        }

        void SetEnabledBatch(List<ResItem> chosen, bool enable)
        {
            var changed = 0;
            foreach (var it in chosen)
            {
                var on = !it.Path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                if (on == enable) continue;
                try { ToggleMod(it.Path); changed++; } catch { }
            }
            selected.Clear();
            Rebuild();
            if (changed == 0)
                QaMessageBox.Show("启用 / 禁用", "选中的文件本来就是你要的状态。", QaMessageBox.AccentBlue);
        }

        void BulkFavorite(List<ResItem> chosen)
        {
            foreach (var it in chosen)
            {
                var key = ModKeyOf(it);
                if (!FavMods.Add(key)) FavMods.Remove(key);
            }
            SaveFavMods();
            selected.Clear();
            Rebuild();
        }

        void BulkShare(List<ResItem> chosen)
        {
            var text = string.Join("\n", chosen.Select(i => (i.Name + " " + i.Version).Trim()));
            try
            {
                var clip = TopLevel.GetTopLevel(host)?.Clipboard;
                if (clip is not null) _ = clip.SetTextAsync(text);
            }
            catch { }
            QaMessageBox.Show("分享所选", $"已复制 {chosen.Count} 个模组的信息：\n\n{text}", QaMessageBox.AccentBlue);
        }

        void BulkDelete(List<ResItem> chosen)
        {
            QaMessageBox.Show("删除模组", $"确定删除这 {chosen.Count} 个文件？删掉之后要重新下载才能恢复。",
                QaMessageBox.AccentRed, "删除", () =>
                {
                    foreach (var it in chosen)
                    {
                        try
                        {
                            if (it.IsDir) Directory.Delete(it.Path, true);
                            else File.Delete(it.Path);
                        }
                        catch { }
                    }
                    selected.Clear();
                    Rebuild();
                });
        }

        async void BulkUpdate(List<ResItem> chosen)
        {
            var todo = chosen.Where(i => HasNewer(i.Fingerprint)).ToList();
            if (todo.Count == 0)
            {
                QaMessageBox.Show("更新模组", "选中的模组都已经是最新的了。", QaMessageBox.AccentBlue);
                return;
            }

            var mc = VanillaVersion();
            var loader = LoaderName();
            var updated = 0;
            var failed = new List<string>();
            foreach (var it in todo)
            {
                try
                {
                    if (!ModCurseForgeLocal.ByFp.TryGetValue(it.Fingerprint, out var cf) || cf.ModId <= 0)
                    {
                        failed.Add(it.Name);
                        continue;
                    }
                    var files = await ModCurseForge.FilesAsync(cf.ModId.ToString(), mc, loader).ConfigureAwait(true);
                    var best = files.FirstOrDefault();
                    if (best is null)
                    {
                        failed.Add(it.Name);
                        continue;
                    }
                    var target = UniquePath(Path.Combine(dir, SafeName(best.FileName)));
                    var (done, _) = await ModCommunity.DownloadFileAsync(best, target).ConfigureAwait(true);
                    if (!done)
                    {
                        failed.Add(it.Name);
                        continue;
                    }
                    try { File.Delete(it.Path); } catch { }
                    updated++;
                }
                catch { failed.Add(it.Name); }
            }

            selected.Clear();
            Rebuild();
            var msg = $"已更新 {updated} 个模组。";
            if (failed.Count > 0)
                msg += $"\n没能更新：{string.Join("、", failed.Take(5))}{(failed.Count > 5 ? " 等" : "")}";
            QaMessageBox.Show("更新模组", msg, failed.Count > 0 ? QaMessageBox.AccentRed : QaMessageBox.AccentBlue);
        }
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
        var fingerprint = ModCurseForgeLocal.FileFp.TryGetValue(key, out var fp) ? fp : 0u;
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
                IconEntry = cached.Icon,
                ModId = cached.ModId,
                Fingerprint = fingerprint,
                CacheKey = key,
            };
        }

        string name = fallback.Length > 0 ? fallback : baseName;
        var version = VersionOf(baseName);
        var desc = "";
        string? iconEntry = null;
        var modId = "";
        try
        {
            using var zip = ZipFile.OpenRead(file);
            iconEntry = ReadIconEntry(zip);
            var fabric = zip.GetEntry("fabric.mod.json");
            if (fabric is not null)
            {
                using var reader = new StreamReader(fabric.Open());
                var node = JsonNode.Parse(reader.ReadToEnd()) as JsonObject;
                var n = node?["name"]?.ToString() ?? node?["id"]?.ToString();
                if (!string.IsNullOrWhiteSpace(n)) name = n!;
                modId = node?["id"]?.ToString() ?? "";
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
                    var mid = Regex.Match(toml, @"(?m)^\s*modId\s*=\s*""([^""]+)""");
                    if (mid.Success) modId = mid.Groups[1].Value;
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

        ModMetaCache[key] = (fi.Length, fi.LastWriteTimeUtc.Ticks, name, version, desc, iconEntry, modId);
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
            IconEntry = iconEntry,
            ModId = modId,
            Fingerprint = fingerprint,
            CacheKey = key,
        };
    }

    /// <summary>从 jar 里找模组图标：Fabric / Quilt 的 icon、Forge 的 logoFile，最后退到常见文件名。</summary>
    private static string? ReadIconEntry(ZipArchive zip)
    {
        // Pack 的位图路径（可能是字符串，也可能是 {"32": "assets/…/icon.png"}）
        static string? Pick(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                return obj.Select(kv => (Key: kv.Key, Val: kv.Value?.ToString()))
                    .Where(t => !string.IsNullOrWhiteSpace(t.Val))
                    .OrderByDescending(t => int.TryParse(t.Key, out var size) ? size : 0)
                    .Select(t => t.Val)
                    .FirstOrDefault();
            }
            var plain = node?.ToString();
            return string.IsNullOrWhiteSpace(plain) ? null : plain;
        }

        static string? FromJson(string json)
        {
            try
            {
                if (JsonNode.Parse(json) is not JsonObject obj) return null;
                var direct = Pick(obj["icon"]);
                if (direct is not null) return direct;
                // Quilt：quilt_loader.metadata.icon
                if (obj["quilt_loader"] is JsonObject ql && ql["metadata"] is JsonObject meta)
                    return Pick(meta["icon"]);
                return null;
            }
            catch { return null; }
        }

        try
        {
            foreach (var name in new[] { "fabric.mod.json", "quilt.mod.json" })
            {
                var e = zip.GetEntry(name);
                if (e is null) continue;
                using var reader = new StreamReader(e.Open());
                var icon = FromJson(reader.ReadToEnd());
                if (!string.IsNullOrWhiteSpace(icon)) return icon!.TrimStart('/');
            }

            foreach (var name in new[] { "META-INF/mods.toml", "META-INF/neoforge.mods.toml" })
            {
                var e = zip.GetEntry(name);
                if (e is null) continue;
                using var reader = new StreamReader(e.Open());
                var m = Regex.Match(reader.ReadToEnd(), @"(?m)^\s*logoFile\s*=\s*""([^""]+)""");
                if (m.Success) return m.Groups[1].Value.TrimStart('/');
            }

            var mcmod = zip.GetEntry("mcmod.info");
            if (mcmod is not null)
            {
                using var reader = new StreamReader(mcmod.Open());
                var m = Regex.Match(reader.ReadToEnd(), @"""logoFile""\s*:\s*""([^""]+)""");
                if (m.Success && !m.Groups[1].Value.Contains("${", StringComparison.Ordinal))
                    return m.Groups[1].Value.TrimStart('/');
            }

            foreach (var cand in new[] { "icon.png", "logo.png", "assets/icon.png" })
                if (zip.GetEntry(cand) is not null) return cand;

            return zip.Entries
                .Where(e => e.FullName.EndsWith("/icon.png", StringComparison.OrdinalIgnoreCase)
                            || e.FullName.EndsWith("/logo.png", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName.Length)
                .Select(e => e.FullName)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private static string IconKey(string jar, string entry)
    {
        try { return jar + "|" + entry + "|" + new FileInfo(jar).LastWriteTimeUtc.Ticks; }
        catch { return jar + "|" + entry; }
    }

    private static Bitmap? LoadModIcon(string jar, string entry)
    {
        var key = IconKey(jar, entry);
        if (ModIconCache.TryGetValue(key, out var hit)) return hit;

        ModIconGate.Wait();
        try
        {
            if (ModIconCache.TryGetValue(key, out hit)) return hit;
            Bitmap? bmp = null;
            try
            {
                using var zip = ZipFile.OpenRead(jar);
                var e = zip.GetEntry(entry.TrimStart('/'));
                if (e is not null)
                {
                    using var s = e.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    ms.Position = 0;
                    bmp = new Bitmap(ms);
                }
            }
            catch { /* 图标坏了就留默认方块 */ }
            ModIconCache[key] = bmp;
            return bmp;
        }
        finally { ModIconGate.Release(); }
    }

    private static Control IconVisual(Bitmap bmp) => new Avalonia.Controls.Shapes.Rectangle
    {
        Width = 32,
        Height = 32,
        RadiusX = 7,
        RadiusY = 7,
        Fill = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill },
    };

    // ═══════ 模组分类标签（CurseForge 指纹优先，Modrinth 兜底，本地缓存，取不到就不显示） ═══════

    private static readonly HashSet<string> CatInFlight = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>行里的分类小字 + 「有新版」小图标，后台数据回来后直接在这里改。</summary>
    private static readonly Dictionary<string, (TextBlock Tb, Control? Update, string ModId, uint Fp)> CatTargets = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Threading.SemaphoreSlim CatGate = new(2);

    private static readonly Dictionary<string, string> CatZh = new(StringComparer.OrdinalIgnoreCase)
    {
        ["optimization"] = "性能优化",
        ["library"] = "支持库",
        ["decoration"] = "装饰",
        ["utility"] = "实用工具",
        ["api"] = "API",
        ["adventure"] = "冒险",
        ["worldgen"] = "世界生成",
        ["mobs"] = "生物",
        ["equipment"] = "装备",
        ["storage"] = "存储",
        ["technology"] = "科技",
        ["magic"] = "魔法",
        ["management"] = "管理",
        ["game-mechanics"] = "游戏机制",
        ["minigame"] = "小游戏",
        ["cursed"] = "怪异",
        ["gui"] = "界面",
        ["font"] = "字体",
        ["locale"] = "语言",
        ["transportation"] = "交通",
        ["food"] = "食物",
        ["economy"] = "经济",
        ["social"] = "社交",
        ["building"] = "建筑",
        ["client"] = "客户端",
        ["server"] = "服务端",
        ["datapack"] = "数据包",
        ["modloader"] = "加载器",
    };

    /// <summary>模组信息缓存（分类 + 最新版本 + Modrinth 兜底分类）就一个文件，放在 .qingyao 里。</summary>
    private string ModInfoPath()
    {
        try
        {
            var inst = InstanceDir();
            var gameRoot = Directory.GetParent(inst)?.Parent?.FullName ?? inst;
            var dir = Path.Combine(gameRoot, ".qingyao");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, ModCurseForgeLocal.CacheFileName);
        }
        catch { return ""; }
    }

    /// <summary>首次进页面先把缓存读进来，断网也能直接显示上次的分类。</summary>
    private void EnsureCatCache() => ModCurseForgeLocal.Load(ModInfoPath());

    /// <summary>当前实例的「MC 版本|加载器」，换了实例只重算最新版本那一段。</summary>
    private string ModScope()
    {
        var mc = VanillaVersion();
        var loader = LoaderName();
        return mc + "|" + loader;
    }

    /// <summary>实例的原版版本号：优先读版本 json 的 inheritsFrom，没有就从实例名第一段取。</summary>
    private string VanillaVersion()
    {
        try
        {
            var dir = InstanceDir();
            var json = Path.Combine(dir, _versionId + ".json");
            if (File.Exists(json))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(json));
                if (doc.RootElement.TryGetProperty("inheritsFrom", out var inh))
                {
                    var v = inh.GetString() ?? "";
                    if (v.Length > 0) return v;
                }
                if (doc.RootElement.TryGetProperty("id", out var id))
                {
                    var v = id.GetString() ?? "";
                    if (v.Length > 0) return v;
                }
            }
        }
        catch { }
        var name = _versionId ?? "";
        var dash = name.IndexOf('-');
        return dash > 0 ? name[..dash] : name;
    }

    /// <summary>实例用的加载器名（fabric / forge / neoforge / quilt / 空）。</summary>
    private string LoaderName()
    {
        var name = (_versionId ?? "").ToLowerInvariant();
        if (name.Contains("neoforge")) return "neoforge";
        if (name.Contains("fabric")) return "fabric";
        if (name.Contains("quilt")) return "quilt";
        if (name.Contains("forge")) return "forge";
        return "";
    }

    private static int CfLoaderType(string loader) => loader switch
    {
        "forge" => 1,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        _ => 0,
    };

    /// <summary>一行该显示哪些分类：CurseForge 的优先（跟 PCL 同一套分类），没有再退到 Modrinth。</summary>
    private static string[] CatsFor(string modId, uint fp)
    {
        var list = new List<string>();
        if (fp > 0 && ModCurseForgeLocal.ByFp.TryGetValue(fp, out var cf) && cf.Tags.Length > 0)
        {
            foreach (var c in cf.Tags) if (c.Length > 0 && !list.Contains(c)) list.Add(c);
        }
        if (list.Count == 0 && modId.Length > 0 && ModCurseForgeLocal.ModrinthCats.TryGetValue(modId, out var cats))
        {
            foreach (var c in cats) if (c.Length > 0 && !list.Contains(c)) list.Add(c);
        }
        return list.Take(3).ToArray();
    }

    /// <summary>这个 jar 在 CurseForge 上是不是已经落后了（本地 fileId 跟该版本最新 fileId 比）。</summary>
    private static bool HasNewer(uint fp)
    {
        if (fp == 0) return false;
        if (!ModCurseForgeLocal.ByFp.TryGetValue(fp, out var cf)) return false;
        return cf.HasNewer;
    }

    /// <summary>PCL 模组行版本后面那个「有新版」小图标（21×21、四成透明，平时藏起来）。</summary>
    private static Control BuildUpdateMark()
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(
                "M640 768H384l-32-32V509H213L190 454l298-298h45l298 298L810 509h-138v226z " +
                "m-224-64h192V477l32-32h93L512 223 290 445H384l32 32zM352 831h320v64h-320z"),
            Stretch = Stretch.Uniform,
            Fill = new SolidColorBrush(Colors.Black),
            Width = 13,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        return new Border
        {
            Width = 17,
            Height = 17,
            CornerRadius = new CornerRadius(4),
            Background = Brushes.Transparent,
            Opacity = 0.42, // PCL 那颗更新钮也是四成不透明度，不抢标题
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 1, 0, 0),
            IsVisible = false,
            Child = path,
        };
    }

    /// <summary>描述行左边那一截蓝色分类小字（没有数据时整块不显示，不占位）。</summary>
    private Control BuildCatLine(string modId, uint fp)
    {
        EnsureCatCache();
        var tb = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#7E9AC4")),
            VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1,
            IsVisible = false,
        };
        var cats = CatsFor(modId, fp);
        if (cats.Length > 0)
        {
            tb.Text = string.Join("  ", cats);
            tb.IsVisible = true;
        }
        return tb;
    }

    /// <summary>后台数据回来后就地刷新所有可见行：分类小字 + 「有新版」图标（不 Rebuild，免得列表跳动）。</summary>
    private static void RefreshCatLines()
    {
        foreach (var kv in CatTargets.ToArray())
        {
            // 指纹可能是后台刚算出来的，按行路径重新取一次，取不到才退回构建时的值
            var fp = ModCurseForgeLocal.FileFp.TryGetValue(kv.Key, out var fresh) ? fresh : kv.Value.Fp;
            if (fp != kv.Value.Fp) CatTargets[kv.Key] = (kv.Value.Tb, kv.Value.Update, kv.Value.ModId, fp);

            var cats = CatsFor(kv.Value.ModId, fp);
            if (cats.Length > 0)
            {
                var tb = kv.Value.Tb;
                tb.Text = string.Join("  ", cats);
                tb.IsVisible = true;
            }

            if (kv.Value.Update is { } mark)
            {
                var newer = HasNewer(fp);
                mark.IsVisible = newer;
                if (newer && ModCurseForgeLocal.ByFp.TryGetValue(fp, out var cf) && cf.LatestName.Length > 0)
                    ToolTip.SetTip(mark, $"有新版本：{cf.LatestName}\n点击可在 CurseForge 上打开");
            }
        }
    }

    private void QueueCategoryFetch(List<ResItem> items)
    {
        EnsureCatCache();

        var scope = ModScope();
        var mc = VanillaVersion();
        var loaderType = CfLoaderType(LoaderName());

        // Modrinth 侧：还缺分类的 modId
        var modIds = items
            .Where(i => i.ModId.Length > 0 && !ModCurseForgeLocal.ModrinthCats.ContainsKey(i.ModId))
            .Select(i => i.ModId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(CatInFlight.Add)
            .Take(80)
            .ToList();

        // CurseForge 侧：这一页里的全部 jar（指纹没算过的也算）
        var jars = items
            .Where(i => i.Path.Length > 0 && i.CacheKey.Length > 0)
            .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().Path, g.First().CacheKey))
            .Take(400)
            .ToList();

        if (modIds.Count == 0 && jars.Count == 0) return;

        _ = Task.Run(async () =>
        {
            // CurseForge：指纹 → modId → 分类 + 最新版本，一次批量搞定
            try
            {
                if (jars.Count > 0 && await ModCurseForgeLocal.ResolveAsync(jars, scope, mc, loaderType))
                    Dispatcher.UIThread.Post(RefreshCatLines);
            }
            catch { /* 断网就只留缓存里已有的 */ }

            // Modrinth：兜底（CurseForge 上没有的模组）
            foreach (var id in modIds)
            {
                try
                {
                    await CatGate.WaitAsync();
                    try
                    {
                        var cats = await FetchCatsAsync(id);
                        ModCurseForgeLocal.ModrinthCats[id] = cats;
                        if (cats.Length > 0) Dispatcher.UIThread.Post(RefreshCatLines);
                    }
                    finally { CatGate.Release(); }
                }
                catch { ModCurseForgeLocal.ModrinthCats[id] = Array.Empty<string>(); }
                finally { CatInFlight.Remove(id); }
            }
            ModCurseForgeLocal.Save();
        });
    }

    private static async Task<string[]> FetchCatsAsync(string modId)
    {
        var url = "https://api.modrinth.com/v2/search?limit=1&query=" + Uri.EscapeDataString(modId);
        var json = await SrvHttp.GetStringAsync(url);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("hits", out var hits) || hits.GetArrayLength() == 0)
            return Array.Empty<string>();

        var hit = hits[0];
        var slug = hit.TryGetProperty("slug", out var sl) ? sl.GetString() ?? "" : "";
        // 只认 slug 和 mod id 对得上的结果，免得把别的模组的分类贴上来
        if (slug.Length == 0 ||
            !(string.Equals(slug, modId, StringComparison.OrdinalIgnoreCase)
              || slug.StartsWith(modId, StringComparison.OrdinalIgnoreCase)
              || modId.StartsWith(slug, StringComparison.OrdinalIgnoreCase)))
            return Array.Empty<string>();

        if (!hit.TryGetProperty("categories", out var catNode) || catNode.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        return catNode.EnumerateArray()
            .Select(e => e.GetString() ?? "")
            .Where(v => v.Length > 0)
            .Select(v => CatZh.TryGetValue(v, out var zh) ? zh : "")
            .Where(v => v.Length > 0)
            .Distinct()
            .Take(3)
            .ToArray();
    }

    // ───────── 收藏（「收藏」tab 与工具条里的收藏按钮共用）─────────

    private const string FavFileName = "favmods.txt";
    private static string FavFile = "";
    private static readonly HashSet<string> FavMods = new(StringComparer.OrdinalIgnoreCase);

    private static void EnsureFavMods(string file)
    {
        if (FavFile == file) return;
        FavFile = file;
        FavMods.Clear();
        try
        {
            if (File.Exists(file))
                foreach (var line in File.ReadAllLines(file))
                {
                    var v = line.Trim();
                    if (v.Length > 0) FavMods.Add(v);
                }
        }
        catch { }
    }

    private static void SaveFavMods()
    {
        try
        {
            var dir = Path.GetDirectoryName(FavFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllLines(FavFile, FavMods.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        }
        catch { }
    }

    /// <summary>模组的稳定键：有本地 modid 就用它，没有就用文件名（收藏、去重都靠这个）。</summary>
    private static string ModKeyOf(ResItem item)
        => item.ModId.Length > 0
            ? item.ModId.ToLowerInvariant()
            : Path.GetFileName(item.Path).ToLowerInvariant();

    /// <summary>右键模组：跳进「资源下载」里这个模组的版本列表（PCL 的做法，不开浏览器）。</summary>
    private static void OpenDownloadForMod(ResItem item)
    {
        var key = ProjectKeyOf(item);
        if (key.Length == 0)
        {
            QaMessageBox.Show("打开版本下载", "这个文件还没对上 CurseForge / Modrinth 的项目，等分类和指纹算完（或在文件信息里确认网络）再试。",
                QaMessageBox.AccentBlue);
            return;
        }
        WinMain.Current?.OpenDownloadProject(key);
    }

    /// <summary>项目 id：CF 指纹命中的数字 id 最准，其次 slug，最后退回本地 modid（Modrinth 上通常就是 slug）。</summary>
    private static string ProjectKeyOf(ResItem item)
    {
        try
        {
            if (item.Fingerprint > 0 && ModCurseForgeLocal.ByFp.TryGetValue(item.Fingerprint, out var cf))
            {
                if (cf.ModId > 0) return cf.ModId.ToString();
                if (cf.Slug.Length > 0) return cf.Slug;
            }
        }
        catch { }
        return item.ModId;
    }

    private static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => bad.Contains(c) ? '_' : c).ToArray();
        var s = new string(chars).Trim();
        return s.Length == 0 ? "download.jar" : s;
    }

    /// <summary>打开模组页面：CurseForge 认得出来就去 CurseForge，否则退回 Modrinth 搜索。</summary>
    private static void OpenModPage(string modId, string name, uint fp)
    {
        try
        {
            if (fp > 0 && ModCurseForgeLocal.ByFp.TryGetValue(fp, out var cf) && cf.Slug.Length > 0)
            {
                OpenUrl("https://www.curseforge.com/minecraft/mc-mods/" + cf.Slug);
                return;
            }
        }
        catch { }
        OpenModrinth(modId, name);
    }

    private static void OpenUrl(string url)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                System.Diagnostics.Process.Start("open", new[] { url });
            else
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private static void OpenModrinth(string modId, string name)
    {
        var q = modId.Length > 0 ? modId : name;
        OpenUrl("https://modrinth.com/mods?q=" + Uri.EscapeDataString(q));
    }

    /// <summary>后台把 jar 里的图标解出来，回来再换掉默认方块（不阻塞列表构建）。</summary>
    private static void LoadIconInto(Border box, string jar, string entry)
    {
        if (ModIconCache.TryGetValue(IconKey(jar, entry), out var hit))
        {
            if (hit is not null)
            {
                box.Background = Brushes.Transparent;
                box.Child = IconVisual(hit);
            }
            return;
        }

        _ = Task.Run(() =>
        {
            var bmp = LoadModIcon(jar, entry);
            if (bmp is null) return;
            Dispatcher.UIThread.Post(() =>
            {
                box.Background = Brushes.Transparent;
                box.Child = IconVisual(bmp);
            });
        });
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
