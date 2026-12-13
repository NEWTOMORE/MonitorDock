using System.Runtime.InteropServices;

namespace MonitorDock.Core.Native;

/// <summary>
/// Win32 GDI gamma ramp interop from gdi32.dll.
/// </summary>
public static class Gdi32Native
{
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateDC(
        string? lpszDriver,
        string? lpszDevice,
        string? lpszOutput,
        IntPtr lpInitData);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetDeviceGammaRamp(
        IntPtr hdc,
        [Out] ushort[] lpRamp);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetDeviceGammaRamp(
        IntPtr hdc,
        [In] ushort[] lpRamp);
}
