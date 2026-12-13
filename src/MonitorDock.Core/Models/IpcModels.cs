namespace MonitorDock.Core.Models;

/// <summary>
/// Request envelope used across Named Pipe IPC, CLI forwarding, and optional local HTTP bridge.
/// </summary>
public sealed class IpcCommandRequest
{
    public string Action { get; set; } = "status";
    public string? MonitorId { get; set; }
    public int? Value { get; set; }
    public int? Red { get; set; }
    public int? Green { get; set; }
    public int? Blue { get; set; }
    public string? StringArg { get; set; }
    public bool? BoolArg { get; set; }
    public int? SecondaryValue { get; set; }
    public PresetProfile? PresetArg { get; set; }
}

/// <summary>
/// Response envelope returned by CommandDispatcher and IPC servers.
/// </summary>
public sealed class IpcCommandResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public MonitorDockStatus? Status { get; set; }
    public RgbDiagnosticsReport? RgbDiagnostics { get; set; }
}

/// <summary>
/// Complete snapshot of monitor, night mode, Windows theme, presets, plugins, and hardware state.
/// </summary>
public sealed class MonitorDockStatus
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public int BrightnessPercent { get; set; } = 80;
    public bool AutoContrastEnabled { get; set; } = true;
    public string? ActiveModeName { get; set; }
    public bool NightModeEnabled { get; set; }
    public int NightModeKelvin { get; set; } = 3600;
    public int ExtraDimPercent { get; set; }
    public bool UsingOverlayFallback { get; set; }
    public bool WindowsDarkMode { get; set; }
    public bool GlobalHotkeysEnabled { get; set; }
    public bool LocalHttpApiEnabled { get; set; }
    public int LocalHttpPort { get; set; }
    public bool StartWithWindows { get; set; }
    public string LastActiveTab { get; set; } = "Hardware";
    public List<MonitorInfo> Monitors { get; set; } = [];
    public List<PresetProfile> Presets { get; set; } = [];
    public List<PluginManifest> Plugins { get; set; } = [];
    public RgbDiagnosticsReport RgbDiagnostics { get; set; } = new();
    public PerformanceStatus Performance { get; set; } = new();
    public HardwareSnapshot? Hardware { get; set; }
}

/// <summary>
/// Read-only hardware scan explaining motherboard RGB headers and connected USB lighting devices.
/// </summary>
public sealed class RgbDiagnosticsReport
{
    public string MotherboardManufacturer { get; set; } = string.Empty;
    public string MotherboardProduct { get; set; } = string.Empty;
    public bool HasOnboardRgbHeaders { get; set; }
    public string HeaderSummary { get; set; } = string.Empty;
    public bool WindowsDynamicLightingEnabled { get; set; }
    public List<string> DetectedUsbRgbControllers { get; set; } = [];
    public List<string> ConnectedUsbDevices { get; set; } = [];
    public string Verdict { get; set; } = string.Empty;
    public string UpgradeGuidance { get; set; } = string.Empty;
}
