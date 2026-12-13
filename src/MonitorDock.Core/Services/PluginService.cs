using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MonitorDock.Core.Models;

namespace MonitorDock.Core.Services;

/// <summary>
/// Loads JSON-based MonitorDock plugins from the app's plugins directory and %AppData%\MonitorDock\plugins.
/// </summary>
public sealed class PluginService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly List<LoadedPlugin> _loaded = [];

    public string AppPluginsDirectory { get; }
    public string UserPluginsDirectory { get; }
    public IReadOnlyList<LoadedPlugin> Plugins => _loaded;

    public PluginService(SettingsService settingsService)
    {
        AppPluginsDirectory = Path.Combine(AppContext.BaseDirectory, "plugins");
        UserPluginsDirectory = Path.Combine(settingsService.SettingsDirectory, "plugins");
        Reload();
    }

    public void Reload()
    {
        _loaded.Clear();
        Directory.CreateDirectory(UserPluginsDirectory);

        var candidateDirs = new[] { AppPluginsDirectory, UserPluginsDirectory };
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string dir in candidateDirs)
        {
            if (!Directory.Exists(dir)) continue;

            foreach (string file in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly).OrderBy(f => f))
            {
                try
                {
                    string json = File.ReadAllText(file);
                    var manifest = JsonSerializer.Deserialize<PluginManifest>(json, JsonOptions);
                    if (manifest is null || string.IsNullOrWhiteSpace(manifest.Name))
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(manifest.Id))
                    {
                        manifest.Id = Path.GetFileNameWithoutExtension(file);
                    }

                    if (seenIds.Add(manifest.Id))
                    {
                        _loaded.Add(new LoadedPlugin
                        {
                            FilePath = file,
                            Manifest = manifest
                        });
                    }
                }
                catch
                {
                    // Skip malformed plugin JSON files safely without disrupting app startup.
                }
            }
        }
    }

    public static bool TryParseHexByte(string? hex, out byte code)
    {
        code = 0;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        string cleaned = hex.Trim();
        if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[2..];
        }

        return byte.TryParse(cleaned, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code);
    }

    public static (bool Success, string Message) ExecuteCommandEntry(PluginEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Executable))
        {
            return (false, "Plugin command entry has no executable configured.");
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = entry.Executable,
                Arguments = entry.Arguments ?? string.Empty,
                UseShellExecute = true
            };
            Process.Start(psi);
            return (true, $"Launched '{entry.Title}'.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to launch '{entry.Title}': {ex.Message}");
        }
    }
}
