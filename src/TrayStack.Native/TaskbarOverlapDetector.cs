using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace TrayStack.Native;

/// <summary>
/// Non-intrusive UI Automation detector that monitors the primary Windows taskbar
/// and reports the rightmost physical pixel X coordinate of taskbar app buttons.
/// </summary>
public sealed class TaskbarOverlapDetector : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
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

    private readonly TimeSpan _pollInterval;
    private readonly PropertyCondition _buttonCondition = new(AutomationElement.ControlTypeProperty, ControlType.Button);
    private readonly CacheRequest _cacheRequest = CreateButtonCacheRequest();

    private System.Threading.Timer? _timer;
    private int _isPolling;
    private bool _disposed;

    private IntPtr _cachedTaskbarHwnd;
    private AutomationElement? _cachedTaskbarElement;

    public event Action<double>? MaxIconRightUpdated;

    public TaskbarOverlapDetector(int pollIntervalMs = 1000)
    {
        _pollInterval = TimeSpan.FromMilliseconds(Math.Clamp(pollIntervalMs, 250, 5000));
    }

    private static CacheRequest CreateButtonCacheRequest()
    {
        var request = new CacheRequest
        {
            TreeScope = TreeScope.Element,
            AutomationElementMode = AutomationElementMode.None
        };
        request.Add(AutomationElement.BoundingRectangleProperty);
        request.Add(AutomationElement.AutomationIdProperty);
        request.Add(AutomationElement.ClassNameProperty);
        request.Add(AutomationElement.IsOffscreenProperty);
        return request;
    }

    public bool IsRunning => _timer != null && !_disposed;

    public void Start()
    {
        if (_disposed || _timer != null) return;
        _timer = new System.Threading.Timer(OnTimerTick, null, TimeSpan.FromMilliseconds(150), _pollInterval);
    }

    public void Stop()
    {
        var timer = Interlocked.Exchange(ref _timer, null);
        timer?.Dispose();
        _cachedTaskbarHwnd = IntPtr.Zero;
        _cachedTaskbarElement = null;
    }

    private void OnTimerTick(object? state)
    {
        if (_disposed || _timer == null) return;
        if (Interlocked.CompareExchange(ref _isPolling, 1, 0) != 0) return;

        try
        {
            double maxRightPx = ProbeMaxTaskbarIconRightPx();
            if (!_disposed && _timer != null)
            {
                MaxIconRightUpdated?.Invoke(maxRightPx);
            }
        }
        catch
        {
            // Never crash background polling thread.
        }
        finally
        {
            Interlocked.Exchange(ref _isPolling, 0);
        }
    }

    private double ProbeMaxTaskbarIconRightPx()
    {
        try
        {
            IntPtr taskbarHwnd = FindWindow("Shell_TrayWnd", null);
            if (taskbarHwnd == IntPtr.Zero || !GetWindowRect(taskbarHwnd, out RECT taskbarRect))
            {
                _cachedTaskbarHwnd = IntPtr.Zero;
                _cachedTaskbarElement = null;
                return 0;
            }

            int trayLeftPx = taskbarRect.Right;
            IntPtr trayHwnd = FindWindowEx(taskbarHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
            if (trayHwnd != IntPtr.Zero && GetWindowRect(trayHwnd, out RECT trayRect) && trayRect.Left > taskbarRect.Left)
            {
                trayLeftPx = trayRect.Left;
            }

            if (_cachedTaskbarElement == null || _cachedTaskbarHwnd != taskbarHwnd)
            {
                _cachedTaskbarHwnd = taskbarHwnd;
                _cachedTaskbarElement = AutomationElement.FromHandle(taskbarHwnd);
            }

            if (_cachedTaskbarElement == null)
            {
                return 0;
            }

            AutomationElementCollection buttons;
            using (_cacheRequest.Activate())
            {
                buttons = _cachedTaskbarElement.FindAll(TreeScope.Descendants, _buttonCondition);
            }

            double primaryMaxRight = 0;
            double fallbackMaxRight = 0;
            int taskbarHeight = Math.Max(1, taskbarRect.Bottom - taskbarRect.Top);

            for (int i = 0; i < buttons.Count; i++)
            {
                AutomationElement btn = buttons[i];
                try
                {
                    var cached = btn.Cached;
                    if (cached.IsOffscreen) continue;

                    Rect rect = cached.BoundingRectangle;
                    if (rect.IsEmpty || double.IsInfinity(rect.Right) || double.IsNaN(rect.Right)) continue;
                    if (rect.Width <= 4 || rect.Height <= 4 || rect.Right <= 0) continue;
                    if (rect.Left < taskbarRect.Left - 2 || rect.Right > trayLeftPx + 2) continue;

                    string automationId = cached.AutomationId ?? string.Empty;
                    string className = cached.ClassName ?? string.Empty;

                    bool isPrimaryMatch =
                        automationId.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase) ||
                        className.Contains("TaskListButton", StringComparison.OrdinalIgnoreCase) ||
                        className.Contains("Taskbar.TaskListLabeledButtonAutomationPeer", StringComparison.OrdinalIgnoreCase) ||
                        className.Contains("MSTaskList", StringComparison.OrdinalIgnoreCase);

                    if (isPrimaryMatch)
                    {
                        if (rect.Right > primaryMaxRight)
                        {
                            primaryMaxRight = rect.Right;
                        }
                    }
                    else
                    {
                        bool isReasonableButton =
                            rect.Width >= 18 && rect.Width <= 320 &&
                            rect.Height >= 18 && rect.Height <= taskbarHeight + 4 &&
                            rect.Top >= taskbarRect.Top - 4 &&
                            rect.Bottom <= taskbarRect.Bottom + 4;

                        if (isReasonableButton && rect.Right > fallbackMaxRight)
                        {
                            fallbackMaxRight = rect.Right;
                        }
                    }
                }
                catch (ElementNotAvailableException)
                {
                    // Button disappeared mid-enumeration; skip cleanly.
                }
                catch (COMException)
                {
                    // Transient UIA COM error on individual element.
                }
            }

            return primaryMaxRight > 0 ? primaryMaxRight : fallbackMaxRight;
        }
        catch (ElementNotAvailableException)
        {
            _cachedTaskbarHwnd = IntPtr.Zero;
            _cachedTaskbarElement = null;
            return 0;
        }
        catch (COMException)
        {
            _cachedTaskbarHwnd = IntPtr.Zero;
            _cachedTaskbarElement = null;
            return 0;
        }
        catch
        {
            return 0;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
