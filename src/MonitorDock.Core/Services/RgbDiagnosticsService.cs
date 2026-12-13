using System.Runtime.InteropServices;
using Microsoft.Win32;
using MonitorDock.Core.Models;

namespace MonitorDock.Core.Services;

/// <summary>
/// Performs read-only hardware diagnostics for motherboard RGB headers, Windows Dynamic Lighting, and USB lighting hubs.
/// </summary>
public sealed class RgbDiagnosticsService
{
    private const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;
    private const uint CR_SUCCESS = 0;

    private static readonly Dictionary<string, string> KnownRgbVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VID_048D"] = "ITE / Gigabyte RGB Fusion Controller",
        ["VID_0B05"] = "ASUS Aura Sync Lighting Controller",
        ["VID_1462"] = "MSI Mystic Light Controller",
        ["VID_26CE"] = "ASRock Polychrome RGB Controller",
        ["VID_1B1C"] = "Corsair iCUE Lighting Controller",
        ["VID_1532"] = "Razer Chroma / ARGB Controller",
        ["VID_1E71"] = "NZXT RGB / Fan Controller",
        ["VID_0CF2"] = "Lian Li L-Connect RGB Hub",
        ["VID_2516"] = "Cooler Master ARGB Controller"
    };

    private static readonly HashSet<string> BoardsWithoutRgbHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "B450M K",
        "B450M K-CF",
        "A320M-S2H",
        "H610M K",
        "A520M K"
    };

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? pszFilter, [Out] char[] buffer, uint bufferLen, uint ulFlags);

    public RgbDiagnosticsReport Inspect()
    {
        var (mfg, product) = ReadMotherboardInfo();
        bool dynamicLighting = ReadDynamicLightingEnabled();
        var presentIds = GetPresentDeviceIds();

        var detectedRgb = new List<string>();
        var usbDevices = new List<string>();

        foreach (string id in presentIds)
        {
            if (id.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase))
            {
                string shortUsb = ExtractVidPid(id);
                if (!usbDevices.Contains(shortUsb, StringComparer.OrdinalIgnoreCase))
                {
                    usbDevices.Add(shortUsb);
                }
            }

            if (id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var (vid, label) in KnownRgbVendors)
                {
                    if (id.Contains(vid, StringComparison.OrdinalIgnoreCase))
                    {
                        string entry = $"{label} ({ExtractVidPid(id)})";
                        if (!detectedRgb.Contains(entry, StringComparer.OrdinalIgnoreCase))
                        {
                            detectedRgb.Add(entry);
                        }
                    }
                }
            }
        }

        string normalizedProduct = product.Trim();
        bool knownNoHeaders = BoardsWithoutRgbHeaders.Any(b =>
            normalizedProduct.Equals(b, StringComparison.OrdinalIgnoreCase) ||
            normalizedProduct.StartsWith("B450M K", StringComparison.OrdinalIgnoreCase));

        bool hasOnboardHeaders = !knownNoHeaders &&
                                 detectedRgb.Any(x => x.Contains("ITE", StringComparison.OrdinalIgnoreCase) ||
                                                      x.Contains("Aura", StringComparison.OrdinalIgnoreCase) ||
                                                      x.Contains("Mystic", StringComparison.OrdinalIgnoreCase) ||
                                                      x.Contains("Polychrome", StringComparison.OrdinalIgnoreCase));

        string headerSummary;
        string verdict;
        string upgradeGuidance;

        if (knownNoHeaders)
        {
            headerSummary = "0 RGB/ARGB headers on board (no 12V 4-pin RGB, no 5V 3-pin ARGB, no RGB Fusion chip)";
            if (detectedRgb.Count == 0)
            {
                verdict = $"No controllable RGB hardware found. {mfg} {product} has zero onboard RGB/ARGB headers and no USB RGB hub is connected ({usbDevices.Count} standard USB peripherals found). Your case LEDs are power-only (SATA/Molex or physical case LED button/remote), so Windows has no data connection to them.";
                upgradeGuidance = "Your board DOES have 2 internal USB 2.0 headers. If your case fans use standard 3-pin 5V ARGB connectors (not fixed-rainbow Molex 'FRGB' fans), adding a USB-to-ARGB controller plugged into an internal USB 2.0 header enables full software control via OpenRGB, SignalRGB, or Windows Dynamic Lighting.";
            }
            else
            {
                verdict = $"Board {product} has no onboard RGB headers, but external USB controller detected: {string.Join(", ", detectedRgb)}.";
                upgradeGuidance = "Use the vendor software or OpenRGB/SignalRGB to control the connected USB RGB hub.";
            }
        }
        else if (detectedRgb.Count > 0)
        {
            headerSummary = hasOnboardHeaders ? "Onboard RGB controller detected" : "External USB RGB controller detected";
            verdict = $"Detected lighting controller(s): {string.Join(", ", detectedRgb)}.";
            upgradeGuidance = "Compatible with OpenRGB, SignalRGB, or motherboard/vendor lighting utilities.";
        }
        else
        {
            headerSummary = "No onboard or USB RGB controller detected by Windows";
            verdict = "No software-addressable RGB/ARGB controller is visible to Windows. Case lights may be wired directly to PSU power or a manual case button/remote.";
            upgradeGuidance = "If fans have 3-pin 5V ARGB plugs, check whether they are connected to a motherboard header or add a USB ARGB controller.";
        }

        return new RgbDiagnosticsReport
        {
            MotherboardManufacturer = mfg,
            MotherboardProduct = product,
            HasOnboardRgbHeaders = hasOnboardHeaders,
            HeaderSummary = headerSummary,
            WindowsDynamicLightingEnabled = dynamicLighting,
            DetectedUsbRgbControllers = detectedRgb,
            ConnectedUsbDevices = usbDevices,
            Verdict = verdict,
            UpgradeGuidance = upgradeGuidance
        };
    }

    private static (string Manufacturer, string Product) ReadMotherboardInfo()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS", writable: false);
            string mfg = key?.GetValue("BaseBoardManufacturer")?.ToString()?.Trim() ?? "Unknown";
            string prod = key?.GetValue("BaseBoardProduct")?.ToString()?.Trim() ?? "Unknown";
            return (mfg, prod);
        }
        catch
        {
            return ("Unknown", "Unknown");
        }
    }

    private static bool ReadDynamicLightingEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting", writable: false);
            return key?.GetValue("AmbientLightingEnabled") is int enabled && enabled == 1;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> GetPresentDeviceIds()
    {
        var result = new List<string>();
        try
        {
            if (CM_Get_Device_ID_List_SizeW(out uint size, null, CM_GETIDLIST_FILTER_PRESENT) != CR_SUCCESS || size == 0)
            {
                return result;
            }

            char[] buffer = new char[size];
            if (CM_Get_Device_ID_ListW(null, buffer, size, CM_GETIDLIST_FILTER_PRESENT) != CR_SUCCESS)
            {
                return result;
            }

            int start = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i] == '\0')
                {
                    if (i > start)
                    {
                        result.Add(new string(buffer, start, i - start));
                        start = i + 1;
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }
        catch
        {
            // Ignore PnP enumeration failure in constrained environments.
        }
        return result;
    }

    private static string ExtractVidPid(string instanceId)
    {
        string[] parts = instanceId.Split('\\');
        return parts.Length >= 2 ? parts[1] : instanceId;
    }
}
