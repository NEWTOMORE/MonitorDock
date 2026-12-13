namespace MonitorDock.Core.Models;

/// <summary>
/// Reusable display mode/preset profile applying brightness, contrast, night mode, refresh rate, and Windows theme.
/// </summary>
public sealed class PresetProfile
{
    public string Name { get; set; } = string.Empty;
    public string? Icon { get; set; }
    public string? Subtitle { get; set; }
    public bool IsBuiltIn { get; set; }
    public int? Brightness { get; set; }
    public int? Contrast { get; set; }
    public bool? NightMode { get; set; }
    public int? ColorTempK { get; set; }
    public int? ExtraDimPercent { get; set; }
    public int? ColorPresetCode { get; set; }
    public int? RefreshRateHz { get; set; }
    public bool? DarkMode { get; set; }
}
