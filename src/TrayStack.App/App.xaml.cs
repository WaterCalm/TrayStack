using System.IO;
using System.Windows;
using System.Windows.Threading;
using TrayStack.Core.Models;
using TrayStack.Core.Services;

namespace TrayStack.App;

public partial class App : System.Windows.Application
{
    private ConfigService? _configService;
    private AppConfig? _config;
    private DockBarWindow? _dockBarWindow;
    private TrayIconService? _trayIconService;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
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

    private void ShowOrActivateSettings()
    {
        if (_config == null || _configService == null || _dockBarWindow == null) return;

        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_config, _configService, _dockBarWindow);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayIconService?.Dispose();
        _trayIconService = null;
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
