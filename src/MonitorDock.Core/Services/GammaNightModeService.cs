using System.Text.Json;
using MonitorDock.Core.Native;

namespace MonitorDock.Core.Services;

/// <summary>
/// Unified software Brightness, Night Mode (1900K-6500K), Extra-Dim, and Auto-Contrast engine using GDI gamma ramps,
/// with automatic fallback notification when a display driver or HDR rejects gamma ramps.
/// </summary>
public sealed class GammaNightModeService
{
    public const int MinKelvin = 1900;
    public const int MaxKelvin = 6500;
    public const int MaxExtraDimPercent = 65;

    private readonly object _lock = new();
    private readonly Dictionary<string, ushort[]> _originalRamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _baselineFilePath;

    public int BrightnessPercent { get; private set; } = 80;
    public bool NightModeEnabled { get; private set; }
    public int Kelvin { get; private set; } = 3600;
    public int ExtraDimPercent { get; private set; }
    public bool UsingOverlayFallback { get; private set; }

    public event Action<bool, int, int, bool>? FallbackStateChanged;

    public GammaNightModeService()
    {
        _baselineFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MonitorDock",
            "gamma-baseline.json");
    }

    public static int ComputeAutoContrast(int brightnessPercent)
    {
        int b = Math.Clamp(brightnessPercent, 0, 100);
        double c = b >= 80
            ? 50.0 + ((b - 80) * 12.0 / 20.0)
            : 15.0 + (b * 35.0 / 80.0);
        return Math.Clamp((int)Math.Round(c), 15, 65);
    }

    public static double BrightnessToGammaScale(int brightnessPercent)
    {
        int b = Math.Clamp(brightnessPercent, 0, 100);
        if (b >= 80)
        {
            return 1.0;
        }

        return 0.45 + (b / 80.0) * 0.55;
    }

    /// <summary>
    /// Captures original display gamma ramps for the specified GDI device names (or restores persisted pre-NightMode baseline if active).
    /// </summary>
    public void CaptureOriginalRamps(IEnumerable<string> deviceNames)
    {
        lock (_lock)
        {
            var persisted = LoadPersistedBaseline();
            if (persisted is not null && persisted.Count > 0)
            {
                foreach (var kv in persisted)
                {
                    _originalRamps[kv.Key] = kv.Value;
                }
            }

            var targets = deviceNames
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (targets.Count == 0)
            {
                targets.Add("DISPLAY");
            }

            foreach (string device in targets)
            {
                if (_originalRamps.ContainsKey(device))
                {
                    continue;
                }

                ushort[] ramp = new ushort[256 * 3];
                if (TryGetRamp(device, ramp))
                {
                    _originalRamps[device] = ramp;
                }
                else
                {
                    _originalRamps[device] = CreateIdentityRamp();
                }
            }
        }
    }

    public (bool Success, bool UsedFallback, string Message) Apply(
        bool nightModeEnabled,
        int temperatureKelvin,
        int extraDimPercent,
        IEnumerable<string>? deviceNames = null,
        int brightnessPercent = 80)
    {
        int clampedKelvin = Math.Clamp(temperatureKelvin, MinKelvin, MaxKelvin);
        int clampedDim = Math.Clamp(extraDimPercent, 0, MaxExtraDimPercent);
        int clampedBrightness = Math.Clamp(brightnessPercent, 0, 100);

        lock (_lock)
        {
            BrightnessPercent = clampedBrightness;
            NightModeEnabled = nightModeEnabled;
            Kelvin = clampedKelvin;
            ExtraDimPercent = clampedDim;

            if (deviceNames is not null)
            {
                CaptureOriginalRamps(deviceNames);
            }
            else if (_originalRamps.Count == 0)
            {
                CaptureOriginalRamps(["DISPLAY"]);
            }

            if (!nightModeEnabled && clampedDim == 0 && clampedBrightness >= 80)
            {
                RestoreOriginalInternal();
                DeletePersistedBaseline();
                UsingOverlayFallback = false;
                FallbackStateChanged?.Invoke(false, clampedKelvin, 0, false);
                return (true, false, "Neutral brightness/gamma restored.");
            }

            // Persist the clean baseline so standalone CLI calls can restore accurately later.
            EnsurePersistedBaseline();

            var (kR, kG, kB) = nightModeEnabled
                ? KelvinToRgbMultipliers(clampedKelvin)
                : (1.0, 1.0, 1.0);

            double brightNorm = Math.Clamp(clampedBrightness / 80.0, 0.0, 1.0);
            const double gdiFloor = 0.52;
            double rScale = gdiFloor + (1.0 - gdiFloor) * brightNorm * kR;
            double gScale = gdiFloor + (1.0 - gdiFloor) * brightNorm * kG;
            double bScale = gdiFloor + (1.0 - gdiFloor) * brightNorm * kB;

            if (clampedDim > 0)
            {
                double dimScale = Math.Max(0.35, 1.0 - (clampedDim / 100.0));
                rScale *= dimScale;
                gScale *= dimScale;
                bScale *= dimScale;
            }

            bool allSucceeded = true;
            foreach (var (device, baseline) in _originalRamps)
            {
                ushort[] scaled = BuildScaledRamp(baseline, rScale, gScale, bScale);
                if (!TrySetRamp(device, scaled))
                {
                    allSucceeded = false;
                }
            }

            if (allSucceeded)
            {
                UsingOverlayFallback = false;
                FallbackStateChanged?.Invoke(nightModeEnabled, clampedKelvin, clampedDim, false);
                return (true, false, $"Applied brightness {clampedBrightness}%{(nightModeEnabled ? $" · {clampedKelvin}K" : string.Empty)}{(clampedDim > 0 ? $" · {clampedDim}% dim" : string.Empty)}.");
            }

            RestoreOriginalInternal();
            UsingOverlayFallback = true;
            FallbackStateChanged?.Invoke(nightModeEnabled, clampedKelvin, clampedDim, true);
            return (true, true, "Display driver rejected gamma ramp; using click-through tint/dimmer overlay fallback.");
        }
    }

    public void RestoreOriginal()
    {
        lock (_lock)
        {
            BrightnessPercent = 80;
            NightModeEnabled = false;
            ExtraDimPercent = 0;
            UsingOverlayFallback = false;
            RestoreOriginalInternal();
            DeletePersistedBaseline();
            FallbackStateChanged?.Invoke(false, Kelvin, 0, false);
        }
    }

    /// <summary>
    /// Computes normalized RGB multipliers (1.0 at 6500K) from a blackbody temperature in Kelvin.
    /// </summary>
    public static (double R, double G, double B) KelvinToRgbMultipliers(int kelvin)
    {
        int k = Math.Clamp(kelvin, MinKelvin, MaxKelvin);
        if (k >= 6500)
        {
            return (1.0, 1.0, 1.0);
        }

        double temp = k / 100.0;
        double red = 255.0;

        double green = 99.4708025861 * Math.Log(temp) - 161.1195681661;
        green = Math.Clamp(green, 0.0, 255.0);

        double blue;
        if (temp <= 19.0)
        {
            blue = 0.0;
        }
        else
        {
            blue = 138.5177312231 * Math.Log(temp - 10.0) - 305.0447927307;
            blue = Math.Clamp(blue, 0.0, 255.0);
        }

        double rNorm = red / 255.0;
        double gNorm = Math.Clamp(green / 255.0, 0.42, 1.0);
        double bNorm = Math.Clamp(blue / 255.0, 0.14, 1.0);

        return (rNorm, gNorm, bNorm);
    }

    private void RestoreOriginalInternal()
    {
        if (_originalRamps.Count == 0)
        {
            TrySetRamp("DISPLAY", CreateIdentityRamp());
            return;
        }

        foreach (var (device, baseline) in _originalRamps)
        {
            TrySetRamp(device, baseline);
        }
    }

    private void EnsurePersistedBaseline()
    {
        try
        {
            if (File.Exists(_baselineFilePath) || _originalRamps.Count == 0)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_baselineFilePath)!);
            File.WriteAllText(_baselineFilePath, JsonSerializer.Serialize(_originalRamps));
        }
        catch
        {
            // Ignore transient disk write failures.
        }
    }

    private Dictionary<string, ushort[]>? LoadPersistedBaseline()
    {
        try
        {
            if (!File.Exists(_baselineFilePath))
            {
                return null;
            }

            return JsonSerializer.Deserialize<Dictionary<string, ushort[]>>(File.ReadAllText(_baselineFilePath));
        }
        catch
        {
            return null;
        }
    }

    private void DeletePersistedBaseline()
    {
        try
        {
            if (File.Exists(_baselineFilePath))
            {
                File.Delete(_baselineFilePath);
            }
        }
        catch
        {
            // Ignore deletion errors.
        }
    }

    private static ushort[] BuildScaledRamp(ushort[] baseline, double rScale, double gScale, double bScale)
    {
        ushort[] result = new ushort[256 * 3];
        for (int i = 0; i < 256; i++)
        {
            result[i] = (ushort)Math.Clamp(Math.Round(baseline[i] * rScale), 0, 65535);
            result[256 + i] = (ushort)Math.Clamp(Math.Round(baseline[256 + i] * gScale), 0, 65535);
            result[512 + i] = (ushort)Math.Clamp(Math.Round(baseline[512 + i] * bScale), 0, 65535);
        }
        return result;
    }

    private static ushort[] CreateIdentityRamp()
    {
        ushort[] ramp = new ushort[256 * 3];
        for (int i = 0; i < 256; i++)
        {
            ushort val = (ushort)(i * 257);
            ramp[i] = val;
            ramp[256 + i] = val;
            ramp[512 + i] = val;
        }
        return ramp;
    }

    private static bool TryGetRamp(string deviceName, ushort[] ramp)
    {
        IntPtr hdc = OpenDeviceDc(deviceName);
        if (hdc == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return Gdi32Native.GetDeviceGammaRamp(hdc, ramp);
        }
        finally
        {
            Gdi32Native.DeleteDC(hdc);
        }
    }

    private static bool TrySetRamp(string deviceName, ushort[] ramp)
    {
        IntPtr hdc = OpenDeviceDc(deviceName);
        if (hdc == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return Gdi32Native.SetDeviceGammaRamp(hdc, ramp);
        }
        finally
        {
            Gdi32Native.DeleteDC(hdc);
        }
    }

    private static IntPtr OpenDeviceDc(string deviceName)
    {
        if (string.Equals(deviceName, "DISPLAY", StringComparison.OrdinalIgnoreCase))
        {
            return Gdi32Native.CreateDC("DISPLAY", null, null, IntPtr.Zero);
        }

        IntPtr hdc = Gdi32Native.CreateDC(null, deviceName, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            hdc = Gdi32Native.CreateDC("DISPLAY", null, null, IntPtr.Zero);
        }
        return hdc;
    }
}
