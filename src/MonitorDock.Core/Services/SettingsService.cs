using System.Text.Json;
using Microsoft.Win32;
using MonitorDock.Core.Models;

namespace MonitorDock.Core.Services;

/// <summary>
/// Persists user settings and manages optional Windows logon startup registration.
/// </summary>
public sealed class SettingsService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunValueName = "MonitorDock";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string SettingsDirectory { get; }
    public string SettingsFilePath { get; }
    public AppSettings Current { get; private set; } = new();

    public SettingsService()
    {
        SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MonitorDock");
        SettingsFilePath = Path.Combine(SettingsDirectory, "settings.json");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    Current = loaded;
                }
            }
        }
        catch
        {
            Current = new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            string json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(SettingsFilePath, json);
        }
        catch
        {
            // Avoid crashing UI on transient disk write errors.
        }
    }

    public List<PresetProfile> GetAllPresets()
    {
        var builtIns = new List<PresetProfile>
        {
            new()
            {
                Name = "Daylight",
                Icon = "☀",
                Subtitle = "Bright & crisp",
                IsBuiltIn = true,
                Brightness = 100,
                Contrast = 62,
                NightMode = false,
                ColorTempK = 6500,
                ExtraDimPercent = 0,
                ColorPresetCode = 0x06,
                RefreshRateHz = 100
            },
            new()
            {
                Name = "Work",
                Icon = "💼",
                Subtitle = "Balanced neutral",
                IsBuiltIn = true,
                Brightness = 80,
                Contrast = 50,
                NightMode = false,
                ColorTempK = 6500,
                ExtraDimPercent = 0,
                ColorPresetCode = 0x06
            },
            new()
            {
                Name = "Gaming",
                Icon = "🎮",
                Subtitle = "Vivid · 100Hz",
                IsBuiltIn = true,
                Brightness = 100,
                Contrast = 65,
                NightMode = false,
                ColorTempK = 6500,
                ExtraDimPercent = 0,
                ColorPresetCode = 0x06,
                RefreshRateHz = 100
            },
            new()
            {
                Name = "Cinema",
                Icon = "🎬",
                Subtitle = "Warm rich tones",
                IsBuiltIn = true,
                Brightness = 70,
                Contrast = 56,
                NightMode = false,
                ColorTempK = 6500,
                ExtraDimPercent = 0,
                ColorPresetCode = 0x05,
                DarkMode = true
            },
            new()
            {
                Name = "Reading",
                Icon = "📖",
                Subtitle = "Soft eye care",
                IsBuiltIn = true,
                Brightness = 55,
                Contrast = 40,
                NightMode = true,
                ColorTempK = 4300,
                ExtraDimPercent = 0,
                ColorPresetCode = 0x05
            },
            new()
            {
                Name = "Night",
                Icon = "🌙",
                Subtitle = "Cozy low-light",
                IsBuiltIn = true,
                Brightness = 35,
                Contrast = 30,
                NightMode = true,
                ColorTempK = 3200,
                ExtraDimPercent = 0,
                DarkMode = true
            },
            new()
            {
                Name = "Midnight",
                Icon = "🌌",
                Subtitle = "Ultra-dim dark",
                IsBuiltIn = true,
                Brightness = 15,
                Contrast = 18,
                NightMode = true,
                ColorTempK = 2600,
                ExtraDimPercent = 0,
                DarkMode = true
            }
        };

        foreach (var custom in Current.CustomPresets)
        {
            if (string.IsNullOrWhiteSpace(custom.Name)) continue;
            builtIns.RemoveAll(p => string.Equals(p.Name, custom.Name, StringComparison.OrdinalIgnoreCase));
            builtIns.Add(custom);
        }

        return builtIns;
    }

    public void SaveCustomPreset(PresetProfile preset)
    {
        preset.IsBuiltIn = false;
        Current.CustomPresets.RemoveAll(p => string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
        Current.CustomPresets.Add(preset);
        Save();
    }

    public bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppRunValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public (bool Success, bool Enabled, string Message) SetStartWithWindows(bool enable, string executablePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (enable)
            {
                key.SetValue(AppRunValueName, $"\"{executablePath}\" --minimized", RegistryValueKind.String);
                return (true, true, "MonitorDock will start automatically with Windows.");
            }

            key.DeleteValue(AppRunValueName, throwOnMissingValue: false);
            return (true, false, "MonitorDock removed from Windows startup.");
        }
        catch (Exception ex)
        {
            return (false, IsStartWithWindowsEnabled(), $"Could not update startup setting: {ex.Message}");
        }
    }
}
