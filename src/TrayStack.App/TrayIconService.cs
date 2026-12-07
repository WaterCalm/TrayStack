using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace TrayStack.App;

/// <summary>
/// Manages the persistent Windows system tray icon and its context menu.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;

    public TrayIconService(Action onSettingsRequested, Action onExitRequested)
    {
        _menu = new ContextMenuStrip();

        var settingsItem = new ToolStripMenuItem("设置");
        settingsItem.Click += (_, _) => onSettingsRequested();

        var openConfigDirItem = new ToolStripMenuItem("打开配置文件目录");
        openConfigDirItem.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", AppContext.BaseDirectory)
                {
                    UseShellExecute = true
                });
            }
            catch
            {
                // Ignore explorer launch errors.
            }
        };

        var aboutItem = new ToolStripMenuItem("关于");
        aboutItem.Click += (_, _) =>
        {
            Version? version = Assembly.GetExecutingAssembly().GetName().Version;
            string versionText = version != null ? $"{version.Major}.{version.Minor}.{version.Build}" : "1.0.0";
            MessageBox.Show(
                $"TrayStack v{versionText}\n轻量级 Windows 11 任务栏堆栈与智能回收站工具。",
                "关于 TrayStack",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        };

        var exitItem = new ToolStripMenuItem("退出程序");
        exitItem.Click += (_, _) => onExitRequested();

        _menu.Items.Add(settingsItem);
        _menu.Items.Add(openConfigDirItem);
        _menu.Items.Add(aboutItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        Icon? appIcon = LoadAppIcon();

        _notifyIcon = new NotifyIcon
        {
            Icon = appIcon ?? SystemIcons.Application,
            Text = "TrayStack",
            ContextMenuStrip = _menu,
            Visible = true
        };
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/app.ico"));
            if (streamInfo != null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream);
            }
        }
        catch
        {
            // Fallback below.
        }

        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath))
        {
            try
            {
                return Icon.ExtractAssociatedIcon(exePath);
            }
            catch
            {
                // Fallback to system icon.
            }
        }

        return null;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}
