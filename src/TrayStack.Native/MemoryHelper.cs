using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TrayStack.Native;

/// <summary>
/// Reclaims idle managed and unmanaged memory back to the operating system.
/// </summary>
public static class MemoryHelper
{
    private static CancellationTokenSource? _pendingTrimCts;
    private static readonly object SyncRoot = new();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize);

    /// <summary>
    /// Schedules a lightweight GC + working-set trim 1 second after a popup or settings window closes.
    /// </summary>
    public static void ScheduleTrim()
    {
        CancellationTokenSource cts;
        lock (SyncRoot)
        {
            _pendingTrimCts?.Cancel();
            _pendingTrimCts?.Dispose();
            cts = new CancellationTokenSource();
            _pendingTrimCts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1000, cts.Token).ConfigureAwait(false);
                if (cts.Token.IsCancellationRequested) return;

                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
                using Process proc = Process.GetCurrentProcess();
                SetProcessWorkingSetSize(proc.Handle, new IntPtr(-1), new IntPtr(-1));
            }
            catch (OperationCanceledException)
            {
                // Cancelled by a newer trim request.
            }
            catch
            {
                // Ignore working-set trim errors.
            }
        });
    }

    /// <summary>
    /// Immediately performs a lightweight GC + working-set trim.
    /// </summary>
    public static void TrimNow()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            using Process proc = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(proc.Handle, new IntPtr(-1), new IntPtr(-1));
        }
        catch
        {
            // Ignore working-set trim errors.
        }
    }
}
