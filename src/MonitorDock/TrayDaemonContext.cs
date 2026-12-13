using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using MonitorDock.Core.Models;
using MonitorDock.Core.Services;
using MonitorDock.Helpers;
using WinForms = System.Windows.Forms;

namespace MonitorDock;

/// <summary>
/// Pure WinForms background daemon owning tray icon, global hotkeys, IPC server,
/// Windows power mode switching, Auto Game Boost, and display services without loading WPF.
/// </summary>
public sealed class TrayDaemonContext : WinForms.ApplicationContext
{
    public const string SingleInstanceMutexName = @"Local\MonitorDock_SingleInstance_v1";
    public const string FlyoutCloseEventName = @"Local\MonitorDock_FlyoutClose_v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SynchronizationContext _uiContext;
    private readonly bool _startMinimized;

    private WinForms.NotifyIcon? _trayIcon;
    private WinForms.ToolStripMenuItem? _startupMenuItem;
    private WinForms.ToolStripMenuItem? _nightModeMenuItem;
    private WinForms.ToolStripMenuItem? _darkModeMenuItem;
    private WinForms.ToolStripMenuItem? _presetsMenuItem;
    private WinForms.ToolStripMenuItem? _perfMenuItem;
    private WinForms.ToolStripMenuItem? _perfEcoMenuItem;
    private WinForms.ToolStripMenuItem? _perfBalancedMenuItem;
    private WinForms.ToolStripMenuItem? _perfGamingMenuItem;
    private WinForms.ToolStripMenuItem? _perfUltraMenuItem;
    private WinForms.ToolStripMenuItem? _autoBoostMenuItem;

    private SettingsService _settingsService = null!;
    private DisplayModeService _displayModeService = null!;
    private MonitorManager _monitorManager = null!;
    private GammaNightModeService _nightModeService = null!;
    private WindowsThemeService _themeService = null!;
    private RgbDiagnosticsService _rgbDiagnosticsService = null!;
    private PluginService _pluginService = null!;
    private PowerModeService _powerModeService = null!;
    private AutoGameBoostService _autoGameBoostService = null!;
    private CommandDispatcher _dispatcher = null!;
    private GlobalHotkeyHost _hotkeyHost = null!;
    private LocalHttpBridge _httpBridge = null!;
    private HardwareTelemetryService _hardwareTelemetry = null!;
    private WinFormsOverlayForm? _overlayForm;

    private Process? _flyoutProcess;
    private DateTime _lastFlyoutClosedUtc = DateTime.MinValue;
    private CancellationTokenSource? _pipeCts;
    private readonly object _refreshLock = new();
    private CancellationTokenSource? _monitorRefreshCts;
    private System.Drawing.Icon? _dayIcon;
    private System.Drawing.Icon? _nightIcon;
    private bool _cleanedUp;

    public TrayDaemonContext(bool startMinimized)
    {
        _startMinimized = startMinimized;
        _uiContext = SynchronizationContext.Current ?? new WinForms.WindowsFormsSynchronizationContext();

        InitializeServices();
        SetupTrayIcon();

        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _ = InitializeAsync();
    }

    private void InitializeServices()
    {
        _settingsService = new SettingsService();
        _displayModeService = new DisplayModeService();
        _monitorManager = new MonitorManager(_displayModeService);
        _nightModeService = new GammaNightModeService();
        _themeService = new WindowsThemeService();
        _rgbDiagnosticsService = new RgbDiagnosticsService();
        _pluginService = new PluginService(_settingsService);
        _powerModeService = new PowerModeService();
        _autoGameBoostService = new AutoGameBoostService(_powerModeService, _settingsService);
        _hardwareTelemetry = new HardwareTelemetryService();
        _hardwareTelemetry.JetCoolAutoCompleted += _ => JetSoundPlayer.PlaySpoolDown();

        _dispatcher = new CommandDispatcher(
            _monitorManager,
            _nightModeService,
            _displayModeService,
            _themeService,
            _settingsService,
            _pluginService,
            _rgbDiagnosticsService,
            _powerModeService,
            _autoGameBoostService,
            includeStorage => _hardwareTelemetry.Sample(includeStorage),
            HandleJetCool);

        _nightModeService.FallbackStateChanged += (nightOn, kelvin, dim, usedFallback) =>
        {
            PostToUi(() =>
            {
                if (usedFallback)
                {
                    _overlayForm ??= new WinFormsOverlayForm();
                    _overlayForm.UpdateOverlay(true, nightOn, kelvin, dim);
                }
                else
                {
                    _overlayForm?.UpdateOverlay(false, nightOn, kelvin, dim);
                }
                UpdateTrayIconVisual();
            });
        };

        _httpBridge = new LocalHttpBridge(_dispatcher);
        if (_settingsService.Current.EnableLocalHttpApi)
        {
            _httpBridge.Start(_settingsService.Current.LocalHttpPort);
        }

        _hotkeyHost = new GlobalHotkeyHost();
        _hotkeyHost.ToggleFlyoutPressed += () => PostToUi(() => ToggleFlyout(fromTrayClick: false));
        _hotkeyHost.BrightnessUpPressed += async () => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "brightness", StringArg = "+10" });
        _hotkeyHost.BrightnessDownPressed += async () => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "brightness", StringArg = "-10" });
        _hotkeyHost.ToggleNightModePressed += async () => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "nightmode", StringArg = "toggle" });
        _hotkeyHost.ToggleGamingModePressed += async () => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "perf", StringArg = "toggle" });
        _hotkeyHost.SetEnabled(_settingsService.Current.EnableGlobalHotkeys);

        _powerModeService.ProfileChanged += _ => PostToUi(UpdateTrayTooltip);
        _autoGameBoostService.BoostStateChanged += () => PostToUi(UpdateTrayTooltip);

        _dispatcher.StateChanged += () => PostToUi(() =>
        {
            UpdateTrayIconVisual();
            UpdateTrayTooltip();
        });
        _dispatcher.ToggleUiRequested += () => PostToUi(() => ToggleFlyout(fromTrayClick: false));
        _dispatcher.HotkeysChanged += enabled => PostToUi(() => _hotkeyHost.SetEnabled(enabled));
        _dispatcher.HttpApiChanged += enabled => PostToUi(() =>
        {
            if (enabled)
            {
                _httpBridge.Start(_settingsService.Current.LocalHttpPort);
            }
            else
            {
                _httpBridge.Stop();
            }
        });
        _dispatcher.QuitRequested += () => PostToUi(ExitThread);
    }

    private (bool Success, string Message, HardwareSnapshot? Snapshot) HandleJetCool(string actionArg, int? duration)
    {
        string cmd = (actionArg ?? "toggle").Trim().ToLowerInvariant();
        int seconds = duration ?? HardwareTelemetryService.DefaultJetCoolSeconds;

        switch (cmd)
        {
            case "start":
            case "on":
            {
                var r = _hardwareTelemetry.StartJetCool(seconds);
                if (r.Active) JetSoundPlayer.PlaySpoolUp();
                return (true, r.Message, _hardwareTelemetry.Sample(false));
            }
            case "stop":
            case "off":
            {
                var r = _hardwareTelemetry.StopJetCool();
                if (r.WasActive) JetSoundPlayer.PlaySpoolDown();
                return (true, r.Message, _hardwareTelemetry.Sample(false));
            }
            default:
            {
                var r = _hardwareTelemetry.ToggleJetCool(seconds);
                if (r.Active)
                {
                    JetSoundPlayer.PlaySpoolUp();
                }
                else
                {
                    JetSoundPlayer.PlaySpoolDown();
                }
                return (true, r.Message, _hardwareTelemetry.Sample(false));
            }
        }
    }

    private async Task InitializeAsync()
    {
        await _monitorManager.RefreshMonitorsAsync();
        if (_monitorManager.HasIncompleteDdcDiscovery)
        {
            ScheduleMonitorRefresh(2500);
        }
        _nightModeService.CaptureOriginalRamps(_monitorManager.Monitors.Select(m => m.DeviceName));

        if (_settingsService.Current.NightModeEnabled ||
            _settingsService.Current.ExtraDimPercent > 0 ||
            _settingsService.Current.VirtualBrightness < 80)
        {
            _nightModeService.Apply(
                _settingsService.Current.NightModeEnabled,
                _settingsService.Current.NightModeKelvin,
                _settingsService.Current.ExtraDimPercent,
                _monitorManager.Monitors.Select(m => m.DeviceName),
                brightnessPercent: _settingsService.Current.VirtualBrightness);
        }

        _ = EnsureTrayIconPromotedAsync();
        StartIpcServer();
        _autoGameBoostService.Start();
        UpdateTrayTooltip();
        await _hardwareTelemetry.InitializeAsync();

        if (!_startMinimized)
        {
            ShowFlyout();
        }
        else
        {
            MemoryTrimmer.ScheduleTrim(2000);
        }
    }

    private void PostToUi(Action action)
    {
        if (_cleanedUp) return;
        _uiContext.Post(_ =>
        {
            if (!_cleanedUp)
            {
                action();
            }
        }, null);
    }

    private void SetupTrayIcon()
    {
        _dayIcon = TrayIconFactory.CreateMonitorSunIcon(false);
        _nightIcon = TrayIconFactory.CreateMonitorSunIcon(true);

        var menu = new WinForms.ContextMenuStrip();
        menu.Opening += (_, _) => RefreshTrayMenuState();

        var openItem = new WinForms.ToolStripMenuItem("Open MonitorDock");
        openItem.Font = new System.Drawing.Font(openItem.Font, System.Drawing.FontStyle.Bold);
        openItem.Click += (_, _) => ShowFlyout();

        _perfMenuItem = new WinForms.ToolStripMenuItem("Performance Mode");
        _perfEcoMenuItem = new WinForms.ToolStripMenuItem("Eco (Power Saver)");
        _perfEcoMenuItem.Click += async (_, _) => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "perf", StringArg = "eco" });
        _perfBalancedMenuItem = new WinForms.ToolStripMenuItem("Balanced");
        _perfBalancedMenuItem.Click += async (_, _) => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "perf", StringArg = "balanced" });
        _perfGamingMenuItem = new WinForms.ToolStripMenuItem("Gaming (High Perf)");
        _perfGamingMenuItem.Click += async (_, _) => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "perf", StringArg = "gaming" });
        _perfUltraMenuItem = new WinForms.ToolStripMenuItem("Ultra (Ultimate)");
        _perfUltraMenuItem.Click += async (_, _) => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "perf", StringArg = "ultra" });
        _autoBoostMenuItem = new WinForms.ToolStripMenuItem("Auto Game Boost") { CheckOnClick = false };
        _autoBoostMenuItem.Click += async (_, _) => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "autoboost", StringArg = "toggle" });
        _perfMenuItem.DropDownItems.AddRange([
            _perfEcoMenuItem,
            _perfBalancedMenuItem,
            _perfGamingMenuItem,
            _perfUltraMenuItem,
            new WinForms.ToolStripSeparator(),
            _autoBoostMenuItem
        ]);

        _presetsMenuItem = new WinForms.ToolStripMenuItem("Display Modes");
        _nightModeMenuItem = new WinForms.ToolStripMenuItem("Night Mode") { CheckOnClick = false };
        _nightModeMenuItem.Click += async (_, _) => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "nightmode", StringArg = "toggle" });

        _darkModeMenuItem = new WinForms.ToolStripMenuItem("Windows Dark Mode") { CheckOnClick = false };
        _darkModeMenuItem.Click += async (_, _) => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "darkmode", StringArg = "toggle" });

        var sleepItem = new WinForms.ToolStripMenuItem("Sleep Display");
        sleepItem.Click += async (_, _) => await _displayModeService.SleepDisplaysAsync(250);

        var refreshItem = new WinForms.ToolStripMenuItem("Refresh Monitors");
        refreshItem.Click += async (_, _) => await _dispatcher.ExecuteAsync(new IpcCommandRequest { Action = "refresh" });

        var pluginsItem = new WinForms.ToolStripMenuItem("Open Plugins Folder");
        pluginsItem.Click += (_, _) => OpenPluginsFolder();

        _startupMenuItem = new WinForms.ToolStripMenuItem("Start with Windows") { CheckOnClick = false };
        _startupMenuItem.Click += (_, _) =>
        {
            bool next = !_settingsService.IsStartWithWindowsEnabled();
            string exePath = Environment.ProcessPath ?? AppContext.BaseDirectory;
            _settingsService.SetStartWithWindows(next, exePath);
        };

        var exitItem = new WinForms.ToolStripMenuItem("Exit MonitorDock");
        exitItem.Click += (_, _) => ExitThread();

        menu.Items.AddRange([
            openItem,
            new WinForms.ToolStripSeparator(),
            _perfMenuItem,
            _presetsMenuItem,
            _nightModeMenuItem,
            _darkModeMenuItem,
            sleepItem,
            new WinForms.ToolStripSeparator(),
            refreshItem,
            pluginsItem,
            _startupMenuItem,
            new WinForms.ToolStripSeparator(),
            exitItem
        ]);

        _trayIcon = new WinForms.NotifyIcon
        {
            Text = "MonitorDock — Display & Performance",
            Icon = _nightModeService.NightModeEnabled ? _nightIcon : _dayIcon,
            ContextMenuStrip = menu,
            Visible = true
        };

        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left)
            {
                ToggleFlyout(fromTrayClick: true);
            }
        };
    }

    private void ShowFlyout()
    {
        if (_flyoutProcess is { HasExited: false })
        {
            return;
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            exePath = Path.Combine(AppContext.BaseDirectory, "MonitorDock.exe");
        }

        try
        {
            var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--flyout",
                    WorkingDirectory = AppContext.BaseDirectory,
                    UseShellExecute = false
                },
                EnableRaisingEvents = true
            };
            proc.Exited += (_, _) =>
            {
                _lastFlyoutClosedUtc = DateTime.UtcNow;
                PostToUi(() =>
                {
                    if (ReferenceEquals(_flyoutProcess, proc))
                    {
                        _flyoutProcess.Dispose();
                        _flyoutProcess = null;
                    }
                    MemoryTrimmer.ScheduleTrim(800);
                });
            };
            proc.Start();
            _flyoutProcess = proc;
        }
        catch
        {
            // Ignore transient spawn error.
        }
    }

    private void CloseFlyout()
    {
        if (_flyoutProcess is not { HasExited: false })
        {
            return;
        }

        try
        {
            if (EventWaitHandle.TryOpenExisting(FlyoutCloseEventName, out var evt))
            {
                using (evt)
                {
                    evt.Set();
                }
                return;
            }
        }
        catch
        {
            // Fallback below.
        }

        try
        {
            _flyoutProcess.CloseMainWindow();
        }
        catch
        {
            // Ignore.
        }
    }

    private void ToggleFlyout(bool fromTrayClick)
    {
        if (_flyoutProcess is { HasExited: false })
        {
            CloseFlyout();
            return;
        }

        if (fromTrayClick && (DateTime.UtcNow - _lastFlyoutClosedUtc).TotalMilliseconds < 350)
        {
            return;
        }

        ShowFlyout();
    }

    private void OpenPluginsFolder()
    {
        string dir = Directory.Exists(_pluginService.AppPluginsDirectory)
            ? _pluginService.AppPluginsDirectory
            : _pluginService.UserPluginsDirectory;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void RefreshTrayMenuState()
    {
        if (_nightModeMenuItem is not null)
        {
            _nightModeMenuItem.Checked = _nightModeService.NightModeEnabled;
            _nightModeMenuItem.Text = _nightModeService.NightModeEnabled
                ? $"Night Mode ({_nightModeService.Kelvin}K)"
                : "Night Mode";
        }

        if (_darkModeMenuItem is not null)
        {
            _darkModeMenuItem.Checked = _themeService.IsDarkModeEnabled();
        }

        if (_startupMenuItem is not null)
        {
            _startupMenuItem.Checked = _settingsService.IsStartWithWindowsEnabled();
        }

        if (_presetsMenuItem is not null)
        {
            _presetsMenuItem.DropDownItems.Clear();
            foreach (var preset in _settingsService.GetAllPresets())
            {
                var pItem = new WinForms.ToolStripMenuItem(preset.Name);
                pItem.Click += async (_, _) => await _dispatcher.ApplyPresetAsync(preset, _settingsService.Current.LastSelectedMonitorId);
                _presetsMenuItem.DropDownItems.Add(pItem);
            }
        }

        var (profile, _, _) = _powerModeService.GetCurrentProfile();
        if (_perfMenuItem is not null)
        {
            _perfMenuItem.Text = $"Performance ({PowerModeService.GetDisplayLabel(profile)})";
        }
        if (_perfEcoMenuItem is not null) _perfEcoMenuItem.Checked = profile == PerformanceProfile.Eco;
        if (_perfBalancedMenuItem is not null) _perfBalancedMenuItem.Checked = profile == PerformanceProfile.Balanced;
        if (_perfGamingMenuItem is not null) _perfGamingMenuItem.Checked = profile == PerformanceProfile.Gaming;
        if (_perfUltraMenuItem is not null) _perfUltraMenuItem.Checked = profile == PerformanceProfile.Ultra;
        if (_autoBoostMenuItem is not null)
        {
            _autoBoostMenuItem.Checked = _settingsService.Current.AutoGameBoostEnabled;
            _autoBoostMenuItem.Text = $"Auto Game Boost (→ {_settingsService.Current.AutoBoostTargetMode})";
        }
    }

    private void UpdateTrayIconVisual()
    {
        if (_trayIcon is null) return;
        _trayIcon.Icon = _nightModeService.NightModeEnabled ? _nightIcon : _dayIcon;
    }

    private void UpdateTrayTooltip()
    {
        if (_trayIcon is null) return;
        var (profile, _, _) = _powerModeService.GetCurrentProfile();
        string modeLabel = PowerModeService.GetDisplayLabel(profile);
        string text = _autoGameBoostService.IsBoostActive && !string.IsNullOrWhiteSpace(_autoGameBoostService.ActiveGameName)
            ? $"MonitorDock — {modeLabel} (Auto: {_autoGameBoostService.ActiveGameName})"
            : $"MonitorDock — {modeLabel}";

        if (text.Length > 63)
        {
            text = text[..63];
        }
        _trayIcon.Text = text;
    }

    private static async Task EnsureTrayIconPromotedAsync()
    {
        try
        {
            const string notifyRootPath = @"Control Panel\NotifyIconSettings";
            for (int attempt = 0; attempt < 12; attempt++)
            {
                await Task.Delay(500).ConfigureAwait(false);
                using var root = Registry.CurrentUser.OpenSubKey(notifyRootPath, writable: false);
                if (root is null) continue;

                bool foundAny = false;
                foreach (string subName in root.GetSubKeyNames())
                {
                    using var sub = root.OpenSubKey(subName, writable: true);
                    if (sub is null) continue;

                    string? exe = sub.GetValue("ExecutablePath") as string;
                    if (string.IsNullOrWhiteSpace(exe) ||
                        !exe.EndsWith(@"\MonitorDock.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    foundAny = true;
                    if (sub.GetValue("IsPromoted") is null)
                    {
                        sub.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                    }
                }

                if (foundAny)
                {
                    break;
                }
            }
        }
        catch
        {
            // Non-critical Windows shell convenience; ignore errors.
        }
    }

    private void StartIpcServer()
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;

        var pipeSecurity = new PipeSecurity();
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = NamedPipeServerStreamAcl.Create(
                        IpcPipeClient.PipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,
                        inBufferSize: 0,
                        outBufferSize: 0,
                        pipeSecurity);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                    using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                    using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        var request = JsonSerializer.Deserialize<IpcCommandRequest>(line, JsonOptions);
                        var response = request is not null
                            ? await _dispatcher.ExecuteAsync(request, ct).ConfigureAwait(false)
                            : new IpcCommandResponse { Success = false, Message = "Invalid IPC JSON." };

                        await writer.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions)).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
            }
        }, ct);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        ScheduleMonitorRefresh(1500);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            ScheduleMonitorRefresh(2500);
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect)
        {
            ScheduleMonitorRefresh(2000);
        }
    }

    private void ScheduleMonitorRefresh(int delayMs)
    {
        if (_cleanedUp) return;

        CancellationTokenSource cts;
        lock (_refreshLock)
        {
            _monitorRefreshCts?.Cancel();
            _monitorRefreshCts?.Dispose();
            cts = new CancellationTokenSource();
            _monitorRefreshCts = cts;
        }

        CancellationToken ct = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
                await _monitorManager.RefreshMonitorsAsync(ct).ConfigureAwait(false);
                if (_monitorManager.HasIncompleteDdcDiscovery)
                {
                    await Task.Delay(3000, ct).ConfigureAwait(false);
                    await _monitorManager.RefreshMonitorsAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer display/power/session event or shutdown.
            }
            catch
            {
                // Ignore transient wake/driver errors in background refresh.
            }
        }, ct);
    }

    private void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        CleanupBeforeExit();
    }

    protected override void ExitThreadCore()
    {
        CleanupBeforeExit();
        base.ExitThreadCore();
    }

    private void CleanupBeforeExit()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;

        try
        {
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;

            lock (_refreshLock)
            {
                _monitorRefreshCts?.Cancel();
                _monitorRefreshCts?.Dispose();
                _monitorRefreshCts = null;
            }

            CloseFlyout();
            _pipeCts?.Cancel();
            _autoGameBoostService?.Dispose();
            JetSoundPlayer.Stop();
            _hardwareTelemetry?.Dispose();
            _httpBridge?.Dispose();
            _hotkeyHost?.Dispose();
            _nightModeService?.RestoreOriginal();
            _overlayForm?.Close();
            _overlayForm?.Dispose();

            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            _dayIcon?.Dispose();
            _nightIcon?.Dispose();
            _monitorManager?.Dispose();
            _flyoutProcess?.Dispose();
        }
        catch
        {
            // Ensure clean process shutdown.
        }
    }
}
