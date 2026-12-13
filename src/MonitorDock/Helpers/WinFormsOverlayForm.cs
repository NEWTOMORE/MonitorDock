using MonitorDock.Core.Native;
using WinForms = System.Windows.Forms;

namespace MonitorDock.Helpers;

/// <summary>
/// Pure WinForms click-through software tint/dimmer overlay used only if the GPU/driver rejects GDI gamma ramps.
/// Avoids loading WPF assemblies in the background daemon.
/// </summary>
public sealed class WinFormsOverlayForm : WinForms.Form
{
    public WinFormsOverlayForm()
    {
        FormBorderStyle = WinForms.FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = WinForms.FormStartPosition.Manual;
    }

    protected override bool ShowWithoutActivation => true;

    protected override WinForms.CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= User32Native.WS_EX_TRANSPARENT
                        | User32Native.WS_EX_LAYERED
                        | User32Native.WS_EX_TOOLWINDOW
                        | User32Native.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public void UpdateOverlay(bool active, bool nightModeEnabled, int kelvin, int extraDimPercent)
    {
        if (!active || (!nightModeEnabled && extraDimPercent <= 0))
        {
            if (Visible) Hide();
            return;
        }

        Bounds = WinForms.SystemInformation.VirtualScreen;

        double warmStrength = nightModeEnabled
            ? Math.Clamp((6500.0 - kelvin) / (6500.0 - 1900.0), 0.0, 1.0) * 0.42
            : 0.0;
        double dimStrength = Math.Clamp(extraDimPercent / 100.0, 0.0, 0.65);

        double totalAlpha = 1.0 - (1.0 - warmStrength) * (1.0 - dimStrength);
        double clampedOpacity = Math.Clamp(totalAlpha, 0.0, 210.0 / 255.0);
        int r = nightModeEnabled ? (int)Math.Round(255 * (warmStrength / Math.Max(0.01, warmStrength + dimStrength))) : 0;
        int g = nightModeEnabled ? (int)Math.Round(120 * (warmStrength / Math.Max(0.01, warmStrength + dimStrength))) : 0;

        BackColor = System.Drawing.Color.FromArgb(r, g, 0);
        Opacity = clampedOpacity;

        if (!Visible)
        {
            Show();
        }
    }
}
