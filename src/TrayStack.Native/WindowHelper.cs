using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TrayStack.Native;

/// <summary>
/// Win32 helpers for configuring non-activating, Alt+Tab-hidden, topmost overlay windows.
/// </summary>
public static class WindowHelper
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    private const uint GA_ROOT = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr newLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, newLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, newLong.ToInt32()));

    /// <summary>
    /// Applies WS_EX_TOOLWINDOW and optionally WS_EX_NOACTIVATE so the window stays out of Alt+Tab and doesn't steal focus.
    /// </summary>
    public static void ConfigureDockWindowStyles(IntPtr hwnd, bool noActivate = true)
    {
        if (hwnd == IntPtr.Zero) return;

        long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW;
        if (noActivate)
        {
            exStyle |= WS_EX_NOACTIVATE;
        }
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
    }

    /// <summary>
    /// Disables the window's title-bar maximize button while preserving manual resize within Min/Max bounds.
    /// </summary>
    public static void DisableMaximizeButton(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        style &= ~WS_MAXIMIZEBOX;
        SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// Ensures the window remains in the topmost z-order without activating it.
    /// </summary>
    public static void EnsureTopmost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Atomically moves, resizes, and asserts HWND_TOPMOST without activating the window.
    /// </summary>
    public static void SetWindowBoundsDip(IntPtr hwnd, double leftDip, double topDip, double widthDip, double heightDip)
    {
        if (hwnd == IntPtr.Zero) return;
        double dpi = GetDpiScale(hwnd);
        int x = (int)Math.Round(leftDip * dpi);
        int y = (int)Math.Round(topDip * dpi);
        int w = Math.Max(1, (int)Math.Round(widthDip * dpi));
        int h = Math.Max(1, (int)Math.Round(heightDip * dpi));
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE);
    }

    /// <summary>
    /// Places targetHwnd directly below aboveHwnd in the z-order without activating it.
    /// </summary>
    public static void PlaceWindowBelow(IntPtr targetHwnd, IntPtr aboveHwnd)
    {
        if (targetHwnd == IntPtr.Zero || aboveHwnd == IntPtr.Zero || targetHwnd == aboveHwnd) return;
        SetWindowPos(targetHwnd, aboveHwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Returns the current global cursor position in physical screen pixels.
    /// </summary>
    public static (int X, int Y) GetCursorPositionPx()
    {
        return GetCursorPos(out POINT pt) ? (pt.X, pt.Y) : (0, 0);
    }

    /// <summary>
    /// Returns true if the given physical screen coordinate lies inside the window's Win32 GetWindowRect bounds.
    /// </summary>
    public static bool IsPointInWindow(IntPtr hwnd, int x, int y)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT rect)) return false;
        return x >= rect.Left && x <= rect.Right && y >= rect.Top && y <= rect.Bottom;
    }

    /// <summary>
    /// Returns the root top-level window handle under the given physical screen coordinate.
    /// </summary>
    public static IntPtr GetRootWindowAtPoint(int x, int y)
    {
        IntPtr hit = WindowFromPoint(new POINT { X = x, Y = y });
        if (hit == IntPtr.Zero) return IntPtr.Zero;
        IntPtr root = GetAncestor(hit, GA_ROOT);
        return root != IntPtr.Zero ? root : hit;
    }

    /// <summary>
    /// Returns the GetWindowRect bounds of hwnd for diagnostics.
    /// </summary>
    public static string FormatWindowRect(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT rect))
        {
            return "N/A";
        }
        return $"({rect.Left},{rect.Top},{rect.Right},{rect.Bottom})";
    }

    /// <summary>
    /// Returns true if the current foreground window is a fullscreen app or a topmost overlay
    /// (such as a screenshot tool) that the dock bar should yield to instead of forcing topmost.
    /// </summary>
    public static bool ShouldYieldToForegroundWindow(IntPtr dockHwnd)
    {
        IntPtr fgHwnd = GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero || fgHwnd == dockHwnd) return false;

        _ = GetWindowThreadProcessId(fgHwnd, out uint fgPid);
        if (fgPid == (uint)Environment.ProcessId) return false;

        var cls = new StringBuilder(128);
        if (GetClassName(fgHwnd, cls, cls.Capacity) > 0)
        {
            string className = cls.ToString();
            if (className is "Shell_TrayWnd" or "TrayNotifyWnd" or "NotifyIconOverflowWindow"
                or "TopLevelWindowForOverflowXamlIsland" or "Progman" or "WorkerW")
            {
                return false;
            }
        }

        string? procName = GetProcessName(fgPid);
        if (procName != null && (
            procName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
            procName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
            procName.Equals("SearchApp", StringComparison.OrdinalIgnoreCase) ||
            procName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (GetWindowRect(fgHwnd, out RECT fgRect))
        {
            IntPtr hMonitor = MonitorFromWindow(fgHwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (hMonitor != IntPtr.Zero && GetMonitorInfo(hMonitor, ref mi))
            {
                bool coversScreen = fgRect.Left <= mi.rcMonitor.Left + 2 &&
                                    fgRect.Top <= mi.rcMonitor.Top + 2 &&
                                    fgRect.Right >= mi.rcMonitor.Right - 2 &&
                                    fgRect.Bottom >= mi.rcMonitor.Bottom - 2;
                if (coversScreen)
                {
                    return true;
                }
            }

            long exStyle = GetWindowLongPtr(fgHwnd, GWL_EXSTYLE).ToInt64();
            if ((exStyle & WS_EX_TOPMOST) != 0 && GetWindowRect(dockHwnd, out RECT dockRect))
            {
                bool overlapsDock = fgRect.Left < dockRect.Right &&
                                    fgRect.Right > dockRect.Left &&
                                    fgRect.Top < dockRect.Bottom &&
                                    fgRect.Bottom > dockRect.Top;
                if (overlapsDock)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? GetProcessName(uint pid)
    {
        if (pid == 0) return null;
        IntPtr hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess == IntPtr.Zero) return null;

        try
        {
            var sb = new StringBuilder(260);
            uint size = (uint)sb.Capacity;
            if (QueryFullProcessImageName(hProcess, 0, sb, ref size))
            {
                return Path.GetFileNameWithoutExtension(sb.ToString());
            }
            return null;
        }
        finally
        {
            CloseHandle(hProcess);
        }
    }

    /// <summary>
    /// Returns the DPI scale factor (e.g., 1.0, 1.25, 1.5) for the given window handle.
    /// </summary>
    public static double GetDpiScale(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return 1.0;
        uint dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    /// <summary>
    /// Registers a Win32 EVENT_SYSTEM_FOREGROUND hook and returns a disposable handle that unhooks it.
    /// </summary>
    public static IDisposable RegisterForegroundHook(Action onForegroundChanged)
    {
        return new ForegroundEventHook(onForegroundChanged);
    }

    /// <summary>
    /// When true, WH_MOUSE_LL immediately passes through all mouse events without any Win32 queries.
    /// </summary>
    public static volatile bool IsShellMenuOpen;

    /// <summary>
    /// Registers a temporary WH_MOUSE_LL hook that reports global left/right mouse-down coordinates,
    /// GetCursorPos coordinates, and the hit root HWND.
    /// </summary>
    public static IDisposable RegisterGlobalMouseDownHook(Action<int, int, int, int, IntPtr> onMouseDown)
    {
        return new GlobalMouseDownHook(onMouseDown);
    }

    private sealed class GlobalMouseDownHook : IDisposable
    {
        private readonly LowLevelMouseProc _proc;
        private readonly Action<int, int, int, int, IntPtr> _callback;
        private IntPtr _hook;

        public GlobalMouseDownHook(Action<int, int, int, int, IntPtr> callback)
        {
            _callback = callback;
            _proc = HookCallback;
            using Process curProcess = Process.GetCurrentProcess();
            using ProcessModule? curModule = curProcess.MainModule;
            IntPtr hMod = curModule != null ? GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;
            _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, hMod, 0);
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (IsShellMenuOpen)
            {
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            }

            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN)
                {
                    var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    var (curX, curY) = GetCursorPositionPx();
                    IntPtr hitRoot = GetRootWindowAtPoint(curX, curY);
                    _callback(info.pt.X, info.pt.Y, curX, curY, hitRoot);
                }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }
    }

    private sealed class ForegroundEventHook : IDisposable
    {
        private readonly WinEventDelegate _delegate;
        private IntPtr _hook;

        public ForegroundEventHook(Action callback)
        {
            _delegate = (_, _, _, _, _, _, _) => callback();
            _hook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND,
                EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _delegate,
                0,
                0,
                WINEVENT_OUTOFCONTEXT);
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWinEvent(_hook);
                _hook = IntPtr.Zero;
            }
        }
    }
}
