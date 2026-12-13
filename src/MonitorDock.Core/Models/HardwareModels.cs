namespace MonitorDock.Core.Models;

public sealed class SensorEntry
{
    public string Name { get; init; } = string.Empty;
    public string ValueText { get; init; } = string.Empty;
    public float? NumericTempC { get; init; }
}

public sealed class SensorCategory
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public List<SensorEntry> Entries { get; init; } = [];
}

public sealed class HardwareSnapshot
{
    public bool IsElevated { get; init; }
    public bool IsPawnIoInstalled { get; init; }

    public string CpuName { get; init; } = "CPU";
    public float? CpuFanRpm { get; init; }
    public float? CpuCoreTempC { get; init; }
    public float? CpuHotspotTempC { get; init; }
    public string CpuHotspotLabel { get; init; } = "Hotspot";
    public float? CpuAverageTempC { get; init; }
    public float? CpuLoadPercent { get; init; }
    public float? CpuPowerWatts { get; init; }
    public float? CpuClockMhz { get; init; }
    public string CpuTrendText { get; init; } = "—";

    public string GpuName { get; init; } = "GPU";
    public float? GpuFanRpm { get; init; }
    public float? GpuCoreClockMhz { get; init; }
    public float? GpuMemoryClockMhz { get; init; }
    public float? GpuVramTempC { get; init; }
    public float? GpuCoreTempC { get; init; }
    public float? GpuHotspotTempC { get; init; }
    public float? GpuAverageTempC { get; init; }
    public float? GpuLoadPercent { get; init; }
    public float? GpuPowerWatts { get; init; }
    public float? GpuVramUsedMb { get; init; }
    public float? GpuVramTotalMb { get; init; }
    public string GpuTrendText { get; init; } = "—";

    public float? RamUsedGb { get; init; }
    public float? RamTotalGb { get; init; }
    public float? RamLoadPercent { get; init; }
    public List<SensorEntry> RamDimmTempSensors { get; init; } = [];

    public float? OverallTempC { get; init; }
    public float? PeakTempC { get; init; }
    public string? PeakSensorName { get; init; }
    public string OverallTrendText { get; init; } = "—";

    public bool JetCoolActive { get; init; }
    public int JetCoolRemainingSeconds { get; init; }
    public int JetCoolControllableFans { get; init; }
    public float? JetCoolTempDeltaC { get; init; }

    public List<SensorCategory> Categories { get; init; } = [];
}
