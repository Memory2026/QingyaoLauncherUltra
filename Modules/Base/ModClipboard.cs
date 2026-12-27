using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;

namespace Qingyao;

/// <summary>
/// 剪贴板读写：界面内有 TopLevel 时走 Avalonia 的 IClipboard（macOS 就是 NSPasteboard），
/// 命令行/后台线程没有 TopLevel 时退回系统命令（pbpaste / pbcopy、clip / powershell）。
/// 写完一律回读一次校验，剪贴板偶尔被别的程序占着，失败了重试几次。
/// </summary>
public static class ModClipboard
{
    public static async Task<bool> SetTextAsync(TopLevel? top, string text, int tries = 3)
    {
        if (string.IsNullOrEmpty(text)) return false;

        for (var i = 0; i < tries; i++)
        {
            try
            {
                if (top?.Clipboard is { } clipboard)
                {
                    await Dispatcher.UIThread.InvokeAsync(async () => await clipboard.SetTextAsync(text));
                    var back = await Dispatcher.UIThread.InvokeAsync(async () => await clipboard.TryGetTextAsync());
                    if (string.Equals(back, text, StringComparison.Ordinal)) return true;
                }
                else
                {
                    if (!await SetByShellAsync(text)) return false;
                    if (string.Equals(await ReadByShellAsync(), text, StringComparison.Ordinal)) return true;
                }
            }
            catch
            {
                // 剪贴板被占用/没有权限：等一下再试
            }

            await Task.Delay(120);
        }

        return false;
    }

    public static Task<string?> ReadTextAsync(TopLevel? top)
    {
        if (top?.Clipboard is { } clipboard)
            return Dispatcher.UIThread.InvokeAsync(async () => await clipboard.TryGetTextAsync());

        return ReadByShellAsync();
    }

    private static async Task<bool> SetByShellAsync(string text)
    {
        var (file, args) = OperatingSystem.IsMacOS()
            ? ("pbcopy", Array.Empty<string>())
            : OperatingSystem.IsWindows()
                ? ("clip", Array.Empty<string>())
                : ("xclip", new[] { "-selection", "clipboard" });

        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi);
        if (proc is null) return false;
        await proc.StandardInput.WriteAsync(text);
        proc.StandardInput.Close();
        await proc.WaitForExitAsync();
        return proc.ExitCode == 0;
    }

    private static async Task<string?> ReadByShellAsync()
    {
        var (file, args) = OperatingSystem.IsMacOS()
            ? ("pbpaste", Array.Empty<string>())
            : OperatingSystem.IsWindows()
                ? ("powershell", new[] { "-NoProfile", "-Command", "Get-Clipboard -Raw" })
                : ("xclip", new[] { "-selection", "clipboard", "-o" });

        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            var text = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return text.Trim();
        }
        catch
        {
            return null;
        }
    }
}
