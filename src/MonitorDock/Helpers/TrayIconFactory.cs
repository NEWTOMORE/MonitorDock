using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MonitorDock.Helpers;

/// <summary>
/// Generates a crisp anti-aliased system-tray icon in memory without needing external .ico files.
/// </summary>
public static class TrayIconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateMonitorSunIcon(bool nightModeActive)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        Color frameColor = nightModeActive ? Color.FromArgb(245, 158, 11) : Color.FromArgb(96, 165, 250);
        Color screenBg = Color.FromArgb(22, 26, 35);
        Color glyphColor = nightModeActive ? Color.FromArgb(251, 191, 36) : Color.FromArgb(248, 250, 252);

        // Monitor bezel
        using (var bgBrush = new SolidBrush(screenBg))
        using (var borderPen = new Pen(frameColor, 2.4f))
        {
            g.FillRectangle(bgBrush, 3, 4, 26, 18);
            g.DrawRectangle(borderPen, 3, 4, 26, 18);
        }

        // Stand neck and base
        using (var standPen = new Pen(frameColor, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(standPen, 16, 22, 16, 26);
            g.DrawLine(standPen, 10, 27, 22, 27);
        }

        // Sun / crescent glyph inside screen
        using (var glyphBrush = new SolidBrush(glyphColor))
        {
            if (nightModeActive)
            {
                g.FillEllipse(glyphBrush, 11, 8, 10, 10);
                using var cutoutBrush = new SolidBrush(screenBg);
                g.FillEllipse(cutoutBrush, 14, 7, 9, 9);
            }
            else
            {
                g.FillEllipse(glyphBrush, 12, 9, 8, 8);
                using var rayPen = new Pen(glyphColor, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(rayPen, 16, 6.5f, 16, 7.6f);
                g.DrawLine(rayPen, 16, 18.4f, 16, 19.5f);
                g.DrawLine(rayPen, 9.5f, 13, 10.6f, 13);
                g.DrawLine(rayPen, 21.4f, 13, 22.5f, 13);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
