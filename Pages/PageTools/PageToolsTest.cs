using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Qingyao;

/// <summary>
/// 工具 · 百宝箱：清理游戏垃圾、今日人品、建快捷方式、启动计数；
/// 下载自定义文件、下载正版玩家皮肤、查服务器状态；自定义成就图片与皮肤头像生成。
/// 这里每一项都是真执行的，不是示意按钮。
/// </summary>
public sealed class PageToolsTest : UserControl, IRefreshablePage
{
    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly HttpClient _http = ModServices.Shared.Http;

    private readonly TextBlock _toolbarStatus = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    private readonly TextBox _urlBox = new() { PlaceholderText = ModLang.T("box.hint.url") };
    private readonly TextBox _saveDirBox = new();
    private readonly TextBox _fileNameBox = new() { PlaceholderText = ModLang.T("box.hint.name") };
    private readonly ProgressBar _downloadBar = new() { Height = 5, IsVisible = false };
    private readonly TextBlock _downloadStatus = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    private readonly TextBox _skinNameBox = new() { PlaceholderText = ModLang.T("box.hint.player") };
    private readonly TextBlock _skinStatus = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };
    private readonly Image _skinPreview = new() { Width = 64, Height = 64, Stretch = Stretch.Uniform };

    private readonly TextBox _serverBox = new() { PlaceholderText = "服务器地址，如 mc.hypixel.net" };
    private readonly TextBlock _serverStatus = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    private readonly TextBox _achItem = new() { PlaceholderText = "物品 ID，如 diamond" };
    private readonly TextBox _achName = new() { PlaceholderText = "成就名（英文）" };
    private readonly TextBox _achLine1 = new() { PlaceholderText = "第一行" };
    private readonly TextBox _achLine2 = new() { PlaceholderText = "第二行（可选）" };
    private readonly Image _achPreview = new() { Height = 92, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _achStatus = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    private readonly TextBox _avatarSkinBox = new() { PlaceholderText = "选择一个皮肤 PNG（64×64 或 64×32）" };
    private readonly Image _avatarPreview = new()
    {
        Width = 64,
        Height = 64,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
    };
    private readonly TextBlock _avatarStatus = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };

    private RenderTargetBitmap? _achBitmap;
    private byte[]? _downloadedSkin;
    private string _downloadedSkinName = "";
    private Bitmap? _avatarBitmap;

    public PageToolsTest()
    {
        Content = Build();
        _saveDirBox.Text = Path.Combine(ModBase.DataDir, "MyDownload");
        Directory.CreateDirectory(_saveDirBox.Text!);
        AutoLoadSkin();
    }

    private Control Build()
    {
        var toolbox = UiKit.Card(ModLang.T("box.title"),
            UiKit.Buttons(
                UiKit.Button(ModLang.T("box.clean"), CleanGarbage),
                UiKit.Button(ModLang.T("box.fortune"), Fortune),
                UiKit.Button(ModLang.T("box.shortcut"), CreateShortcut),
                UiKit.Button(ModLang.T("box.count"), ShowLaunchCounts)),
            _toolbarStatus);

        var downloadCard = UiKit.Card(ModLang.T("box.dl.title"),
            UiKit.Note(ModLang.T("box.dl.note")),
            UiKit.Row(ModLang.T("box.dl.url"), _urlBox),
            UiKit.Row(ModLang.T("box.dl.dir"), new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8,
                Children =
                {
                    _saveDirBox,
                    PlaceButton(UiKit.Button(ModLang.T("box.dl.pick"), async () =>
                    {
                        var path = await PageSetupActions.PickFolder(this, "选择保存目录");
                        if (!string.IsNullOrWhiteSpace(path)) _saveDirBox.Text = path;
                    }), 1),
                },
            }),
            UiKit.Row(ModLang.T("box.dl.name"), _fileNameBox),
            _downloadBar,
            UiKit.Buttons(
                UiKit.Button(ModLang.T("box.dl.start"), async () => await DownloadAsync(), primary: true),
                UiKit.Button(ModLang.T("box.dl.open"), () => PageSetupActions.OpenPath(_saveDirBox.Text ?? ModBase.DataDir))),
            _downloadStatus);

        var skinPreviewHost = new Border
        {
            Width = 64, Height = 64,
            CornerRadius = new CornerRadius(8),
            Background = UiKit.Res("QaSurface2Brush", "#F5F5F5"),
            Child = _skinPreview,
        };

        var skinRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children =
            {
                skinPreviewHost,
                new StackPanel
                {
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        _skinStatus,
                        UiKit.Buttons(UiKit.Button(ModLang.T("box.skin.save"), SaveDownloadedSkin)),
                    },
                },
            },
        };

        var skinCard = UiKit.Card(ModLang.T("box.skin.title"),
            UiKit.Row(ModLang.T("box.skin.name"), _skinNameBox),
            UiKit.Buttons(UiKit.Button(ModLang.T("box.skin.fetch"), async () => await FetchSkinAsync())),
            skinRow);

        var serverCard = UiKit.Card(ModLang.T("box.server.title"),
            UiKit.Row(ModLang.T("box.server.addr"), new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8,
                Children =
                {
                    _serverBox,
                    PlaceButton(UiKit.Button(ModLang.T("box.server.query"), async () => await QueryServerAsync()), 1),
                },
            }),
            _serverStatus);

        var achievement = UiKit.Fold(ModLang.T("box.ach.title"), new StackPanel
        {
            Spacing = 10,
            Children =
            {
                UiKit.Row("物品名 (ID)", _achItem),
                UiKit.Row("成就名", _achName),
                UiKit.Row("第一行", _achLine1),
                UiKit.Row("第二行（可选）", _achLine2),
                UiKit.Buttons(
                    UiKit.Button("预览成就图像", () => _ = RenderAchievementAsync(save: false)),
                    UiKit.Button("保存图片", () => _ = RenderAchievementAsync(save: true))),
                _achPreview,
                _achStatus,
            },
        });

        var avatar = UiKit.Fold(ModLang.T("box.avatar.title"), new StackPanel
        {
            Spacing = 10,
            Children =
            {
                UiKit.Row(ModLang.T("box.avatar.file"), new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 8,
                    Children =
                    {
                        _avatarSkinBox,
                        PlaceButton(UiKit.Button(ModLang.T("box.avatar.pick"), async () =>
                        {
                            var path = await PageSetupActions.PickFile(this, "选择皮肤 PNG");
                            if (string.IsNullOrWhiteSpace(path)) return;
                            _avatarSkinBox.Text = path;
                            _cfg.SetText("tools.skin_path", path);
                            MakeAvatar(path);
                        }), 1),
                    },
                }),
                UiKit.Row(ModLang.T("box.avatar.size"), new TextBlock { Text = "64 × 64", Classes = { "body" } }),
                UiKit.Buttons(
                    UiKit.Button(ModLang.T("box.avatar.cache"), UseCachedSkin),
                    UiKit.Button(ModLang.T("box.avatar.save"), SaveAvatar)),
                _avatarPreview,
                _avatarStatus,
            },
        });

        return UiKit.Page(toolbox, downloadCard, skinCard, serverCard, achievement, avatar);
    }

    private static Control PlaceButton(Control child, int column)
    {
        Grid.SetColumn(child, column);
        return child;
    }

    // ---------- 百宝箱四个按钮 ----------

    private void CleanGarbage()
    {
        long freed = 0;
        var removed = 0;
        try
        {
            var root = _cfg.GameRoot;
            var dirs = new List<string>();
            if (Directory.Exists(Path.Combine(root, "versions")))
            {
                foreach (var dir in Directory.GetDirectories(Path.Combine(root, "versions")))
                    dirs.Add(dir);
            }

            dirs.Add(root);
            foreach (var dir in dirs)
            {
                foreach (var sub in new[] { "logs", "crash-reports" })
                {
                    var path = Path.Combine(dir, sub);
                    if (!Directory.Exists(path)) continue;
                    foreach (var file in new DirectoryInfo(path).GetFiles("*", SearchOption.TopDirectoryOnly))
                    {
                        if (file.Name.EndsWith(".DS_Store", StringComparison.OrdinalIgnoreCase)) continue;
                        freed += file.Length;
                        file.Delete();
                        removed++;
                    }
                }
            }

            _toolbarStatus.Text = $"清理完成：删掉 {removed} 个日志 / 崩溃报告文件，释放 {PageSetupActions.Human(freed)}。";
        }
        catch (Exception ex)
        {
            _toolbarStatus.Text = "清理时出错：" + ex.Message;
        }
    }

    private void Fortune()
    {
        // 按「日期」当随机种子：同一天点多少次都是同一个数，第二天自然换一个。
        // 万一相邻两天撞上同一个值，就顺延一格，保证「今天和昨天不一样」。
        static int Daily(DateTime day)
        {
            // 用日期做一次哈希混合，而不是直接当 Random 的种子：
            // Random(种子) 只差 1 的相邻种子会产出高度相关的序列，看着像在跳固定步长。
            var x = (uint)(day.Year * 10000 + day.Month * 100 + day.Day);
            x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16;
            return (int)(x % 101);
        }

        var today = DateTime.Today;
        var value = Daily(today);
        if (value == Daily(today.AddDays(-1))) value = (value + 1) % 101;

        var commentKey = value switch
        {
            >= 90 => "fortune.c1",
            >= 70 => "fortune.c2",
            >= 45 => "fortune.c3",
            >= 25 => "fortune.c4",
            _ => "fortune.c5",
        };

        QaMessageBox.Show(
            ModLang.F("fortune.title", today.ToString("yyyy/M/d")),
            ModLang.F("fortune.body", value, ModLang.T(commentKey)),
            QaMessageBox.AccentPink);
    }

    private void ShowLaunchCounts()
    {
        // 只统计「启动器真把游戏拉起来」的次数（launch_counts 每启动成功一次 +1），
        // 打开页面、点按钮之类都不算。
        var total = 0;
        if (_cfg.Root["launch_counts"] is System.Text.Json.Nodes.JsonObject counts)
        {
            foreach (var kv in counts)
                total += int.TryParse(kv.Value?.ToString(), out var n) ? n : 0;
        }

        var body = total > 0
            ? ModLang.F("count.body", total)
            : ModLang.T("count.empty");
        QaMessageBox.Show(ModLang.T("count.title"), body, QaMessageBox.AccentBlue);
    }

    private void CreateShortcut()
    {
        _toolbarStatus.Text = ModShortcut.Create();
        var appDir = Path.Combine(ModBase.HomeDir, "Desktop", "青瑶启动器.app");
        if (OperatingSystem.IsMacOS() && Directory.Exists(appDir))
            PageSetupActions.RevealFile(appDir);
    }

    // ---------- 下载自定义文件 ----------

    private async Task DownloadAsync()
    {
        var url = (_urlBox.Text ?? "").Trim();
        if (url.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            _downloadStatus.Text = "先填一个完整的 URL。";
            return;
        }

        var dir = _saveDirBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(ModBase.DataDir, "MyDownload");
        Directory.CreateDirectory(dir);

        var name = (_fileNameBox.Text ?? "").Trim();
        if (name.Length == 0) name = Path.GetFileName(uri.LocalPath);
        if (name.Length == 0) name = "download.bin";
        var target = Path.Combine(dir, name);

        _downloadBar.IsVisible = true;
        _downloadBar.Value = 0;
        _downloadStatus.Text = "正在连接…";
        try
        {
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var source = await response.Content.ReadAsStreamAsync();
            await using var dest = File.Create(target);
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await source.ReadAsync(buffer)) > 0)
            {
                await dest.WriteAsync(buffer.AsMemory(0, n));
                read += n;
                if (total > 0)
                {
                    var percent = read * 100.0 / total;
                    Dispatcher.UIThread.Post(() =>
                    {
                        _downloadBar.Value = percent;
                        _downloadStatus.Text = $"{percent:0.0}% · {PageSetupActions.Human(read)} / {PageSetupActions.Human(total)}";
                    });
                }
            }

            _downloadBar.Value = 100;
            _downloadStatus.Text = $"下载完成：{target}（{PageSetupActions.Human(read)}）";
        }
        catch (Exception ex)
        {
            _downloadStatus.Text = "下载失败：" + ex.Message;
        }
    }

    // ---------- 正版皮肤 ----------

    private async Task FetchSkinAsync()
    {
        var name = (_skinNameBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            _skinStatus.Text = "先填玩家名。";
            return;
        }

        _skinStatus.Text = "正在向 Mojang 查…";
        try
        {
            var profile = await _http.GetStringAsync(
                "https://api.mojang.com/users/profiles/minecraft/" + Uri.EscapeDataString(name));
            using var doc = JsonDocument.Parse(profile);
            var id = doc.RootElement.GetProperty("id").GetString() ?? "";
            var realName = doc.RootElement.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? name : name;

            var session = await _http.GetStringAsync(
                "https://sessionserver.mojang.com/session/minecraft/profile/" + id);
            using var sessionDoc = JsonDocument.Parse(session);
            var textureValue = sessionDoc.RootElement.GetProperty("properties")[0].GetProperty("value").GetString() ?? "";
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(textureValue));
            using var textureDoc = JsonDocument.Parse(decoded);
            var skinUrl = textureDoc.RootElement.GetProperty("textures").GetProperty("SKIN").GetProperty("url").GetString() ?? "";
            if (skinUrl.Length == 0)
            {
                _skinStatus.Text = "这个账户没有皮肤。";
                return;
            }

            _downloadedSkin = await _http.GetByteArrayAsync(skinUrl);
            _downloadedSkinName = realName;
            using var stream = new MemoryStream(_downloadedSkin);
            _skinPreview.Source = new Bitmap(stream);
            _skinStatus.Text = $"已获取 {realName} 的皮肤（{PageSetupActions.Human(_downloadedSkin.Length)}），点「保存皮肤」存到本地。";
        }
        catch (Exception ex)
        {
            _skinStatus.Text = "获取失败：" + ex.Message + "（名字拼错、没联网或者对方没有皮肤）";
        }
    }

    private void SaveDownloadedSkin()
    {
        if (_downloadedSkin is null)
        {
            _skinStatus.Text = "还没获取到皮肤。";
            return;
        }

        try
        {
            var dir = Path.Combine(ModBase.DataDir, "skins");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, _downloadedSkinName + ".png");
            File.WriteAllBytes(path, _downloadedSkin);
            _skinStatus.Text = "皮肤已保存：" + path;
            PageSetupActions.RevealFile(path);
        }
        catch (Exception ex)
        {
            _skinStatus.Text = "保存失败：" + ex.Message;
        }
    }

    // ---------- 服务器状态 ----------

    private async Task QueryServerAsync()
    {
        var address = (_serverBox.Text ?? "").Trim();
        if (address.Length == 0)
        {
            _serverStatus.Text = "先填服务器地址。";
            return;
        }

        _serverStatus.Text = "正在查询…";
        try
        {
            var json = await _http.GetStringAsync("https://api.mcsrvstat.us/3/" + Uri.EscapeDataString(address));
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("online", out var online) || !online.GetBoolean())
            {
                _serverStatus.Text = "查询不到这个服务器：地址不对，或者服务端没开。";
                return;
            }

            var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "未知"
                : "未知";
            var players = "未知";
            if (root.TryGetProperty("players", out var p))
            {
                var on = p.TryGetProperty("online", out var o) ? o.GetInt32() : 0;
                var max = p.TryGetProperty("max", out var m) ? m.GetInt32() : 0;
                players = $"{on} / {max}";
            }

            _serverStatus.Text = $"在线　·　版本 {version}　·　玩家 {players}";
        }
        catch (Exception ex)
        {
            _serverStatus.Text = "查询失败：" + ex.Message;
        }
    }

    // ---------- 成就图片 ----------

    private async Task RenderAchievementAsync(bool save)
    {
        var item = (_achItem.Text ?? "").Trim();
        var title = (_achName.Text ?? "").Trim();
        if (title.Length == 0)
        {
            _achStatus.Text = "至少填一个成就名。";
            return;
        }

        try
        {
            var card = BuildAchievementCard(item, title, (_achLine1.Text ?? "").Trim(), (_achLine2.Text ?? "").Trim());
            const int width = 640;
            const int height = 128;
            card.Measure(new Size(width, height));
            card.Arrange(new Rect(0, 0, width, height));
            // 不 dispose：Image 会一直引用这张位图，释放掉会在下一次布局时崩
            var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
            bitmap.Render(card);
            _achBitmap = bitmap;
            _achPreview.Source = bitmap;

            if (save)
            {
                var dir = Path.Combine(ModBase.DataDir, "tools");
                Directory.CreateDirectory(dir);
                var safe = new string(title.Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray());
                if (safe.Length == 0) safe = "achievement";
                var path = Path.Combine(dir, safe + ".png");
                bitmap.Save(path);
                _achStatus.Text = "已保存：" + path;
                PageSetupActions.RevealFile(path);
            }
            else
            {
                _achStatus.Text = "预览已生成（640 × 128），满意就点「保存图片」。";
            }
        }
        catch (Exception ex)
        {
            _achStatus.Text = "生成失败：" + ex.Message;
        }

        await Task.CompletedTask;
    }

    private static Control BuildAchievementCard(string item, string title, string line1, string line2)
    {
        var iconText = item.Length > 0
            ? new string(item.TakeWhile(c => c != '_').Take(2).ToArray()).ToUpperInvariant()
            : "??";

        var icon = new Border
        {
            Width = 76,
            Height = 76,
            Background = new SolidColorBrush(Color.Parse("#F2F2F2")),
            BorderBrush = new SolidColorBrush(Color.Parse("#8A8A8A")),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = iconText,
                FontSize = 26,
                FontWeight = FontWeight.Bold,
                Foreground = new SolidColorBrush(Color.Parse("#3D3D3D")),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var texts = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 21,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#FFDD55")),
                },
                new TextBlock
                {
                    Text = line1.Length > 0 ? line1 : " ",
                    FontSize = 15,
                    Foreground = new SolidColorBrush(Color.Parse("#EDEDED")),
                },
                new TextBlock
                {
                    Text = line2,
                    FontSize = 15,
                    Foreground = new SolidColorBrush(Color.Parse("#C8C8C8")),
                    IsVisible = line2.Length > 0,
                },
            },
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 16,
            Margin = new Thickness(18, 16, 18, 16),
            Children = { icon, texts },
        };
        Grid.SetColumn(texts, 1);

        return new Border
        {
            Width = 640,
            Height = 128,
            Background = new SolidColorBrush(Color.Parse("#2B2B2B")),
            BorderBrush = new SolidColorBrush(Color.Parse("#6E6E6E")),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(6),
            Child = grid,
        };
    }

    // ---------- 皮肤头像 ----------

    private void MakeAvatar(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var source = new Bitmap(stream);
            // 皮肤里头的区域在左上 8×8（第二层帽子在 40,8）
            var head = new CroppedBitmap(source, new PixelRect(8, 8, 8, 8));
            var rtb = new RenderTargetBitmap(new PixelSize(64, 64), new Vector(96, 96));
            using (var ctx = rtb.CreateDrawingContext())
            {
                ctx.DrawImage(head, new Rect(0, 0, 64, 64));
            }

            _avatarBitmap = rtb;
            _avatarPreview.Source = rtb;
            RenderOptions.SetBitmapInterpolationMode(_avatarPreview, BitmapInterpolationMode.None);
            _avatarStatus.Text = "已生成 64 × 64 头像，点「保存头像」写到 tools 目录。";
        }
        catch (Exception ex)
        {
            _avatarStatus.Text = "读取皮肤失败：" + ex.Message;
        }
    }

    /// <summary>上次选过的皮肤路径在配置里，打开页面直接恢复头像。</summary>
    private void AutoLoadSkin()
    {
        var saved = _cfg.Text("tools.skin_path");
        if (saved.Length > 0 && File.Exists(saved))
        {
            _avatarSkinBox.Text = saved;
            MakeAvatar(saved);
        }
    }

    /// <summary>从 <游戏根>/assets/skins 里找第一张 64 宽的 PNG 当皮肤，不用弹系统文件框。</summary>
    private void UseCachedSkin()
    {
        try
        {
            var root = Path.Combine(_cfg.GameRoot, "assets", "skins");
            if (!Directory.Exists(root))
            {
                _avatarStatus.Text = "本机还没有皮肤缓存（" + root + "）。";
                return;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    using var stream = File.OpenRead(file);
                    using var probe = new Bitmap(stream);
                    if (probe.PixelSize.Width < 64) continue;
                    _avatarSkinBox.Text = file;
                    _cfg.SetText("tools.skin_path", file);
                    MakeAvatar(file);
                    return;
                }
                catch
                {
                    // 不是图片就跳过
                }
            }

            _avatarStatus.Text = "皮肤缓存里没有可用的 PNG。";
        }
        catch (Exception ex)
        {
            _avatarStatus.Text = "读取缓存失败：" + ex.Message;
        }
    }

    private void SaveAvatar()
    {
        if (_avatarBitmap is null)
        {
            _avatarStatus.Text = "先选一个皮肤文件。";
            return;
        }

        try
        {
            var dir = Path.Combine(ModBase.DataDir, "tools");
            Directory.CreateDirectory(dir);
            var name = Path.GetFileNameWithoutExtension(_avatarSkinBox.Text ?? "avatar");
            var path = Path.Combine(dir, name + "-head.png");
            _avatarBitmap.Save(path);
            _avatarStatus.Text = "头像已保存：" + path;
            PageSetupActions.RevealFile(path);
        }
        catch (Exception ex)
        {
            _avatarStatus.Text = "保存失败：" + ex.Message;
        }
    }

    public void OnShown()
    {
    }
}
