using System.Diagnostics;
using Microsoft.Win32;
using MonitorDock.Core.Native;

namespace MonitorDock.Core.Services;

/// <summary>
/// Reads and toggles Windows 11 Dark/Light theme and opens Windows Night Light settings if desired.
/// </summary>
public sealed class WindowsThemeService
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public bool IsDarkModeEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
        int appsUseLight = key?.GetValue("AppsUseLightTheme") is int a ? a : 1;
        return appsUseLight == 0;
    }

    public (bool Success, bool IsDarkMode, string Message) SetDarkMode(bool darkMode)
    {
        try
        {
            int val = darkMode ? 0 : 1;
            using var key = Registry.CurrentUser.CreateSubKey(PersonalizeKeyPath, writable: true);
            key.SetValue("AppsUseLightTheme", val, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", val, RegistryValueKind.DWord);

            User32Native.SendMessageTimeout(
                User32Native.HWND_BROADCAST,
                User32Native.WM_SETTINGCHANGE,
                IntPtr.Zero,
                "ImmersiveColorSet",
                User32Native.SMTO_ABORTIFHUNG,
                1000,
                out _);

            return (true, darkMode, $"Windows theme switched to {(darkMode ? "Dark" : "Light")} mode.");
        }
        catch (Exception ex)
        {
            return (false, IsDarkModeEnabled(), $"Failed to update Windows theme: {ex.Message}");
        }
    }

    public void OpenWindowsNightLightSettings()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "ms-settings:nightlight",
            UseShellExecute = true
        });
    }
}
