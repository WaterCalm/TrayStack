using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TrayStack.Native;

/// <summary>
/// Win32 operations for querying, opening, emptying, and moving files into the Windows Recycle Bin.
/// </summary>
public static class RecycleBinHelper
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    private const uint SHGSI_ICON = 0x000000100;
    private const uint SHGSI_LARGEICON = 0x000000000;
    private const uint SIID_RECYCLER = 31;
    private const uint SIID_RECYCLERFULL = 32;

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

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szPath;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [DllImport("shell32.dll", SetLastError = false)]
    private static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>
    /// Silently moves the specified files/directories to the system Recycle Bin.
    /// </summary>
    public static bool MoveToRecycleBin(IEnumerable<string> paths, IntPtr ownerHwnd = default)
    {
        return DeleteItems(paths, ownerHwnd, permanent: false);
    }

    /// <summary>
    /// Deletes the specified files/directories either to the Recycle Bin (silent) or permanently (with native confirmation).
    /// </summary>
    public static bool DeleteItems(IEnumerable<string> paths, IntPtr ownerHwnd = default, bool permanent = false)
    {
        var validPaths = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        if (validPaths.Length == 0) return false;

        var fileOp = new SHFILEOPSTRUCT
        {
            hwnd = ownerHwnd,
            wFunc = FO_DELETE,
            pFrom = string.Join('\0', validPaths) + "\0\0",
            pTo = null,
            fFlags = permanent
                ? (ushort)0
                : (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI)
        };

        int result = SHFileOperation(ref fileOp);
        return result == 0 && !fileOp.fAnyOperationsAborted;
    }

    /// <summary>
    /// Returns true if the system Recycle Bin currently contains zero items.
    /// </summary>
    public static bool IsEmpty()
    {
        var info = new SHQUERYRBINFO
        {
            cbSize = Marshal.SizeOf<SHQUERYRBINFO>()
        };

        int hr = SHQueryRecycleBin(null, ref info);
        if (hr != 0) return true;
        return info.i64NumItems == 0;
    }

    /// <summary>
    /// Empties the system Recycle Bin using the native Windows confirmation dialog.
    /// </summary>
    public static void EmptyRecycleBin(IntPtr ownerHwnd = default)
    {
        _ = SHEmptyRecycleBin(ownerHwnd, null, 0);
    }

    /// <summary>
    /// Opens the Windows Recycle Bin in File Explorer.
    /// </summary>
    public static void OpenRecycleBin()
    {
        Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder")
        {
            UseShellExecute = true
        });
    }

    /// <summary>
    /// Extracts the native Windows stock icon for the Recycle Bin (empty or full).
    /// </summary>
    public static ImageSource? GetRecycleBinIcon(bool isEmpty)
    {
        var info = new SHSTOCKICONINFO
        {
            cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>()
        };

        uint siid = isEmpty ? SIID_RECYCLER : SIID_RECYCLERFULL;
        int hr = SHGetStockIconInfo(siid, SHGSI_ICON | SHGSI_LARGEICON, ref info);
        if (hr != 0 || info.hIcon == IntPtr.Zero) return null;

        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(
                info.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }
}
