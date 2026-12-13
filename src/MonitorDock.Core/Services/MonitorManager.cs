using System.Runtime.InteropServices;
using System.Text;
using MonitorDock.Core.Models;
using MonitorDock.Core.Native;

namespace MonitorDock.Core.Services;

/// <summary>
/// Discovers physical monitors via Win32 + DisplayConfig + DDC/CI and serializes all VCP I2C operations safely.
/// </summary>
public sealed class MonitorManager : IDisposable
{
    public const int SafeSingleChannelMinGain = 50;

    /// <summary>
    /// Prevents monitor blackout by allowing at most 2 of (R, G, B) to be 0 at once
    /// and keeping the remaining single active channel at >= SafeSingleChannelMinGain (50).
    /// </summary>
    public static (int Red, int Green, int Blue, bool Adjusted, string? Reason) EnforceSafeRgbGain(
        int red,
        int green,
        int blue,
        byte? changedVcpCode = null,
        int max = 100)
    {
        int effectiveMax = max > 0 ? max : 100;
        int safeFloor = Math.Min(SafeSingleChannelMinGain, effectiveMax);

        int r = Math.Clamp(red, 0, effectiveMax);
        int g = Math.Clamp(green, 0, effectiveMax);
        int b = Math.Clamp(blue, 0, effectiveMax);

        int zeroCount = (r == 0 ? 1 : 0) + (g == 0 ? 1 : 0) + (b == 0 ? 1 : 0);
        if (zeroCount < 2)
        {
            return (r, g, b, false, null);
        }

        if (zeroCount == 3)
        {
            switch (changedVcpCode)
            {
                case 0x18:
                    g = safeFloor;
                    return (r, g, b, true, $"RGB guard: kept Green at {safeFloor} (max 2 channels can be 0).");
                case 0x1A:
                    b = safeFloor;
                    return (r, g, b, true, $"RGB guard: kept Blue at {safeFloor} (max 2 channels can be 0).");
                default:
                    r = safeFloor;
                    return (r, g, b, true, $"RGB guard: kept Red at {safeFloor} (max 2 channels can be 0).");
            }
        }

        // zeroCount == 2: ensure the single remaining non-zero channel stays >= safeFloor
        if (r > 0 && r < safeFloor)
        {
            r = safeFloor;
            return (r, g, b, true, $"RGB guard: raised Red to {safeFloor} while G/B are 0.");
        }
        if (g > 0 && g < safeFloor)
        {
            g = safeFloor;
            return (r, g, b, true, $"RGB guard: raised Green to {safeFloor} while R/B are 0.");
        }
        if (b > 0 && b < safeFloor)
        {
            b = safeFloor;
            return (r, g, b, true, $"RGB guard: raised Blue to {safeFloor} while R/G are 0.");
        }

        return (r, g, b, false, null);
    }

    private readonly DisplayModeService _displayModeService;
    private readonly SemaphoreSlim _ddcGate = new(1, 1);
    private readonly List<Dxva2Native.PHYSICAL_MONITOR[]> _handleBatches = [];
    private List<MonitorInfo> _monitors = [];
    private bool _disposed;

    public MonitorManager(DisplayModeService displayModeService)
    {
        _displayModeService = displayModeService;
    }

    public IReadOnlyList<MonitorInfo> Monitors => _monitors;

    public async Task<IReadOnlyList<MonitorInfo>> RefreshMonitorsAsync(CancellationToken cancellationToken = default)
    {
        await _ddcGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ReleaseHandlesInternal();
            var discovered = new List<MonitorInfo>();
            var identities = DisplayConfigNative.GetActiveDisplayIdentities();
            int index = 0;

            var hMonitors = new List<(IntPtr Handle, string DeviceName, bool IsPrimary)>();
            User32Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref User32Native.RECT _, IntPtr _) =>
            {
                var info = new User32Native.MONITORINFOEX
                {
                    cbSize = (uint)Marshal.SizeOf<User32Native.MONITORINFOEX>()
                };
                string devName = User32Native.GetMonitorInfo(hMon, ref info) ? info.szDevice : string.Empty;
                bool isPrimary = (info.dwFlags & 1) != 0;
                hMonitors.Add((hMon, devName, isPrimary));
                return true;
            }, IntPtr.Zero);

            foreach (var (hMon, devName, isPrimary) in hMonitors)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!Dxva2Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) || count == 0)
                {
                    continue;
                }

                var physicals = new Dxva2Native.PHYSICAL_MONITOR[count];
                if (!Dxva2Native.GetPhysicalMonitorsFromHMONITOR(hMon, count, physicals))
                {
                    continue;
                }

                _handleBatches.Add(physicals);
                identities.TryGetValue(devName, out DisplayConfigNative.DisplayIdentity? identity);
                var mode = _displayModeService.GetCurrentMode(devName);

                for (int i = 0; i < count; i++)
                {
                    var pm = physicals[i];
                    string mfgCode = identity?.ManufacturerCode ?? string.Empty;
                    string mfgName = MccsCapabilitiesParser.ResolveManufacturerName(mfgCode);
                    string friendly = !string.IsNullOrWhiteSpace(identity?.FriendlyName)
                        ? identity.FriendlyName
                        : (!string.IsNullOrWhiteSpace(pm.szPhysicalMonitorDescription)
                            ? pm.szPhysicalMonitorDescription
                            : $"Monitor {index + 1}");

                    string id = !string.IsNullOrWhiteSpace(identity?.DevicePath)
                        ? $"{identity.DevicePath}#{i}"
                        : $"{devName}#{i}";

                    var monitor = new MonitorInfo
                    {
                        Id = id,
                        Index = index++,
                        DeviceName = devName,
                        FriendlyName = friendly,
                        ManufacturerCode = mfgCode,
                        ManufacturerName = mfgName,
                        DriverDescription = pm.szPhysicalMonitorDescription ?? string.Empty,
                        IsPrimary = isPrimary,
                        PhysicalMonitorHandle = pm.hPhysicalMonitor,
                        HasPhysicalHandle = true,
                        ResolutionWidth = mode.Width,
                        ResolutionHeight = mode.Height,
                        CurrentRefreshRateHz = mode.CurrentHz,
                        AvailableRefreshRatesHz = mode.AvailableHz
                    };

                    PopulateMonitorCapabilitiesAndValues(monitor);
                    discovered.Add(monitor);
                }
            }

            _monitors = discovered;
            return _monitors;
        }
        finally
        {
            _ddcGate.Release();
        }
    }

    public MonitorInfo? ResolveMonitor(string? monitorIdOrName)
    {
        if (_monitors.Count == 0)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(monitorIdOrName))
        {
            return _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors[0];
        }

        return _monitors.FirstOrDefault(m =>
                   string.Equals(m.Id, monitorIdOrName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(m.DeviceName, monitorIdOrName, StringComparison.OrdinalIgnoreCase) ||
                   m.FriendlyName.Contains(monitorIdOrName, StringComparison.OrdinalIgnoreCase) ||
                   m.DisplayTitle.Contains(monitorIdOrName, StringComparison.OrdinalIgnoreCase))
               ?? _monitors.FirstOrDefault(m => m.Index.ToString() == monitorIdOrName);
    }

    public async Task<(bool Success, string Message)> SetVcpAsync(
        MonitorInfo monitor,
        byte vcpCode,
        int value,
        CancellationToken cancellationToken = default)
    {
        if (!monitor.HasPhysicalHandle)
        {
            return (false, "Monitor handle is unavailable.");
        }

        uint clamped = (uint)Math.Max(0, value);
        await _ddcGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (Dxva2Native.SetVCPFeature(monitor.PhysicalMonitorHandle, vcpCode, clamped))
                {
                    UpdateCachedValue(monitor, vcpCode, (int)clamped);
                    await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                    return (true, $"Set VCP 0x{vcpCode:X2} to {clamped}.");
                }

                await Task.Delay(35, cancellationToken).ConfigureAwait(false);
            }

            int err = Marshal.GetLastWin32Error();
            return (false, $"DDC/CI SetVCPFeature(0x{vcpCode:X2}={clamped}) failed (Win32 error {err}).");
        }
        finally
        {
            _ddcGate.Release();
        }
    }

    public async Task<(bool Success, int Current, int Max)> GetVcpAsync(
        MonitorInfo monitor,
        byte vcpCode,
        CancellationToken cancellationToken = default)
    {
        if (!monitor.HasPhysicalHandle)
        {
            return (false, 0, 0);
        }

        await _ddcGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (Dxva2Native.GetVCPFeatureAndVCPFeatureReply(
                        monitor.PhysicalMonitorHandle,
                        vcpCode,
                        out _,
                        out uint cur,
                        out uint max))
                {
                    UpdateCachedValue(monitor, vcpCode, (int)cur);
                    return (true, (int)cur, (int)max);
                }

                await Task.Delay(30, cancellationToken).ConfigureAwait(false);
            }

            return (false, 0, 0);
        }
        finally
        {
            _ddcGate.Release();
        }
    }

    public async Task RefreshMonitorValuesAsync(MonitorInfo monitor, CancellationToken cancellationToken = default)
    {
        await _ddcGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ReadCurrentVcpValues(monitor);
            var mode = _displayModeService.GetCurrentMode(monitor.DeviceName);
            monitor.ResolutionWidth = mode.Width;
            monitor.ResolutionHeight = mode.Height;
            monitor.CurrentRefreshRateHz = mode.CurrentHz;
            monitor.AvailableRefreshRatesHz = mode.AvailableHz;
        }
        finally
        {
            _ddcGate.Release();
        }
    }

    private void PopulateMonitorCapabilitiesAndValues(MonitorInfo monitor)
    {
        if (!monitor.HasPhysicalHandle)
        {
            return;
        }
        IntPtr h = monitor.PhysicalMonitorHandle;

        if (Dxva2Native.GetCapabilitiesStringLength(h, out uint capLen) && capLen > 0 && capLen < 8192)
        {
            var sb = new StringBuilder((int)capLen);
            if (Dxva2Native.CapabilitiesRequestAndCapabilitiesReply(h, sb, capLen))
            {
                monitor.SupportsDdc = true;
                monitor.RawCapabilities = sb.ToString();
                var parsed = MccsCapabilitiesParser.Parse(monitor.RawCapabilities);
                monitor.ScalerModel = parsed.ScalerModel;
                monitor.MccsVersion = parsed.MccsVersion;
                monitor.SupportedVcpCodes = parsed.VcpCodes.ToDictionary(
                    kv => $"0x{kv.Key:X2}",
                    kv => kv.Value.Select(v => (int)v).ToList());

                monitor.SupportedColorPresets = MccsCapabilitiesParser.BuildNamedList(
                    parsed.VcpCodes,
                    0x14,
                    MccsCapabilitiesParser.GetColorPresetLabel);
                monitor.SupportedInputs = MccsCapabilitiesParser.BuildNamedList(
                    parsed.VcpCodes,
                    0x60,
                    MccsCapabilitiesParser.GetInputSourceLabel);
                monitor.SupportedPowerModes = MccsCapabilitiesParser.BuildNamedList(
                    parsed.VcpCodes,
                    0xD6,
                    MccsCapabilitiesParser.GetPowerModeLabel);
            }
        }

        ReadCurrentVcpValues(monitor);
    }

    private static void ReadCurrentVcpValues(MonitorInfo monitor)
    {
        if (!monitor.HasPhysicalHandle)
        {
            return;
        }
        IntPtr h = monitor.PhysicalMonitorHandle;

        if (TryGetVcp(h, 0x10, out int bCur, out int bMax))
        {
            monitor.SupportsDdc = true;
            monitor.Brightness = bCur;
            monitor.BrightnessMax = bMax > 0 ? bMax : 100;
        }

        if (TryGetVcp(h, 0x12, out int cCur, out int cMax))
        {
            monitor.Contrast = cCur;
            monitor.ContrastMax = cMax > 0 ? cMax : 100;
        }

        if (TryGetVcp(h, 0x14, out int cpCur, out _))
        {
            monitor.ColorPreset = cpCur;
        }

        if (TryGetVcp(h, 0x16, out int rCur, out int rMax))
        {
            monitor.RedGain = rCur;
            if (rMax > 0) monitor.RgbGainMax = rMax;
        }

        if (TryGetVcp(h, 0x18, out int gCur, out int gMax))
        {
            monitor.GreenGain = gCur;
            if (gMax > 0) monitor.RgbGainMax = gMax;
        }

        if (TryGetVcp(h, 0x1A, out int blCur, out int blMax))
        {
            monitor.BlueGain = blCur;
            if (blMax > 0) monitor.RgbGainMax = blMax;
        }

        if (TryGetVcp(h, 0x60, out int inCur, out _))
        {
            monitor.InputSource = inCur;
        }

        if (TryGetVcp(h, 0xD6, out int pwCur, out _))
        {
            monitor.PowerMode = pwCur;
        }
    }

    private static bool TryGetVcp(IntPtr handle, byte code, out int current, out int max)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (Dxva2Native.GetVCPFeatureAndVCPFeatureReply(handle, code, out _, out uint cur, out uint mx))
            {
                current = (int)cur;
                max = (int)mx;
                return true;
            }
            Thread.Sleep(15);
        }

        current = 0;
        max = 0;
        return false;
    }

    private static void UpdateCachedValue(MonitorInfo monitor, byte vcpCode, int value)
    {
        switch (vcpCode)
        {
            case 0x10: monitor.Brightness = value; break;
            case 0x12: monitor.Contrast = value; break;
            case 0x14: monitor.ColorPreset = value; break;
            case 0x16: monitor.RedGain = value; break;
            case 0x18: monitor.GreenGain = value; break;
            case 0x1A: monitor.BlueGain = value; break;
            case 0x60: monitor.InputSource = value; break;
            case 0xD6: monitor.PowerMode = value; break;
        }
    }

    private void ReleaseHandlesInternal()
    {
        foreach (var mon in _monitors)
        {
            mon.HasPhysicalHandle = false;
        }
        foreach (var batch in _handleBatches)
        {
            if (batch.Length > 0)
            {
                Dxva2Native.DestroyPhysicalMonitors((uint)batch.Length, batch);
            }
        }
        _handleBatches.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ddcGate.Wait();
        try
        {
            ReleaseHandlesInternal();
        }
        finally
        {
            _ddcGate.Release();
            _ddcGate.Dispose();
        }
    }
}
