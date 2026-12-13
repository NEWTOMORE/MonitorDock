using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using MonitorDock.Core.Models;
using MonitorDock.Core.Services;
using MonitorDock.Helpers;
using MonitorDock.Views;

namespace MonitorDock;

internal static class SensorDumpEntryPoint
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run()
    {
        using var telemetry = new HardwareTelemetryService();
        var initSw = System.Diagnostics.Stopwatch.StartNew();
        telemetry.InitializeAsync().GetAwaiter().GetResult();
        initSw.Stop();

        Thread.Sleep(250);
        _ = telemetry.Sample(false);

        var warmSw = System.Diagnostics.Stopwatch.StartNew();
        var snap = telemetry.Sample(false);
        warmSw.Stop();

        Console.Error.WriteLine($"[Benchmark] initMs={initSw.ElapsedMilliseconds}, warmSampleMs={warmSw.ElapsedMilliseconds}");
        Console.WriteLine(JsonSerializer.Serialize(snap, JsonOptions));
    }
}

internal static class FlyoutEntryPoint
{
    private const string FlyoutMutexName = @"Local\MonitorDock_Flyout_v1";

    /// <summary>
    /// Isolated in a separate non-inlined method so WPF assemblies are never loaded in daemon mode.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run(bool waitForPrevious = false)
    {
        Mutex? mutex = null;
        bool createdNew = false;

        int attempts = waitForPrevious ? 15 : 1;
        for (int i = 0; i < attempts; i++)
        {
            mutex?.Dispose();
            mutex = new Mutex(true, FlyoutMutexName, out createdNew);
            if (createdNew) break;
            if (waitForPrevious && i + 1 < attempts)
            {
                Thread.Sleep(100);
            }
        }

        using (mutex)
        {
            if (!createdNew)
            {
                if (EventWaitHandle.TryOpenExisting(TrayDaemonContext.FlyoutCloseEventName, out var existingEvt))
                {
                    using (existingEvt)
                    {
                        existingEvt.Set();
                    }
                }
                return;
            }

            var app = new App();
            app.InitializeComponent();
            app.Run();
        }
    }
}

public partial class App : System.Windows.Application
{
    private EventWaitHandle? _closeSignal;
    private RegisteredWaitHandle? _closeWaitRegistration;

    static App()
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(e);

        var quickStatus = await IpcPipeClient.TrySendAsync(new IpcCommandRequest { Action = "quick-status" }, 900);

        var window = new FlyoutWindow(quickStatus?.Status);
        MainWindow = window;
        window.Closed += (_, _) => Shutdown();

        RegisterCloseSignal();
        window.ShowAnchored();
    }

    private void RegisterCloseSignal()
    {
        try
        {
            _closeSignal = new EventWaitHandle(false, EventResetMode.AutoReset, TrayDaemonContext.FlyoutCloseEventName);
            _closeWaitRegistration = ThreadPool.RegisterWaitForSingleObject(
                _closeSignal,
                (_, _) => Dispatcher.BeginInvoke(() => Shutdown()),
                null,
                Timeout.Infinite,
                executeOnlyOnce: true);
        }
        catch
        {
            // Ignore cross-session handle errors; window still closes cleanly on Deactivated/Escape.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _closeWaitRegistration?.Unregister(null);
            _closeSignal?.Dispose();
        }
        catch
        {
            // Ignore cleanup errors on exit.
        }

        base.OnExit(e);
    }
}
