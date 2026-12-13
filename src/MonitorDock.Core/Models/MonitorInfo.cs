using System.Text.Json.Serialization;

namespace MonitorDock.Core.Models;

/// <summary>
/// Represents a single enumerated display and its DDC/CI + Windows display properties.
/// </summary>
public sealed class MonitorInfo
{
    public string Id { get; init; } = string.Empty;
    public int Index { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public string FriendlyName { get; init; } = string.Empty;
    public string ManufacturerCode { get; init; } = string.Empty;
    public string ManufacturerName { get; init; } = string.Empty;
    public string DriverDescription { get; init; } = string.Empty;
    public bool IsPrimary { get; init; }

    [JsonIgnore]
    public IntPtr PhysicalMonitorHandle { get; set; } = new(-1);

    [JsonIgnore]
    public bool HasPhysicalHandle { get; set; }

    public bool SupportsDdc { get; set; }
    public string RawCapabilities { get; set; } = string.Empty;
    public string MccsVersion { get; set; } = string.Empty;
    public string ScalerModel { get; set; } = string.Empty;

    public int ResolutionWidth { get; set; }
    public int ResolutionHeight { get; set; }
    public int CurrentRefreshRateHz { get; set; }
    public List<int> AvailableRefreshRatesHz { get; set; } = [];

    public int? Brightness { get; set; }
    public int BrightnessMax { get; set; } = 100;
    public int? Contrast { get; set; }
    public int ContrastMax { get; set; } = 100;

    public int? ColorPreset { get; set; }
    public List<VcpNamedValue> SupportedColorPresets { get; set; } = [];

    public int? RedGain { get; set; }
    public int? GreenGain { get; set; }
    public int? BlueGain { get; set; }
    public int RgbGainMax { get; set; } = 100;

    public int? InputSource { get; set; }
    public List<VcpNamedValue> SupportedInputs { get; set; } = [];

    public int? PowerMode { get; set; }
    public List<VcpNamedValue> SupportedPowerModes { get; set; } = [];

    public Dictionary<string, List<int>> SupportedVcpCodes { get; set; } = [];

    public bool SupportsVcp(byte code) => SupportedVcpCodes.ContainsKey($"0x{code:X2}");

    public string DisplayTitle =>
        string.IsNullOrWhiteSpace(ManufacturerName) || FriendlyName.StartsWith(ManufacturerName, StringComparison.OrdinalIgnoreCase)
            ? FriendlyName
            : $"{ManufacturerName} {FriendlyName}".Trim();

    public override string ToString() => DisplayTitle;
}

/// <summary>
/// Named value for discrete MCCS VCP features (e.g. Color Presets, Input Sources).
/// </summary>
public sealed record VcpNamedValue(int Code, string Label)
{
    public string Hex => $"0x{Code:X2}";
}
