using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace TrayStack.Native;

/// <summary>
/// Displays the native Windows Explorer shell context menu (IContextMenu / IContextMenu2 / IContextMenu3)
/// for files, folders, and directory backgrounds, including native Paste(P) support.
/// </summary>
public static class ShellContextMenuHelper
{
    private const uint CMF_NORMAL = 0x00000000;
    private const uint CMF_EXPLORE = 0x00000004;
    private const uint CMF_CANRENAME = 0x00000010;

    private const uint TPM_LEFTALIGN = 0x0000;
    private const uint TPM_TOPALIGN = 0x0000;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;

    private const uint MF_BYPOSITION = 0x00000400;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint MF_STRING = 0x00000000;
    private const uint MF_ENABLED = 0x00000000;
    private const uint MF_GRAYED = 0x00000001;
    private const uint MF_DISABLED = 0x00000002;

    private const uint CMD_PASTE = 0x7FFF;

    private const uint FO_MOVE = 0x0001;
    private const uint FO_COPY = 0x0002;
    private const ushort FOF_ALLOWUNDO = 0x0040;

    private const uint GCS_VERBW = 0x00000004;
    private const uint CMIC_MASK_UNICODE = 0x00004000;
    private const uint CMIC_MASK_PTINVOKE = 0x20000000;
    private const int SW_SHOWNORMAL = 1;

    private const int WM_DRAWITEM = 0x002B;
    private const int WM_MEASUREITEM = 0x002C;
    private const int WM_INITMENUPOPUP = 0x0117;
    private const int WM_MENUCHAR = 0x0120;

    private static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");
    private static readonly Guid IID_IContextMenu = new("000214E4-0000-0000-C000-000000000046");

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        [MarshalAs(UnmanagedType.LPStr)]
        public string? lpParameters;
        [MarshalAs(UnmanagedType.LPStr)]
        public string? lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.LPStr)]
        public string? lpTitle;
        public IntPtr lpVerbW;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpParametersW;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpDirectoryW;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpTitleW;
        public POINT ptInvoke;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214E6-0000-0000-C000-000000000046")]
    private interface IShellFolder
    {
        [PreserveSig]
        int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName, out uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);

        [PreserveSig]
        int EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);

        [PreserveSig]
        int BindToObject(IntPtr pidl, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellFolder ppv);

        [PreserveSig]
        int BindToStorage(IntPtr pidl, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);

        [PreserveSig]
        int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);

        [PreserveSig]
        int CreateViewObject(IntPtr hwndOwner, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);

        [PreserveSig]
        int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);

        [PreserveSig]
        int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, IntPtr rgfReserved, out IntPtr ppv);

        [PreserveSig]
        int GetDisplayNameOf(IntPtr pidl, uint uFlags, out IntPtr pName);

        [PreserveSig]
        int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszName, uint uFlags, out IntPtr ppidlOut);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214E4-0000-0000-C000-000000000046")]
    private interface IContextMenu
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);

        [PreserveSig]
        int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);

        [PreserveSig]
        int GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, uint cchMax);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F4-0000-0000-C000-000000000046")]
    private interface IContextMenu2
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);

        [PreserveSig]
        int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);

        [PreserveSig]
        int GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, uint cchMax);

        [PreserveSig]
        int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
    private interface IContextMenu3
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);

        [PreserveSig]
        int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);

        [PreserveSig]
        int GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, uint cchMax);

        [PreserveSig]
        int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);

        [PreserveSig]
        int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellFolder ppv, out IntPtr ppidlLast);

    [DllImport("shell32.dll")]
    private static extern int SHGetDesktopFolder(out IShellFolder ppshf);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InsertMenu(IntPtr hMenu, uint uPosition, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    /// <summary>
    /// Shows the native Windows Explorer context menu for a file or folder item.
    /// Returns true if a command was invoked.
    /// </summary>
    public static bool ShowItemContextMenu(
        IntPtr ownerHwnd,
        string itemPath,
        int screenX,
        int screenY,
        Func<string, string?>? renamePrompt = null)
    {
        if (ownerHwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(itemPath)) return false;

        IntPtr pidl = IntPtr.Zero;
        IShellFolder? parentFolder = null;
        IntPtr pContextMenu = IntPtr.Zero;

        try
        {
            int hr = SHParseDisplayName(itemPath, IntPtr.Zero, out pidl, 0, out _);
            if (hr != 0 || pidl == IntPtr.Zero) return false;

            hr = SHBindToParent(pidl, IID_IShellFolder, out parentFolder, out IntPtr childPidl);
            if (hr != 0 || parentFolder == null || childPidl == IntPtr.Zero) return false;

            hr = parentFolder.GetUIObjectOf(ownerHwnd, 1, [childPidl], IID_IContextMenu, IntPtr.Zero, out pContextMenu);
            if (hr != 0 || pContextMenu == IntPtr.Zero) return false;

            string? workDir = Path.GetDirectoryName(itemPath);
            uint flags = CMF_NORMAL | CMF_EXPLORE | CMF_CANRENAME;

            return TrackAndInvokeContextMenu(
                ownerHwnd,
                pContextMenu,
                flags,
                screenX,
                screenY,
                workDir,
                itemPath,
                isBackgroundMenu: false,
                renamePrompt);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pContextMenu != IntPtr.Zero) Marshal.Release(pContextMenu);
            if (parentFolder != null) Marshal.ReleaseComObject(parentFolder);
            if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        }
    }

    /// <summary>
    /// Shows the native Windows Explorer background context menu for a directory with Paste(P) support.
    /// Returns true if a command was invoked.
    /// </summary>
    public static bool ShowBackgroundContextMenu(
        IntPtr ownerHwnd,
        string folderPath,
        int screenX,
        int screenY)
    {
        if (ownerHwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return false;
        }

        IntPtr pidl = IntPtr.Zero;
        IShellFolder? desktopFolder = null;
        IShellFolder? targetFolder = null;
        IntPtr pContextMenu = IntPtr.Zero;

        try
        {
            int hr = SHParseDisplayName(folderPath, IntPtr.Zero, out pidl, 0, out _);
            if (hr != 0 || pidl == IntPtr.Zero) return false;

            hr = SHGetDesktopFolder(out desktopFolder);
            if (hr != 0 || desktopFolder == null) return false;

            hr = desktopFolder.BindToObject(pidl, IntPtr.Zero, IID_IShellFolder, out targetFolder);
            if (hr != 0 || targetFolder == null) return false;

            hr = targetFolder.CreateViewObject(ownerHwnd, IID_IContextMenu, out pContextMenu);
            if (hr != 0 || pContextMenu == IntPtr.Zero) return false;

            uint flags = CMF_NORMAL | CMF_EXPLORE;

            return TrackAndInvokeContextMenu(
                ownerHwnd,
                pContextMenu,
                flags,
                screenX,
                screenY,
                folderPath,
                itemPath: null,
                isBackgroundMenu: true,
                renamePrompt: null);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pContextMenu != IntPtr.Zero) Marshal.Release(pContextMenu);
            if (targetFolder != null) Marshal.ReleaseComObject(targetFolder);
            if (desktopFolder != null) Marshal.ReleaseComObject(desktopFolder);
            if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        }
    }

    private static bool TrackAndInvokeContextMenu(
        IntPtr ownerHwnd,
        IntPtr pContextMenu,
        uint queryFlags,
        int screenX,
        int screenY,
        string? workingDir,
        string? itemPath,
        bool isBackgroundMenu,
        Func<string, string?>? renamePrompt)
    {
        object comObj = Marshal.GetObjectForIUnknown(pContextMenu);
        if (comObj is not IContextMenu ctxMenu) return false;

        IContextMenu2? ctx2 = comObj as IContextMenu2;
        IContextMenu3? ctx3 = comObj as IContextMenu3;

        IntPtr hMenu = CreatePopupMenu();
        if (hMenu == IntPtr.Zero) return false;

        HwndSource? hwndSource = HwndSource.FromHwnd(ownerHwnd);
        HwndSourceHook? hook = null;

        try
        {
            int hr = ctxMenu.QueryContextMenu(hMenu, 0, 1, 0x7000, queryFlags);
            if (hr < 0) return false;

            if (isBackgroundMenu)
            {
                bool hasFiles = false;
                try
                {
                    hasFiles = Clipboard.ContainsFileDropList();
                }
                catch
                {
                    hasFiles = false;
                }

                uint pasteFlags = MF_BYPOSITION | MF_STRING | (hasFiles ? MF_ENABLED : (MF_GRAYED | MF_DISABLED));
                InsertMenu(hMenu, 0, pasteFlags, new UIntPtr(CMD_PASTE), "粘贴(&P)");
                InsertMenu(hMenu, 1, MF_BYPOSITION | MF_SEPARATOR, UIntPtr.Zero, null);
            }

            hook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg == WM_MENUCHAR && ctx3 != null)
                {
                    if (ctx3.HandleMenuMsg2((uint)msg, wParam, lParam, out IntPtr result) == 0)
                    {
                        handled = true;
                        return result;
                    }
                }
                else if (msg is WM_INITMENUPOPUP or WM_DRAWITEM or WM_MEASUREITEM)
                {
                    if (ctx3 != null)
                    {
                        ctx3.HandleMenuMsg2((uint)msg, wParam, lParam, out _);
                        handled = true;
                    }
                    else if (ctx2 != null)
                    {
                        ctx2.HandleMenuMsg((uint)msg, wParam, lParam);
                        handled = true;
                    }
                }
                return IntPtr.Zero;
            };

            hwndSource?.AddHook(hook);
            WindowHelper.SetForegroundWindow(ownerHwnd);

            uint cmd = TrackPopupMenuEx(
                hMenu,
                TPM_RETURNCMD | TPM_LEFTALIGN | TPM_TOPALIGN | TPM_RIGHTBUTTON,
                screenX,
                screenY,
                ownerHwnd,
                IntPtr.Zero);

            if (cmd == 0) return false;

            if (isBackgroundMenu && cmd == CMD_PASTE && !string.IsNullOrEmpty(workingDir))
            {
                return ExecuteClipboardPaste(ownerHwnd, workingDir);
            }

            if (!string.IsNullOrEmpty(itemPath) && renamePrompt != null)
            {
                var verbBuilder = new StringBuilder(128);
                if (ctxMenu.GetCommandString(new IntPtr(cmd - 1), GCS_VERBW, IntPtr.Zero, verbBuilder, (uint)verbBuilder.Capacity) == 0)
                {
                    if (string.Equals(verbBuilder.ToString(), "rename", StringComparison.OrdinalIgnoreCase))
                    {
                        TryPerformRename(itemPath, renamePrompt);
                        return true;
                    }
                }
            }

            var invoke = new CMINVOKECOMMANDINFOEX
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE,
                hwnd = ownerHwnd,
                lpVerb = new IntPtr(cmd - 1),
                lpVerbW = new IntPtr(cmd - 1),
                lpDirectory = workingDir,
                lpDirectoryW = workingDir,
                nShow = SW_SHOWNORMAL,
                ptInvoke = new POINT { X = screenX, Y = screenY }
            };

            ctxMenu.InvokeCommand(ref invoke);
            return true;
        }
        finally
        {
            if (hook != null)
            {
                hwndSource?.RemoveHook(hook);
            }
            DestroyMenu(hMenu);
            Marshal.ReleaseComObject(comObj);
        }
    }

    public static bool ExecuteClipboardPaste(IntPtr ownerHwnd, string targetFolder)
    {
        try
        {
            if (!Clipboard.ContainsFileDropList() || !Directory.Exists(targetFolder))
            {
                return false;
            }

            StringCollection fileList = Clipboard.GetFileDropList();
            if (fileList.Count == 0) return false;

            var sourcePaths = new List<string>(fileList.Count);
            foreach (string? path in fileList)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    sourcePaths.Add(path);
                }
            }
            if (sourcePaths.Count == 0) return false;

            bool isMove = false;
            IDataObject? dataObj = Clipboard.GetDataObject();
            if (dataObj?.GetData("Preferred DropEffect") is MemoryStream ms)
            {
                byte[] bytes = ms.ToArray();
                if (bytes.Length >= 4)
                {
                    int effect = BitConverter.ToInt32(bytes, 0);
                    isMove = (effect & 2) != 0; // DROPEFFECT_MOVE = 2
                }
            }

            var fileOp = new SHFILEOPSTRUCT
            {
                hwnd = ownerHwnd,
                wFunc = isMove ? FO_MOVE : FO_COPY,
                pFrom = string.Join('\0', sourcePaths) + "\0\0",
                pTo = targetFolder.TrimEnd(Path.DirectorySeparatorChar) + "\0\0",
                fFlags = FOF_ALLOWUNDO
            };

            int result = SHFileOperation(ref fileOp);
            if (isMove && result == 0 && !fileOp.fAnyOperationsAborted)
            {
                try
                {
                    Clipboard.Clear();
                }
                catch
                {
                    // Ignore clipboard clear errors.
                }
            }

            return result == 0 && !fileOp.fAnyOperationsAborted;
        }
        catch
        {
            return false;
        }
    }

    private static void TryPerformRename(string itemPath, Func<string, string?> renamePrompt)
    {
        string? newName = renamePrompt(itemPath);
        if (string.IsNullOrWhiteSpace(newName)) return;

        string? parentDir = Path.GetDirectoryName(itemPath);
        if (string.IsNullOrEmpty(parentDir)) return;

        string destPath = Path.Combine(parentDir, newName.Trim());
        if (string.Equals(itemPath, destPath, StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            if (File.Exists(itemPath))
            {
                File.Move(itemPath, destPath);
            }
            else if (Directory.Exists(itemPath))
            {
                Directory.Move(itemPath, destPath);
            }
        }
        catch
        {
            // Ignore rename errors (e.g., invalid characters, name collision, or locked file).
        }
    }
}
