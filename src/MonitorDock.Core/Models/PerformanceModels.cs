namespace MonitorDock.Core.Models;

/// <summary>
/// User-facing PC performance profiles mapped to Windows power plans.
/// </summary>
public enum PerformanceProfile
{
    Eco,
    Balanced,
    Gaming,
    Ultra
}

/// <summary>
/// Live PC performance profile and automatic game-boost status.
/// </summary>
public sealed class PerformanceStatus
{
    public string ActiveProfile { get; set; } = "Balanced";
    public string ActivePlanName { get; set; } = "Balanced";
    public bool AutoGameBoostEnabled { get; set; } = true;
    public string AutoBoostTarget { get; set; } = "Gaming";
    public bool IsAutoBoostActive { get; set; }
    public string? AutoBoostProcessName { get; set; }
    public List<string> AvailableProfiles { get; set; } = [];
}
