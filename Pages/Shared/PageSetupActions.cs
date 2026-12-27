using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Qingyao;

/// <summary>设置 / 工具页共用的小动作：打开目录、选文件夹、选文件。</summary>
public static class PageSetupActions
{
    public static void OpenPath(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            if (OperatingSystem.IsMacOS()) Process.Start("open", path);
            else if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer", path) { UseShellExecute = true });
            else Process.Start("xdg-open", path);
        }
        catch
        {
            // 目录打不开不算失败
        }
    }

    public static void RevealFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            if (OperatingSystem.IsMacOS()) Process.Start("open", "-R \"" + path + "\"");
            else OpenPath(Path.GetDirectoryName(path) ?? ".");
        }
        catch
        {
            // ignore
        }
    }

    public static async Task<string?> PickFolder(Control anchor, string title)
    {
        var top = TopLevel.GetTopLevel(anchor);
        if (top is null) return null;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<string?> PickFile(Control anchor, string title)
    {
        var top = TopLevel.GetTopLevel(anchor);
        if (top is null) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<string?> SaveFile(Control anchor, string title, string suggestedName, string extension)
    {
        var top = TopLevel.GetTopLevel(anchor);
        if (top is null) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
        });
        return file?.TryGetLocalPath();
    }

    public static string Human(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit >= 3 ? $"{value:0.0} {units[unit]}" : $"{value:0} {units[unit]}";
    }
}
