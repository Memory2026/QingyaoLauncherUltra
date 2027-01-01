using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 设置 · Java：列出本机探测到的 JDK，可切换「自动选择」或指定某一项，也能手动添加路径。
/// 选中的路径写进 config.json 的 java.executable_path（空 = 自动按版本要求挑）。
/// </summary>
public sealed class PageSetupJava : UserControl, IRefreshablePage
{
    private readonly ModConfig _cfg = ModServices.Shared.Config;
    private readonly StackPanel _list = new() { Spacing = 6 };
    private readonly TextBlock _status = new() { Classes = { "dim" } };
    private readonly TextBox _addBox = new() { PlaceholderText = ModLang.T("java.addLabel") };
    private IReadOnlyList<JavaRuntime> _runtimes = Array.Empty<JavaRuntime>();
    private bool _loading;

    public PageSetupJava()
    {
        Content = Build();
        _ = ReloadAsync();
    }

    private Control Build()
    {
        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        var browse = UiKit.Button(ModLang.T("java.browse"), async () =>
        {
            var path = await PageSetupActions.PickFile(this, ModLang.T("java.pickTitle"));
            if (!string.IsNullOrWhiteSpace(path)) _addBox.Text = path;
        });
        var add = UiKit.Button(ModLang.T("java.add"), () => AddManual(_addBox.Text ?? ""), primary: true);
        ToolTip.SetTip(_addBox, ModLang.T("java.addHint"));
        browse.VerticalAlignment = VerticalAlignment.Center;
        add.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(browse, 1);
        Grid.SetColumn(add, 2);
        addRow.Children.Add(_addBox);
        addRow.Children.Add(browse);
        addRow.Children.Add(add);

        var card = new Border { Classes = { "card" }, Padding = new Thickness(16, 14, 16, 15) };
        card.Child = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = ModLang.T("java.title"), Classes = { "h2" } },
                addRow,
                _list,
                _status,
                UiKit.Buttons(
                    UiKit.Button(ModLang.T("java.redetect"), () => _ = ReloadAsync()),
                    UiKit.Button(ModLang.T("java.openDir"), () =>
                    {
                        if (OperatingSystem.IsMacOS()) PageSetupActions.OpenPath("/Library/Java/JavaVirtualMachines");
                        else PageSetupActions.OpenPath(Environment.GetEnvironmentVariable("JAVA_HOME") ?? ".");
                    })),
            },
        };

        var presets = new StackPanel { Spacing = 6 };
        foreach (var preset in ModJavaPresets.All) presets.Children.Add(PresetRow(preset));

        var presetCard = new Border { Classes = { "card" }, Padding = new Thickness(16, 14, 16, 15) };
        presetCard.Child = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = ModLang.T("java.preset.title"), Classes = { "h2" } },
                UiKit.Note(ModLang.T("java.preset.note")),
                presets,
            },
        };

        var help = UiKit.Card(ModLang.T("java.help.title"),
            UiKit.Note(ModLang.T("java.help.auto")),
            UiKit.Note(ModLang.T("java.help.multi")),
            UiKit.Note(ModLang.T("java.help.verify")));

        return UiKit.Page(card, presetCard, help);
    }

    private async Task ReloadAsync()
    {
        _loading = true;
        _status.Text = ModLang.T("java.detecting");
        var manual = ManualPaths();
        var configured = _cfg.JavaPath;
        _runtimes = await Task.Run(() => ModJava.Detect(_cfg.GameRoot, null));
        _loading = false;

        _list.Children.Clear();
        _list.Children.Add(JavaRow(null, ModLang.T("java.auto"), ModLang.T("java.autoSub"), configured.Length == 0));

        foreach (var runtime in _runtimes)
            _list.Children.Add(JavaRow(runtime.ExePath, $"Java {runtime.Major}", runtime.ExePath,
                string.Equals(configured, runtime.ExePath, StringComparison.OrdinalIgnoreCase), runtime.Source));

        foreach (var path in manual)
        {
            if (_runtimes.Any(r => string.Equals(r.ExePath, path, StringComparison.OrdinalIgnoreCase))) continue;
            var probe = await Task.Run(() => ModJava.Probe(path, ModLang.T("java.manual")));
            var label = probe is null ? ModLang.T("java.cannotRun") : $"Java {probe.Major} · {ModLang.T("java.manual")}";
            _list.Children.Add(JavaRow(path, label, path,
                string.Equals(configured, path, StringComparison.OrdinalIgnoreCase)));
        }

        _status.Text = ModLang.F("java.count", _runtimes.Count.ToString(), Describe(configured));
    }

    private Control JavaRow(string? path, string title, string subtitle, bool selected, string? source = null)
    {
        var badge = new Border
        {
            Background = UiKit.Res("QaSurface2Brush", "#F5F5F5"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant(),
                FontSize = 10,
                Foreground = UiKit.Res("QaMutedBrush", "#6B7280"),
            },
        };

        var check = new Border
        {
            Width = 15,
            Height = 15,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(selected ? 4.5 : 1.2),
            BorderBrush = UiKit.Res(selected ? "QaAccentBrush" : "QaLineStrongBrush", "#D2D2D2"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var texts = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold },
                        badge,
                        new TextBlock
                        {
                            Text = source ?? "", FontSize = 10.5,
                            Foreground = UiKit.Res("QaMutedBrush", "#6B7280"),
                            VerticalAlignment = VerticalAlignment.Center,
                            IsVisible = source is { Length: > 0 },
                        },
                    },
                },
                new TextBlock
                {
                    Text = subtitle, Classes = { "dim" },
                    TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") , Margin = new Thickness(2, 0, 2, 0) };
        Grid.SetColumn(texts, 1);
        texts.Margin = new Thickness(10, 0, 0, 0);
        row.Children.Add(check);
        row.Children.Add(texts);

        var border = new Border
        {
            Background = selected ? UiKit.Res("QaSurface2Brush", "#F5F5F5") : Brushes.Transparent,
            BorderBrush = UiKit.Res("QaLineBrush", "#E6E6E6"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 8, 11, 8),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Child = row,
        };

        border.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;
            _cfg.JavaPath = path ?? "";
            _cfg.Save();
            _status.Text = ModLang.F("java.switched", Describe(path ?? ""));
            _ = ReloadAsync();
        };
        return border;
    }

    private Control PresetRow(JavaPreset preset)
    {
        var state = new TextBlock { Classes = { "dim" }, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        Control? action = null;

        void Refresh()
        {
            var exe = ModJavaPresets.Installed(_cfg, preset.Feature);
            state.Text = exe is null
                ? ModLang.T("java.preset.missing")
                : ModLang.F("java.preset.ready", exe);
            if (action is ContentControl cc)
                cc.Content = exe is null ? ModLang.T("java.preset.install") : ModLang.T("java.preset.reinstall");
        }

        action = UiKit.Button(ModLang.T("java.preset.install"), () => _ = SafeInstallAsync(preset, state, Refresh));
        Refresh();

        var texts = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = preset.Title, FontSize = 13.5, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = ModLang.T(preset.NoteKey), Classes = { "dim" } },
                state,
            },
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        row.Children.Add(texts);
        Grid.SetColumn(action, 1);
        action.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(action);
        return row;
    }

    private async Task SafeInstallAsync(JavaPreset preset, TextBlock state, Action onDone)
    {
        try
        {
            await InstallPresetAsync(preset, state, onDone);
        }
        catch (Exception ex)
        {
            state.Text = ModLang.F("java.preset.failed", ex.Message);
        }
    }

    private async Task InstallPresetAsync(JavaPreset preset, TextBlock state, Action onDone)
    {
        state.Text = ModLang.F("java.preset.downloading", preset.Title);
        var result = await ModJavaPresets.InstallAsync(_cfg, preset, text =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => state.Text = text));
        state.Text = result.Message;
        onDone();
        if (result.Ok)
        {
            _status.Text = result.Message;
            await ReloadAsync();
        }
    }

    private void AddManual(string path)
    {
        path = path.Trim();
        if (path.Length == 0)
        {
            _status.Text = ModLang.T("java.needPath");
            return;
        }

        if (!File.Exists(path))
        {
            _status.Text = ModLang.T("java.noFile");
            return;
        }

        var probe = ModJava.Probe(path, ModLang.T("java.manual"));
        if (probe is null)
        {
            _status.Text = ModLang.T("java.noRun");
            return;
        }

        var paths = ManualPaths().ToList();
        if (!paths.Contains(path, StringComparer.OrdinalIgnoreCase)) paths.Add(path);
        var arr = new System.Text.Json.Nodes.JsonArray();
        foreach (var item in paths) arr.Add(item);
        if (_cfg.Root["java"] is not System.Text.Json.Nodes.JsonObject javaNode)
        {
            javaNode = new System.Text.Json.Nodes.JsonObject();
            _cfg.Root["java"] = javaNode;
        }

        javaNode["extra_paths"] = arr;
        _cfg.Save();
        _addBox.Text = "";
        _status.Text = ModLang.F("java.added", probe.Major.ToString(), path);
        _ = ReloadAsync();
    }

    private IEnumerable<string> ManualPaths()
    {
        if (_cfg.Root["java"]?["extra_paths"] is not System.Text.Json.Nodes.JsonArray arr) yield break;
        foreach (var node in arr)
        {
            var text = node?.ToString() ?? "";
            if (text.Length > 0) yield return text;
        }
    }

    private string Describe(string path) => path.Length == 0
        ? ModLang.T("java.auto")
        : _runtimes.FirstOrDefault(r => string.Equals(r.ExePath, path, StringComparison.OrdinalIgnoreCase)) is { } hit
            ? $"Java {hit.Major}（{hit.ExePath}）"
            : path;

    public void OnShown()
    {
        if (!_loading) _ = ReloadAsync();
    }
}
