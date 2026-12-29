using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;

namespace Qingyao;

/// <summary>
/// macOS 原生保存 / 选文件夹面板（NSSavePanel / NSOpenPanel）。
/// 为什么不用 Avalonia 的 StorageProvider：它在 macOS 后端把面板作为 sheet 挂到它自己记的
/// NSWindow 上，而我们的主窗在 Avalonia.Native 下拿不到有效的 NSWindow 句柄，结果面板
/// 根本不绘制、调用立刻返回空（表现就是主窗整片灰掉）。
/// 这里直接走 libobjc 的 objc_msgSend 调 AppKit，并且先 Activate app —— 原生面板由 AppKit
/// 自己的模态循环绘制，所以即使 Avalonia 的 UI 线程被 runModal 占住也能正常显示。
/// </summary>
[SupportedOSPlatform("macos")]
internal static class NativeDialogsMac
{
    private const string LibObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(LibObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(LibObjC)] private static extern IntPtr sel_registerName(string name);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSend(IntPtr self, IntPtr sel);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSendPtr(IntPtr self, IntPtr sel, IntPtr arg);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSendBool(IntPtr self, IntPtr sel, [MarshalAs(UnmanagedType.I1)] bool arg);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSendPtrBool(IntPtr self, IntPtr sel, IntPtr a1, [MarshalAs(UnmanagedType.I1)] bool a2);

    private static IntPtr Cls(string name) => objc_getClass(name);

    // 排查原生面板的返回值/回调时，设置环境变量 QY_NATIVE_LOG=1 启动即可，
    // 默认不落任何日志文件
    private static readonly bool LogOn = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("QY_NATIVE_LOG"));

    private static void Log(string msg)
    {
        if (!LogOn) return;
        try { File.AppendAllText("/tmp/qy-native.log", DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + "\n"); }
        catch { /* 记不上就算 */ }
    }

    private static IntPtr Sel(string name) => sel_registerName(name);

    private static IntPtr NSString(string? s)
    {
        if (s is null) return IntPtr.Zero;
        var bytes = Encoding.UTF8.GetBytes(s + "\0");
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            return MsgSendPtr(Cls("NSString"), Sel("stringWithUTF8String:"), handle.AddrOfPinnedObject());
        }
        finally
        {
            handle.Free();
        }
    }

    private static IntPtr NSArrayOf(params string[] items)
    {
        if (items.Length == 0) return IntPtr.Zero;
        var arr = MsgSend(Cls("NSMutableArray"), Sel("array"));
        foreach (var item in items)
        {
            var s = NSString(item);
            MsgSendPtr(arr, Sel("addObject:"), s);
        }
        return arr;
    }

    private static IntPtr NSFileUrl(string path)
    {
        if (string.IsNullOrEmpty(path)) return IntPtr.Zero;
        return MsgSendPtrBool(Cls("NSURL"), Sel("fileURLWithPath:isDirectory:"), NSString(path), true);
    }

    private static string? StringOf(IntPtr nsString)
    {
        if (nsString == IntPtr.Zero) return null;
        var utf8 = MsgSend(nsString, Sel("UTF8String"));
        return utf8 == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(utf8);
    }

    private static string? PathOfUrl(IntPtr url)
    {
        if (url == IntPtr.Zero) return null;
        // fileURLs 才继续要 path，网络位置直接丢掉
        var isFile = (long)MsgSend(url, Sel("isFileURL"));
        if (isFile == 0) return null;
        return StringOf(MsgSend(url, Sel("path")));
    }

    /// <summary>把本进程拉到前台，否则面板会弹在别的 Space / 被别的 app 盖住。</summary>
    private static void ActivateApp()
    {
        var app = MsgSend(Cls("NSApplication"), Sel("sharedApplication"));
        if (app == IntPtr.Zero) return;
        MsgSendBool(app, Sel("activateIgnoringOtherApps:"), true);

        // macOS 14 起「后台 app 主动激活」会被系统压掉。如果这时直接进模态，
        // 用户点「存储」的第一下只是把 app 拉到前台，面板反而把这下当成点在外面 → 返回取消。
        // 所以这里等它真成为前台（最多 ~0.8s），再开面板。
        for (var i = 0; i < 40; i++)
        {
            if ((long)MsgSend(app, Sel("isActive")) != 0) return;
            Thread.Sleep(20);
        }
    }

    /// <summary>系统原生「选择文件夹」。取消返回 (true, null)。</summary>
    public static (bool Available, string? Path) PickFolder(string title, string? startDir = null)
    {
        try
        {
            ActivateApp();
            var panel = MsgSend(Cls("NSOpenPanel"), Sel("openPanel"));
            if (panel == IntPtr.Zero) return (false, null);

            MsgSendBool(panel, Sel("setCanChooseFiles:"), false);
            MsgSendBool(panel, Sel("setCanChooseDirectories:"), true);
            MsgSendBool(panel, Sel("setAllowsMultipleSelection:"), false);
            MsgSendBool(panel, Sel("setResolvesAliases:"), true);
            MsgSendBool(panel, Sel("setCanCreateDirectories:"), true);
            MsgSendPtr(panel, Sel("setTitle:"), NSString(title));
            MsgSendPtr(panel, Sel("setPrompt:"), NSString("选择"));
            if (Directory.Exists(startDir)) MsgSendPtr(panel, Sel("setDirectoryURL:"), NSFileUrl(startDir!));

            Log("openPanel runModal start");
            var modal = (long)MsgSend(panel, Sel("runModal"));
            Log("openPanel runModal=" + modal);
            if (modal != 1) return (true, null);

            var url = MsgSend(panel, Sel("URL"));
            var picked = PathOfUrl(url);
            Log("openPanel url path=" + (picked ?? "(null)"));
            return (true, string.IsNullOrEmpty(picked) ? null : picked);
        }
        catch (Exception ex)
        {
            Log("openPanel failed: " + ex.Message);
            return (false, null);
        }
    }

    /// <summary>
    /// 系统原生「选择保存位置」。返回完整文件路径；取消返回 (true, null)。
    /// fileTypes 传扩展名（如 "jar"），空则不限。
    /// </summary>
    public static (bool Available, string? Path) SaveFile(string title, string fileName, string? dir, params string[] fileTypes)
    {
        try
        {
            ActivateApp();
            var panel = MsgSend(Cls("NSSavePanel"), Sel("savePanel"));
            if (panel == IntPtr.Zero) return (false, null);

            MsgSendPtr(panel, Sel("setNameFieldStringValue:"), NSString(fileName));
            // 面板自带的几个文案：中文系统上原生就是中文，这里再显式设一遍，
            // 免得 app 没声明本地化时整块跳英文（跟 PCL 里那个「未本地化残留」一样）
            MsgSendPtr(panel, Sel("setTitle:"), NSString(title));
            MsgSendPtr(panel, Sel("setNameFieldLabel:"), NSString("存储为:"));
            MsgSendPtr(panel, Sel("setPrompt:"), NSString("保存"));
            MsgSendBool(panel, Sel("setCanCreateDirectories:"), true);
            MsgSendBool(panel, Sel("setExtensionHidden:"), false);
            MsgSendBool(panel, Sel("setShowsTagField:"), true);   // 图里那个「标签」
            if (Directory.Exists(dir)) MsgSendPtr(panel, Sel("setDirectoryURL:"), NSFileUrl(dir!));

            if (fileTypes.Length > 0)
                MsgSendPtr(panel, Sel("setAllowedFileTypes:"), NSArrayOf(fileTypes));

            Log("savePanel runModal start name=" + fileName);
            var modal = (long)MsgSend(panel, Sel("runModal"));
            Log("savePanel runModal=" + modal);
            if (modal != 1) return (true, null);   // 用户取消：面板本身是好的

            var url = MsgSend(panel, Sel("URL"));
            var path = PathOfUrl(url);
            Log("savePanel url path=" + (path ?? "(null)"));
            if (string.IsNullOrEmpty(path)) return (true, null);

            // 用户没写扩展名时补上第一个类型
            if (fileTypes.Length > 0 && !path!.EndsWith("." + fileTypes[0], StringComparison.OrdinalIgnoreCase)
                && !File.Exists(path) && Path.GetExtension(path).Length == 0)
            {
                path += "." + fileTypes[0];
            }
            return (true, path);
        }
        catch (Exception ex)
        {
            Log("savePanel failed: " + ex.Message);
            return (false, null);
        }
    }
}
