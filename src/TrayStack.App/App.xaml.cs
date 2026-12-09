using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TrayStack.Core.Models;
using TrayStack.Core.Services;
using TrayStack.Native;

namespace TrayStack.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\TrayStack_SingleInstance_Mutex";
    private const string ShowSettingsEventName = @"Local\TrayStack_ShowSettings_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showSettingsEvent;
    private volatile bool _isExiting;

    private ConfigService? _configService;
    private AppConfig? _config;
    private DockBarWindow? _dockBarWindow;
    private TrayIconService? _trayIconService;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShowSettingsEventName, out EventWaitHandle? showSettingsEvent))
                {
                    using (showSettingsEvent)
                    {
                        showSettingsEvent.Set();
                    }
                }
            }
            catch
            {
                // Ignore if existing event handle cannot be opened.
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        StartShowSettingsListener();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        base.OnStartup(e);

        _configService = new ConfigService();
        _config = _configService.Load();
        var folderStackService = new FolderStackService();

        _trayIconService = new TrayIconService(ShowOrActivateSettings, () => Shutdown());
        _dockBarWindow = new DockBarWindow(_configService, folderStackService, _config, ShowOrActivateSettings);
        _dockBarWindow.Show();
    }

    private void StartShowSettingsListener()
    {
        var listenerThread = new Thread(() =>
        {
            while (!_isExiting && _showSettingsEvent != null)
            {
                try
                {
                    if (!_showSettingsEvent.WaitOne()) break;
                    if (_isExiting) break;
                    Dispatcher.BeginInvoke(ShowOrActivateSettings);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    // Ignore transient wait errors.
                }
            }
        })
        {
            IsBackground = true,
            Name = "TrayStack_ShowSettingsListener"
        };
        listenerThread.Start();
    }

    private void ShowOrActivateSettings()
    {
        if (_config == null || _configService == null || _dockBarWindow == null) return;

        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
        }
        else
        {
            _settingsWindow = new SettingsWindow(_config, _configService, _dockBarWindow);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        IntPtr hwnd = new WindowInteropHelper(_settingsWindow).Handle;
        if (hwnd != IntPtr.Zero)
        {
            WindowHelper.SetForegroundWindow(hwnd);
        }

        _settingsWindow.Topmost = true;
        _settingsWindow.Topmost = false;
        _settingsWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;

        if (_showSettingsEvent != null)
        {
            try
            {
                _showSettingsEvent.Set();
            }
            catch
            {
                // Ignore if already disposed.
            }
            _showSettingsEvent.Dispose();
            _showSettingsEvent = null;
        }

        _trayIconService?.Dispose();
        _trayIconService = null;

        if (_singleInstanceMutex != null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if mutex was not owned.
            }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteCrashLog("DispatcherUnhandledException", e.Exception);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            WriteCrashLog("AppDomain.UnhandledException", ex);
        }
        else
        {
            WriteCrashLog("AppDomain.UnhandledException", new Exception(e.ExceptionObject?.ToString() ?? "Unknown error"));
        }
    }

    private static void WriteCrashLog(string source, Exception ex)
    {
        try
        {
            string logPath = Path.Combine(AppContext.BaseDirectory, "crash.log");
            string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{source}]\n{ex}\n{new string('-', 60)}\n";
            File.AppendAllText(logPath, entry);
        }
        catch
        {
            // Never throw from the crash logger.
        }
    }
}
