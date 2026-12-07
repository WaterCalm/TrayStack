using System.Runtime.InteropServices;

namespace TrayStack.Native;

/// <summary>
/// Locates the Windows 11 primary taskbar (Shell_TrayWnd) and system tray (TrayNotifyWnd)
/// to compute DPI-aware anchor coordinates.
/// </summary>
public static class TaskbarHelper
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    /// <summary>
    /// Computes the WPF DIP (Left, Top) position for the dock bar window anchored to the left
    /// of the primary taskbar's system tray, with the bottom aligned to the taskbar bottom.
    /// </summary>
    /// <param name="dockHwnd">Window handle of the dock bar (used for DPI scale).</param>
    /// <param name="windowWidthDip">Current width of the dock bar in DIPs.</param>
    /// <param name="windowHeightDip">Total height of the dock bar in DIPs (e.g., 96).</param>
    /// <param name="horizontalOffsetDip">User-configured horizontal offset in DIPs.</param>
    /// <param name="fallbackWorkAreaWidthDip">Fallback screen width in DIPs if taskbar is not found.</param>
    /// <param name="fallbackScreenHeightDip">Fallback screen height in DIPs if taskbar is not found.</param>
    public static (double Left, double Top) GetDockAnchorPosition(
        IntPtr dockHwnd,
        double windowWidthDip,
        double windowHeightDip,
        double horizontalOffsetDip,
        double fallbackWorkAreaWidthDip,
        double fallbackScreenHeightDip)
    {
        const double defaultTrayGapDip = 8.0;
        double dpiScale = WindowHelper.GetDpiScale(dockHwnd);

        IntPtr taskbarHwnd = FindWindow("Shell_TrayWnd", null);
        if (taskbarHwnd != IntPtr.Zero && GetWindowRect(taskbarHwnd, out RECT taskbarRect))
        {
            double taskbarBottomDip = taskbarRect.Bottom / dpiScale;
            double taskbarRightDip = taskbarRect.Right / dpiScale;

            IntPtr trayHwnd = FindWindowEx(taskbarHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
            double anchorRightDip;
            if (trayHwnd != IntPtr.Zero && GetWindowRect(trayHwnd, out RECT trayRect) && trayRect.Left > 0)
            {
                anchorRightDip = (trayRect.Left / dpiScale) - defaultTrayGapDip;
            }
            else
            {
                anchorRightDip = taskbarRightDip - 240.0;
            }

            double left = anchorRightDip - windowWidthDip + horizontalOffsetDip;
            double top = taskbarBottomDip - windowHeightDip;
            return (left, top);
        }

        double fallbackLeft = fallbackWorkAreaWidthDip - windowWidthDip - 240.0 + horizontalOffsetDip;
        double fallbackTop = fallbackScreenHeightDip - windowHeightDip;
        return (fallbackLeft, fallbackTop);
    }
}
