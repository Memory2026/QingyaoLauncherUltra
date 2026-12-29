using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace Qingyao;

/// <summary>
/// Windows 原生的「另存为 / 选择文件夹」对话框。
/// 走的是 Vista 之后的 IFileSaveDialog / IFileOpenDialog —— 就是资源管理器里那个
/// 「另存为」窗口（左侧快速访问、地址栏、覆盖确认都是系统的），不是 Win32 时代的旧式对话框。
/// 和 macOS 那边保持同一套同步语义：调用线程被挡住，对话框在自己的 STA 线程上跑模态循环。
/// </summary>
[SupportedOSPlatform("windows")]
internal static class NativeDialogsWindows
{
    private const int S_OK = 0;
    private const int ErrorCancelled = unchecked((int)0x800704C7);

    private const uint FosOverwritePrompt = 0x00000002;
    private const uint FosPickFolders = 0x00000020;
    private const uint FosForceFileSystem = 0x00000040;
    private const uint FosPathMustExist = 0x00000800;

    private const uint SigdnFileSysPath = 0x80058000;

    private const uint CoInitApartmentThreaded = 0x2;

    private static readonly Guid ShellItemGuid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    // ───────────── COM 接口 ─────────────

    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr parent);

        void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(IntPtr pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder(IShellItem psi);
        void SetFolder(IShellItem psi);
        void GetFolder(out IShellItem ppsi);
        void GetCurrentSelection(out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult(out IShellItem ppsi);
        void AddPlace(IShellItem psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr pFilter);
        void GetResults(out IntPtr ppenum);
        void GetSelectedItems(out IntPtr ppsai);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("dc1c5a9c-e88a-4dde-a5a1-60f82a20aef7")]
    private class FileOpenDialogRcw { }

    [ComImport, Guid("c0b4e2f3-ba21-4773-8dba-335ec946eb8b")]
    private class FileSaveDialogRcw { }

    [StructLayout(LayoutKind.Sequential)]
    private struct FilterSpec
    {
        public IntPtr Name;
        public IntPtr Pattern;
    }

    /// <summary>FILTERSPEC 数组（把托管字符串钉在非托管内存里，Show 结束后统一释放）。</summary>
    private sealed class FilterSpecArray : IDisposable
    {
        private readonly IntPtr _buffer;
        private readonly List<IntPtr> _strings = new();
        private readonly int _size;

        public int Count { get; }

        public IntPtr Pointer => _buffer;

        public FilterSpecArray(string[] types)
        {
            Count = types.Length;
            _size = Marshal.SizeOf<FilterSpec>();
            _buffer = Marshal.AllocHGlobal(_size * Count);
            for (var i = 0; i < Count; i++)
            {
                var ext = types[i].TrimStart('.').ToLowerInvariant();
                var name = Marshal.StringToCoTaskMemUni($"{ext.ToUpperInvariant()} 文件 (*.{ext})");
                var pattern = Marshal.StringToCoTaskMemUni($"*.{ext}");
                _strings.Add(name);
                _strings.Add(pattern);
                Marshal.StructureToPtr(new FilterSpec { Name = name, Pattern = pattern }, _buffer + i * _size, false);
            }
        }

        public void Dispose()
        {
            Marshal.FreeHGlobal(_buffer);
            foreach (var s in _strings) Marshal.FreeCoTaskMem(s);
            _strings.Clear();
        }
    }

    // ───────────── 端点 ─────────────

    /// <summary>系统原生「选择文件夹」。取消返回 (true, null)。</summary>
    public static (bool Available, string? Path) PickFolder(string title, string? startDir = null)
    {
        return RunSta(() =>
        {
            var dialog = (IFileDialog)new FileOpenDialogRcw();

            dialog.GetOptions(out var options);
            dialog.SetOptions(options | FosPickFolders | FosForceFileSystem | FosPathMustExist);

            if (!string.IsNullOrWhiteSpace(title)) dialog.SetTitle(title);
            dialog.SetOkButtonLabel("选择");
            SetStartFolder(dialog, startDir);

            var hr = dialog.Show(OwnerWindow());
            if (hr == ErrorCancelled) return (true, (string?)null);
            if (hr != S_OK) return (false, (string?)null);

            return (true, ResultPath(dialog));
        });
    }

    /// <summary>
    /// 系统原生「选择保存位置」。返回完整文件路径；取消返回 (true, null)。
    /// fileTypes 传扩展名（如 "jar"），空则不限。
    /// </summary>
    public static (bool Available, string? Path) SaveFile(string title, string fileName, string? dir, params string[] fileTypes)
    {
        return RunSta(() =>
        {
            var dialog = (IFileDialog)new FileSaveDialogRcw();

            dialog.GetOptions(out var options);
            dialog.SetOptions(options | FosForceFileSystem | FosOverwritePrompt | FosPathMustExist);

            if (!string.IsNullOrWhiteSpace(title)) dialog.SetTitle(title);
            dialog.SetFileNameLabel("存储为:");
            dialog.SetOkButtonLabel("保存");
            if (!string.IsNullOrWhiteSpace(fileName)) dialog.SetFileName(fileName);
            SetStartFolder(dialog, dir);

            FilterSpecArray? specs = null;
            try
            {
                if (fileTypes.Length > 0)
                {
                    specs = new FilterSpecArray(fileTypes);
                    dialog.SetFileTypes((uint)specs.Count, specs.Pointer);
                    dialog.SetFileTypeIndex(1);
                    dialog.SetDefaultExtension(fileTypes[0].TrimStart('.'));
                }

                var hr = dialog.Show(OwnerWindow());
                if (hr == ErrorCancelled) return (true, (string?)null);
                if (hr != S_OK) return (false, (string?)null);

                var path = ResultPath(dialog);
                if (path is null) return (true, (string?)null);

                // 用户没写扩展名时补上第一个类型（系统一般会自己补，这里兜个底）
                if (fileTypes.Length > 0)
                {
                    var ext = "." + fileTypes[0].TrimStart('.');
                    if (!path.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && Path.GetExtension(path).Length == 0)
                        path += ext;
                }
                return (true, path);
            }
            finally
            {
                specs?.Dispose();
            }
        });
    }

    // ───────────── 内部 ─────────────

    /// <summary>把对话框放进一个独立的 STA 线程跑模态循环，调用线程等它结束。</summary>
    private static (bool Available, string? Path) RunSta(Func<(bool Available, string? Path)> body)
    {
        var result = (Available: false, Path: (string?)null);
        Exception? error = null;

        var thread = new Thread(() =>
        {
            var hrInit = CoInitializeEx(IntPtr.Zero, CoInitApartmentThreaded);
            try
            {
                result = body();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                // S_OK / S_FALSE 都是初始化成功，必须成对 CoUninitialize
                if (hrInit >= 0) CoUninitialize();
            }
        })
        {
            IsBackground = true,
            Name = "Qingyao-NativeDialog",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        return error is null ? result : (false, null);
    }

    /// <summary>
    /// 父窗口：只有当前前台窗口属于本进程时才拿它当 owner，
    /// 否则交给系统（免得把对话框挂到别的 app 的窗口上）。
    /// </summary>
    private static IntPtr OwnerWindow()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return IntPtr.Zero;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)Environment.ProcessId ? hwnd : IntPtr.Zero;
    }

    private static void SetStartFolder(IFileDialog dialog, string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        try
        {
            var iid = ShellItemGuid;
            SHCreateItemFromParsingName(dir!, IntPtr.Zero, ref iid, out var item);
            if (item is null) return;
            dialog.SetFolder(item);
            Marshal.ReleaseComObject(item);
        }
        catch
        {
            // 起始目录设不上就算了，让对话框用上次的位置
        }
    }

    private static string? ResultPath(IFileDialog dialog)
    {
        dialog.GetResult(out var item);
        if (item is null) return null;
        try
        {
            item.GetDisplayName(SigdnFileSysPath, out var path);
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }
}
