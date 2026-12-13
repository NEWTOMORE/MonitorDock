namespace MonitorDock.Core.Models;

/// <summary>
/// Persisted application configuration stored in %AppData%\MonitorDock\settings.json.
/// </summary>
public sealed class AppSettings
{
    public bool NightModeEnabled { get; set; }
    public int NightModeKelvin { get; set; } = 3600;
    public int ExtraDimPercent { get; set; }
    public bool AutoContrastEnabled { get; set; } = true;
    public int VirtualBrightness { get; set; } = 80;
    public string? ActiveModeName { get; set; } = "Work";
    public bool EnableGlobalHotkeys { get; set; } = true;
    public bool EnableLocalHttpApi { get; set; }
    public int LocalHttpPort { get; set; } = 47821;
    public string? LastSelectedMonitorId { get; set; }
    public string LastActiveTab { get; set; } = "Hardware";
    public string PreferredPerformanceMode { get; set; } = "Balanced";
    public bool AutoGameBoostEnabled { get; set; } = true;
    public string AutoBoostTargetMode { get; set; } = "Gaming";
    public List<string> CustomGameProcesses { get; set; } = [];
    public List<PresetProfile> CustomPresets { get; set; } = [];
}
