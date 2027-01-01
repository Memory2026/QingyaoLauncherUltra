using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Qingyao;

/// <summary>
/// 工具 · 大厅：这一版没有在线房间服务，先把「本机有没有开服 / 这个地址通不通」做成能用的检测。
/// </summary>
public sealed class PageToolsHall : UserControl, IRefreshablePage
{
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly TextBlock _status = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _address = new() { PlaceholderText = ModLang.T("box.server.addr") };
    private bool _scanning;

    public PageToolsHall()
    {
        ToolTip.SetTip(_address, "example.com 或 127.0.0.1:25565");
        Content = Build();
        _ = ScanLocalAsync();
    }

    private Control Build()
    {
        var testButton = UiKit.Button("测试连通", async () => await TestAsync(_address.Text ?? ""), primary: true);
        testButton.VerticalAlignment = VerticalAlignment.Center;
        var card = UiKit.Card("联机大厅",
            UiKit.Note("在线房间服务还没接入。这里能先用的是：检测本机 25565 上的服务端、以及测一个地址通不通。"),
            new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8,
                Children =
                {
                    _address,
                    Placed(testButton, 1),
                },
            },
            _status);
        var localCard = new Border { Classes = { "card" }, Padding = new Thickness(16, 14, 16, 15) };
        localCard.Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "本机服务端", Classes = { "h2" } },
                _list,
            },
        };

        return UiKit.Page(card, localCard);
    }

    private static Control Placed(Control child, int column)
    {
        Grid.SetColumn(child, column);
        return child;
    }

    private async Task ScanLocalAsync()
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            await ScanLocalCoreAsync();
        }
        finally
        {
            _scanning = false;
        }
    }

    private async Task ScanLocalCoreAsync()
    {
        _list.Children.Clear();
        _status.Text = "正在看本机有没有开服…";
        var found = new List<int>();
        foreach (var port in new[] { 25565, 25566, 25567, 19132 })
        {
            if (await IsOpenAsync("127.0.0.1", port, 600)) found.Add(port);
        }

        if (found.Count == 0)
        {
            _list.Children.Add(UiKit.Note("本机常用端口（25565 / 25566 / 25567 / 19132）都没有服务在监听。"));
            _status.Text = "本机没有检测到正在运行的服务端。";
            return;
        }

        foreach (var port in found)
        {
            _list.Children.Add(UiKit.Row($"{port}", $"有服务在监听 127.0.0.1:{port}（Java 版默认端口 25565，基岩版 19132）"));
        }

        _status.Text = $"检测到 {found.Count} 个端口在监听。";
    }

    private async Task TestAsync(string address)
    {
        address = address.Trim();
        if (address.Length == 0)
        {
            _status.Text = "先填一个地址。";
            return;
        }

        var host = address;
        var port = 25565;
        var colon = address.LastIndexOf(':');
        if (colon > 0 && int.TryParse(address[(colon + 1)..], out var parsed))
        {
            host = address[..colon];
            port = parsed;
        }

        _status.Text = $"正在连 {host}:{port}…";
        var ok = await IsOpenAsync(host, port, 2500);
        _status.Text = ok
            ? $"{host}:{port} 可以连上（TCP 握手成功）。"
            : $"{host}:{port} 连不上：端口没开、被防火墙挡住，或者地址写错了。";
    }

    private static async Task<bool> IsOpenAsync(string host, int port, int timeoutMs)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(host, port);
            var done = await Task.WhenAny(task, Task.Delay(timeoutMs));
            return done == task && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public void OnShown() => _ = ScanLocalAsync();
}
