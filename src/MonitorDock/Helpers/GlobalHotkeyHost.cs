using MonitorDock.Core.Native;
using WinForms = System.Windows.Forms;

namespace MonitorDock.Helpers;

/// <summary>
/// Registers system-wide keyboard shortcuts using a lightweight WinForms message-only NativeWindow
/// so WPF rendering pipelines are not initialized while running minimized in the tray.
/// </summary>
public sealed class GlobalHotkeyHost : WinForms.NativeWindow, IDisposable
{
    private const int HotkeyToggleFlyout = 9001;
    private const int HotkeyBrightnessUp = 9002;
    private const int HotkeyBrightnessDown = 9003;
    private const int HotkeyToggleNightMode = 9004;
    private const int HotkeyToggleGamingMode = 9005;

    private const uint VK_G = 0x47;
    private const uint VK_M = 0x4D;
    private const uint VK_N = 0x4E;
    private const uint VK_UP = 0x26;
    private const uint VK_DOWN = 0x28;

    private bool _registered;
    private bool _disposed;

    public event Action? ToggleFlyoutPressed;
    public event Action? BrightnessUpPressed;
    public event Action? BrightnessDownPressed;
    public event Action? ToggleNightModePressed;
    public event Action? ToggleGamingModePressed;

    public GlobalHotkeyHost()
    {
        var cp = new WinForms.CreateParams
        {
            Caption = "MonitorDockHotkeyHost",
            Parent = new IntPtr(-3) // HWND_MESSAGE
        };
        CreateHandle(cp);
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled && !_registered)
        {
            RegisterAll();
        }
        else if (!enabled && _registered)
        {
            UnregisterAll();
        }
    }

    private void RegisterAll()
    {
        IntPtr h = Handle;
        if (h == IntPtr.Zero) return;

        uint mods = User32Native.MOD_CONTROL | User32Native.MOD_ALT | User32Native.MOD_NOREPEAT;

        User32Native.RegisterHotKey(h, HotkeyToggleFlyout, mods, VK_M);
        User32Native.RegisterHotKey(h, HotkeyBrightnessUp, mods, VK_UP);
        User32Native.RegisterHotKey(h, HotkeyBrightnessDown, mods, VK_DOWN);
        User32Native.RegisterHotKey(h, HotkeyToggleNightMode, mods, VK_N);
        User32Native.RegisterHotKey(h, HotkeyToggleGamingMode, mods, VK_G);
        _registered = true;
    }

    private void UnregisterAll()
    {
        IntPtr h = Handle;
        if (h == IntPtr.Zero) return;

        User32Native.UnregisterHotKey(h, HotkeyToggleFlyout);
        User32Native.UnregisterHotKey(h, HotkeyBrightnessUp);
        User32Native.UnregisterHotKey(h, HotkeyBrightnessDown);
        User32Native.UnregisterHotKey(h, HotkeyToggleNightMode);
        User32Native.UnregisterHotKey(h, HotkeyToggleGamingMode);
        _registered = false;
    }

    protected override void WndProc(ref WinForms.Message m)
    {
        if (m.Msg == User32Native.WM_HOTKEY)
        {
            switch (m.WParam.ToInt32())
            {
                case HotkeyToggleFlyout:
                    ToggleFlyoutPressed?.Invoke();
                    return;
                case HotkeyBrightnessUp:
                    BrightnessUpPressed?.Invoke();
                    return;
                case HotkeyBrightnessDown:
                    BrightnessDownPressed?.Invoke();
                    return;
                case HotkeyToggleNightMode:
                    ToggleNightModePressed?.Invoke();
                    return;
                case HotkeyToggleGamingMode:
                    ToggleGamingModePressed?.Invoke();
                    return;
            }
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_registered)
        {
            UnregisterAll();
        }
        if (Handle != IntPtr.Zero)
        {
            DestroyHandle();
        }
    }
}
