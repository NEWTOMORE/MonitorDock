using MonitorDock.Core.Models;
using MonitorDock.Core.Services;
using WinForms = System.Windows.Forms;

namespace MonitorDock;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Any(a => a.Equals("--dump-sensors", StringComparison.OrdinalIgnoreCase)))
        {
            SensorDumpEntryPoint.Run();
            return;
        }

        if (args.Any(a => a.Equals("--flyout", StringComparison.OrdinalIgnoreCase)))
        {
            bool elevatedRelaunch = args.Any(a => a.Equals("--elevated-relaunch", StringComparison.OrdinalIgnoreCase));
            FlyoutEntryPoint.Run(elevatedRelaunch);
            return;
        }

        using var instanceMutex = new Mutex(true, TrayDaemonContext.SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            IpcPipeClient.TrySendAsync(new IpcCommandRequest { Action = "toggle-ui" }, 400).GetAwaiter().GetResult();
            return;
        }

        bool startMinimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        WinForms.Application.SetHighDpiMode(WinForms.HighDpiMode.PerMonitorV2);
        WinForms.Application.EnableVisualStyles();
        WinForms.Application.SetCompatibleTextRenderingDefault(false);

        using var context = new TrayDaemonContext(startMinimized);
        WinForms.Application.Run(context);
    }
}
