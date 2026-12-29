using System;

namespace Qingyao;

/// <summary>
/// 系统原生的「保存 / 选择文件夹」对话框入口，按平台分派：
/// macOS 走 AppKit 的 NSSavePanel / NSOpenPanel（NativeDialogsMac），
/// Windows 走资源管理器样式的 IFileSaveDialog / IFileOpenDialog（NativeDialogsWindows）。
/// 两边语义一致：Available=false 表示面板本身没起来（调用方退回自绘卡片兜底），
/// Available=true 且 Path=null 表示用户点了取消。
/// </summary>
internal static class NativeDialogs
{
    /// <summary>当前平台有没有可用的原生实现。</summary>
    public static bool Supported => OperatingSystem.IsMacOS() || OperatingSystem.IsWindows();

    /// <summary>系统原生「选择文件夹」。取消返回 (true, null)。</summary>
    public static (bool Available, string? Path) PickFolder(string title, string? startDir = null)
    {
        if (OperatingSystem.IsMacOS()) return NativeDialogsMac.PickFolder(title, startDir);
        if (OperatingSystem.IsWindows()) return NativeDialogsWindows.PickFolder(title, startDir);
        return (false, null);
    }

    /// <summary>
    /// 系统原生「选择保存位置」。fileTypes 传扩展名（如 "jar"），空则不限。
    /// </summary>
    public static (bool Available, string? Path) SaveFile(string title, string fileName, string? dir, params string[] fileTypes)
    {
        if (OperatingSystem.IsMacOS()) return NativeDialogsMac.SaveFile(title, fileName, dir, fileTypes);
        if (OperatingSystem.IsWindows()) return NativeDialogsWindows.SaveFile(title, fileName, dir, fileTypes);
        return (false, null);
    }
}
