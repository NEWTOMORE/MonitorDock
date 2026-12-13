using System.Text.Json;
using MonitorDock.Core.Models;
using MonitorDock.Core.Services;

namespace MonitorDock.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        bool jsonOutput = false;
        string? monitorId = null;
        var positional = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--json" or "-j")
            {
                jsonOutput = true;
            }
            else if (arg is "--monitor" or "-m")
            {
                if (i + 1 >= args.Length)
                {
                    Console.Error.WriteLine("Missing argument after --monitor.");
                    return 2;
                }
                monitorId = args[++i];
            }
            else
            {
                positional.Add(arg);
            }
        }

        if (positional.Count == 0)
        {
            PrintUsage();
            return 0;
        }

        IpcCommandRequest? request = BuildRequest(positional, monitorId, out string? parseError);
        if (request is null)
        {
            Console.Error.WriteLine(parseError ?? "Invalid arguments.");
            return 2;
        }

        // Prefer forwarding to running MonitorDock tray instance so UI & settings stay live-synced.
        var response = await IpcPipeClient.TrySendAsync(request, 350);
        bool viaIpc = response is not null;

        if (response is null)
        {
            response = await ExecuteStandaloneAsync(request);
        }

        if (jsonOutput ||
            request.Action is "status" or "rgb-check" ||
            (request.Action is "perf" or "performance" && string.Equals(request.StringArg, "status", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                viaIpc,
                response.Success,
                response.Message,
                response.Status,
                response.RgbDiagnostics
            }, JsonOptions));
        }
        else
        {
            Console.WriteLine(response.Message);
        }

        return response.Success ? 0 : 1;
    }

    private static IpcCommandRequest? BuildRequest(List<string> args, string? monitorId, out string? error)
    {
        error = null;
        string cmd = args[0].Trim().ToLowerInvariant();
        string? arg1 = args.Count > 1 ? args[1] : null;
        string? arg2 = args.Count > 2 ? args[2] : null;
        string? arg3 = args.Count > 3 ? args[3] : null;

        switch (cmd)
        {
            case "status":
            case "refresh":
            case "toggle-ui":
            case "quit":
            case "rgb-check":
            case "reset-luminance":
            case "reset-color":
                return new IpcCommandRequest { Action = cmd, MonitorId = monitorId };

            case "brightness":
            case "contrast":
                if (string.IsNullOrWhiteSpace(arg1))
                {
                    error = $"Usage: mdock {cmd} <0-100|+N|-N>";
                    return null;
                }
                return new IpcCommandRequest { Action = cmd, MonitorId = monitorId, StringArg = arg1 };

            case "nightmode":
            case "night":
                return new IpcCommandRequest
                {
                    Action = "nightmode",
                    MonitorId = monitorId,
                    StringArg = arg1 ?? "toggle",
                    Value = int.TryParse(arg2, out int k) ? k : null
                };

            case "extradim":
                if (string.IsNullOrWhiteSpace(arg1))
                {
                    error = "Usage: mdock extradim <0-65>";
                    return null;
                }
                return new IpcCommandRequest { Action = "extradim", MonitorId = monitorId, StringArg = arg1 };

            case "darkmode":
            case "dark":
                return new IpcCommandRequest
                {
                    Action = "darkmode",
                    MonitorId = monitorId,
                    StringArg = arg1 ?? "toggle"
                };

            case "autocontrast":
                return new IpcCommandRequest
                {
                    Action = "autocontrast",
                    MonitorId = monitorId,
                    StringArg = arg1 ?? "toggle"
                };

            case "colorpreset":
                if (string.IsNullOrWhiteSpace(arg1))
                {
                    error = "Usage: mdock colorpreset <warm|standard|cool|user|0xXX>";
                    return null;
                }
                return new IpcCommandRequest { Action = "colorpreset", MonitorId = monitorId, StringArg = arg1 };

            case "rgb":
                if (!int.TryParse(arg1, out int r) || !int.TryParse(arg2, out int g) || !int.TryParse(arg3, out int b))
                {
                    error = "Usage: mdock rgb <red 0-100> <green 0-100> <blue 0-100>";
                    return null;
                }
                return new IpcCommandRequest { Action = "rgb", MonitorId = monitorId, Red = r, Green = g, Blue = b };

            case "input":
                if (string.IsNullOrWhiteSpace(arg1))
                {
                    error = "Usage: mdock input <hdmi|vga|dp|0xXX>";
                    return null;
                }
                return new IpcCommandRequest { Action = "input", MonitorId = monitorId, StringArg = arg1 };

            case "hz":
                if (string.IsNullOrWhiteSpace(arg1))
                {
                    error = "Usage: mdock hz <refresh_rate>";
                    return null;
                }
                return new IpcCommandRequest { Action = "hz", MonitorId = monitorId, StringArg = arg1 };

            case "power":
                return new IpcCommandRequest { Action = "power", MonitorId = monitorId, StringArg = arg1 ?? "sleep" };

            case "perf":
            case "performance":
                return new IpcCommandRequest { Action = "perf", MonitorId = monitorId, StringArg = arg1 ?? "status" };

            case "autoboost":
                return new IpcCommandRequest { Action = "autoboost", MonitorId = monitorId, StringArg = arg1 ?? "toggle" };

            case "preset":
            case "mode":
                if (string.IsNullOrWhiteSpace(arg1))
                {
                    error = "Usage: mdock mode <Daylight|Work|Gaming|Cinema|Reading|Night|Midnight|CustomName>";
                    return null;
                }
                return new IpcCommandRequest { Action = "mode", MonitorId = monitorId, StringArg = string.Join(" ", args.Skip(1)) };

            case "vcp":
                if (string.IsNullOrWhiteSpace(arg1))
                {
                    error = "Usage: mdock vcp <0xCode> [value]";
                    return null;
                }
                return new IpcCommandRequest
                {
                    Action = "vcp",
                    MonitorId = monitorId,
                    StringArg = arg1,
                    Value = int.TryParse(arg2, out int vcpVal) ? vcpVal : null
                };

            default:
                error = $"Unknown command '{cmd}'. Run 'mdock --help' for usage.";
                return null;
        }
    }

    private static async Task<IpcCommandResponse> ExecuteStandaloneAsync(IpcCommandRequest request)
    {
        var settings = new SettingsService();
        var displayMode = new DisplayModeService();
        using var monitorManager = new MonitorManager(displayMode);
        var nightMode = new GammaNightModeService();
        var theme = new WindowsThemeService();
        var rgbDiag = new RgbDiagnosticsService();
        var plugins = new PluginService(settings);
        var powerMode = new PowerModeService();

        await monitorManager.RefreshMonitorsAsync();
        nightMode.CaptureOriginalRamps(monitorManager.Monitors.Select(m => m.DeviceName));

        var dispatcher = new CommandDispatcher(
            monitorManager,
            nightMode,
            displayMode,
            theme,
            settings,
            plugins,
            rgbDiag,
            powerMode);

        return await dispatcher.ExecuteAsync(request);
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
MonitorDock CLI (mdock) — Control monitor hardware, night mode, Windows theme, and presets.

Usage:
  mdock status [--json]                  Show monitors, VCP state, night mode, theme, and RGB diagnostics
  mdock brightness <0-100|+N|-N>         Set or step hybrid brightness + auto contrast
  mdock contrast <0-100|+N|-N>           Set manual hardware contrast (VCP 0x12)
  mdock autocontrast <on|off|toggle>     Toggle automatic contrast scaling
  mdock nightmode <on|off|toggle> [K]    Toggle software night mode (1900-6500K)
  mdock extradim <0-65>                  Set extra software dimming percent
  mdock darkmode <on|off|toggle>         Toggle Windows 11 Dark / Light mode
  mdock colorpreset <warm|standard|cool|user|0xXX>
  mdock rgb <r> <g> <b>                  Set hardware RGB gain (0-100)
  mdock input <hdmi|vga|dp|0xXX>         Switch monitor input source (VCP 0x60)
  mdock hz <rate>                        Switch monitor refresh rate (e.g. 60, 75, 100)
  mdock power <sleep|standby|off|on>     Sleep display or change VCP 0xD6 power mode
  mdock perf <eco|balanced|gaming|ultra|toggle|status>  Switch or inspect PC performance mode
  mdock autoboost <on|off|toggle|gaming|ultra>          Configure automatic game boost
  mdock mode <name>                      Apply display mode (Daylight, Work, Gaming, Cinema, Reading, Night, Midnight)
  mdock preset <name>                    Alias for mdock mode <name>
  mdock vcp <0xCode> [value]             Read or write any raw DDC/CI VCP code
  mdock rgb-check                        Scan motherboard & USB RGB lighting hardware
  mdock toggle-ui                        Show/hide the MonitorDock tray flyout

Options:
  --monitor, -m <id|name|index>          Target a specific monitor
  --json, -j                             Force JSON output
""");
    }
}
