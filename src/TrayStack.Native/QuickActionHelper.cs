using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace TrayStack.Native;

/// <summary>
/// Executes built-in lightweight system actions and custom commands/scripts.
/// </summary>
public static class QuickActionHelper
{
    private const byte VK_LWIN = 0x5B;
    private const byte VK_VOLUME_MUTE = 0xAD;
    private const byte VK_V = 0x56;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public static void LockScreen()
    {
        try
        {
            LockWorkStation();
        }
        catch
        {
            // Ignore lock errors.
        }
    }

    public static void ToggleMute()
    {
        try
        {
            keybd_event(VK_VOLUME_MUTE, 0, 0, UIntPtr.Zero);
            keybd_event(VK_VOLUME_MUTE, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
        catch
        {
            // Ignore key injection errors.
        }
    }

    public static void OpenClipboardHistory()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(80).ConfigureAwait(false);
                keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
                keybd_event(VK_V, 0, 0, UIntPtr.Zero);
                keybd_event(VK_V, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
            catch
            {
                // Ignore key injection errors.
            }
        });
    }

    public static void ToggleDesktop()
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType != null)
            {
                dynamic? shell = Activator.CreateInstance(shellType);
                shell?.ToggleDesktop();
            }
        }
        catch
        {
            // Ignore COM errors.
        }
    }

    public static void RunCustomCommand(string command, bool silent)
    {
        if (string.IsNullOrWhiteSpace(command)) return;

        string trimmed = command.Trim();
        try
        {
            if (File.Exists(trimmed))
            {
                string ext = Path.GetExtension(trimmed).ToLowerInvariant();
                if (ext == ".ps1")
                {
                    Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{trimmed}\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = silent,
                        WindowStyle = silent ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
                    });
                    return;
                }

                Process.Start(new ProcessStartInfo(trimmed)
                {
                    UseShellExecute = !silent,
                    CreateNoWindow = silent,
                    WindowStyle = silent ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
                });
                return;
            }

            Process.Start(new ProcessStartInfo("cmd.exe", $"/c {trimmed}")
            {
                UseShellExecute = false,
                CreateNoWindow = silent,
                WindowStyle = silent ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
            });
        }
        catch
        {
            // Prevent crash on invalid commands or missing files.
        }
    }
}
