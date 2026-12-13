using System.Runtime.InteropServices;

namespace MonitorDock.Helpers;

/// <summary>
/// Compacts managed heap and empties the process working set when idle.
/// </summary>
public static class MemoryTrimmer
{
    private static readonly object LockObj = new();
    private static CancellationTokenSource? _trimCts;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(
        IntPtr hProcess,
        nint dwMinimumWorkingSetSize,
        nint dwMaximumWorkingSetSize);

    public static void TrimNow()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

            IntPtr proc = GetCurrentProcess();
            if (!EmptyWorkingSet(proc))
            {
                SetProcessWorkingSetSize(proc, -1, -1);
            }
        }
        catch
        {
            // Best-effort memory trim; never disrupt UI.
        }
    }

    public static void ScheduleTrim(int delayMs = 1500)
    {
        CancellationToken token;
        lock (LockObj)
        {
            _trimCts?.Cancel();
            _trimCts?.Dispose();
            _trimCts = new CancellationTokenSource();
            token = _trimCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    TrimNow();
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer trim request.
            }
        }, token);
    }
}
