using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using MonitorDock.Core.Native;
using MonitorDock.Core.Services;

namespace MonitorDock.Controls;

/// <summary>
/// Click-through software tint/dimmer overlay used only if the GPU/driver rejects GDI gamma ramps (e.g., HDR mode).
/// </summary>
public partial class FallbackOverlayWindow : Window
{
    public FallbackOverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MakeClickThrough();
    }

    private void MakeClickThrough()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int exStyle = User32Native.GetWindowLong(hwnd, User32Native.GWL_EXSTYLE);
        exStyle |= User32Native.WS_EX_TRANSPARENT | User32Native.WS_EX_LAYERED | User32Native.WS_EX_TOOLWINDOW | User32Native.WS_EX_NOACTIVATE;
        User32Native.SetWindowLong(hwnd, User32Native.GWL_EXSTYLE, exStyle);
    }

    public void UpdateOverlay(bool active, bool nightModeEnabled, int kelvin, int extraDimPercent)
    {
        if (!active || (!nightModeEnabled && extraDimPercent <= 0))
        {
            if (IsVisible) Hide();
            return;
        }

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        double warmStrength = nightModeEnabled
            ? Math.Clamp((6500.0 - kelvin) / (6500.0 - 1900.0), 0.0, 1.0) * 0.42
            : 0.0;
        double dimStrength = Math.Clamp(extraDimPercent / 100.0, 0.0, 0.65);

        // Blend warm amber + dim black into a single translucent layer.
        double totalAlpha = 1.0 - (1.0 - warmStrength) * (1.0 - dimStrength);
        byte a = (byte)Math.Clamp(Math.Round(totalAlpha * 255), 0, 210);
        byte r = nightModeEnabled ? (byte)Math.Round(255 * (warmStrength / Math.Max(0.01, warmStrength + dimStrength))) : (byte)0;
        byte g = nightModeEnabled ? (byte)Math.Round(120 * (warmStrength / Math.Max(0.01, warmStrength + dimStrength))) : (byte)0;
        byte b = 0;

        TintGrid.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));

        if (!IsVisible)
        {
            Show();
        }
    }
}
