namespace MonitorDock.Core.Models;

/// <summary>
/// Represents a JSON plugin manifest discovered from plugins\*.json.
/// </summary>
public sealed class PluginManifest
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Version { get; set; } = "1.0.0";
    public List<PluginEntry> Entries { get; set; } = [];
}

/// <summary>
/// Individual action or live control contributed by a JSON plugin file.
/// </summary>
public sealed class PluginEntry
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;

    /// <summary>
    /// Supported kinds: "preset", "vcp_slider", "vcp_action", "command".
    /// </summary>
    public string Kind { get; set; } = "preset";

    // For kind == "preset"
    public PresetProfile? Preset { get; set; }

    // For kind == "vcp_slider" or "vcp_action"
    public string? VcpCodeHex { get; set; }
    public int Min { get; set; }
    public int Max { get; set; } = 100;
    public int? Value { get; set; }

    // For kind == "command" (local user-authored file/script)
    public string? Executable { get; set; }
    public string? Arguments { get; set; }
}

/// <summary>
/// Runtime wrapper tracking the loaded plugin file path and validation warnings.
/// </summary>
public sealed class LoadedPlugin
{
    public string FilePath { get; init; } = string.Empty;
    public PluginManifest Manifest { get; init; } = new();
}
