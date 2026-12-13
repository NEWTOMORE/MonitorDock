using System.Runtime.InteropServices;
using MonitorDock.Core.Native;

namespace MonitorDock.Core.Services;

/// <summary>
/// Reads and switches display resolution/refresh rates and triggers monitor DPMS sleep.
/// </summary>
public sealed class DisplayModeService
{
    public sealed record DisplayModeSnapshot(int Width, int Height, int CurrentHz, List<int> AvailableHz);

    public DisplayModeSnapshot GetCurrentMode(string? deviceName)
    {
        var current = CreateDevMode();
        if (!User32Native.EnumDisplaySettings(string.IsNullOrWhiteSpace(deviceName) ? null : deviceName, User32Native.ENUM_CURRENT_SETTINGS, ref current))
        {
            return new DisplayModeSnapshot(0, 0, 0, []);
        }

        var rates = new SortedSet<int>();
        var probe = CreateDevMode();
        for (int i = 0; User32Native.EnumDisplaySettings(string.IsNullOrWhiteSpace(deviceName) ? null : deviceName, i, ref probe); i++)
        {
            if (probe.dmPelsWidth == current.dmPelsWidth &&
                probe.dmPelsHeight == current.dmPelsHeight &&
                probe.dmBitsPerPel == current.dmBitsPerPel &&
                probe.dmDisplayFrequency > 1)
            {
                rates.Add((int)probe.dmDisplayFrequency);
            }
        }

        return new DisplayModeSnapshot(
            (int)current.dmPelsWidth,
            (int)current.dmPelsHeight,
            (int)current.dmDisplayFrequency,
            rates.ToList());
    }

    public (bool Success, string Message) SetRefreshRate(string? deviceName, int targetHz)
    {
        string? dev = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;
        var dm = CreateDevMode();
        if (!User32Native.EnumDisplaySettings(dev, User32Native.ENUM_CURRENT_SETTINGS, ref dm))
        {
            return (false, "Could not query current display settings.");
        }

        var snapshot = GetCurrentMode(deviceName);
        if (!snapshot.AvailableHz.Contains(targetHz))
        {
            return (false, $"Refresh rate {targetHz}Hz is not supported at {snapshot.Width}x{snapshot.Height}. Supported: {string.Join(", ", snapshot.AvailableHz)}Hz.");
        }

        if (dm.dmDisplayFrequency == targetHz)
        {
            return (true, $"Refresh rate is already {targetHz}Hz.");
        }

        dm.dmFields = User32Native.DM_DISPLAYFREQUENCY;
        dm.dmDisplayFrequency = (uint)targetHz;

        int res = User32Native.ChangeDisplaySettingsEx(dev, ref dm, IntPtr.Zero, User32Native.CDS_UPDATEREGISTRY, IntPtr.Zero);
        if (res == User32Native.DISP_CHANGE_SUCCESSFUL)
        {
            return (true, $"Refresh rate changed to {targetHz}Hz.");
        }

        return (false, $"ChangeDisplaySettingsEx failed with code {res}.");
    }

    /// <summary>
    /// Puts connected monitors to low-power sleep after a brief delay so input release doesn't immediately wake them.
    /// </summary>
    public async Task SleepDisplaysAsync(int delayMs = 250)
    {
        if (delayMs > 0)
        {
            await Task.Delay(delayMs).ConfigureAwait(false);
        }

        User32Native.PostMessage(
            User32Native.HWND_BROADCAST,
            User32Native.WM_SYSCOMMAND,
            User32Native.SC_MONITORPOWER,
            new IntPtr(User32Native.MONITOR_OFF));
    }

    private static User32Native.DEVMODE CreateDevMode()
    {
        return new User32Native.DEVMODE
        {
            dmSize = (ushort)Marshal.SizeOf<User32Native.DEVMODE>()
        };
    }
}
