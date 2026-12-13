using MonitorDock.Core.Models;

namespace MonitorDock.Core.Services;

/// <summary>
/// Unified command handler shared across the tray UI, Named Pipe IPC server, CLI, and optional local HTTP bridge.
/// </summary>
public sealed class CommandDispatcher
{
    private readonly MonitorManager _monitorManager;
    private readonly GammaNightModeService _nightModeService;
    private readonly DisplayModeService _displayModeService;
    private readonly WindowsThemeService _themeService;
    private readonly SettingsService _settingsService;
    private readonly PluginService _pluginService;
    private readonly RgbDiagnosticsService _rgbDiagnosticsService;
    private readonly PowerModeService _powerModeService;
    private readonly AutoGameBoostService? _autoGameBoostService;
    private readonly Func<bool, HardwareSnapshot?>? _hardwareSampler;
    private readonly Func<string, int?, (bool Success, string Message, HardwareSnapshot? Snapshot)>? _jetCoolHandler;

    public event Action? StateChanged;
    public event Action? ToggleUiRequested;
    public event Action? QuitRequested;
    public event Action<bool>? HotkeysChanged;
    public event Action<bool>? HttpApiChanged;

    public CommandDispatcher(
        MonitorManager monitorManager,
        GammaNightModeService nightModeService,
        DisplayModeService displayModeService,
        WindowsThemeService themeService,
        SettingsService settingsService,
        PluginService pluginService,
        RgbDiagnosticsService rgbDiagnosticsService,
        PowerModeService? powerModeService = null,
        AutoGameBoostService? autoGameBoostService = null,
        Func<bool, HardwareSnapshot?>? hardwareSampler = null,
        Func<string, int?, (bool Success, string Message, HardwareSnapshot? Snapshot)>? jetCoolHandler = null)
    {
        _monitorManager = monitorManager;
        _nightModeService = nightModeService;
        _displayModeService = displayModeService;
        _themeService = themeService;
        _settingsService = settingsService;
        _pluginService = pluginService;
        _rgbDiagnosticsService = rgbDiagnosticsService;
        _powerModeService = powerModeService ?? new PowerModeService();
        _autoGameBoostService = autoGameBoostService;
        _hardwareSampler = hardwareSampler;
        _jetCoolHandler = jetCoolHandler;
    }

    public async Task<IpcCommandResponse> ExecuteAsync(IpcCommandRequest request, CancellationToken cancellationToken = default)
    {
        string action = (request.Action ?? "status").Trim().ToLowerInvariant();
        try
        {
            switch (action)
            {
                case "status":
                    return new IpcCommandResponse
                    {
                        Success = true,
                        Message = "OK",
                        Status = BuildStatus(includeRgbDiagnostics: true)
                    };

                case "quick-status":
                    var quick = BuildStatus(includeRgbDiagnostics: false);
                    if (string.Equals(_settingsService.Current.LastActiveTab, "Hardware", StringComparison.OrdinalIgnoreCase))
                    {
                        quick.Hardware = _hardwareSampler?.Invoke(false);
                    }
                    return new IpcCommandResponse
                    {
                        Success = true,
                        Message = "OK",
                        Status = quick
                    };

                case "hw-sample":
                    return new IpcCommandResponse
                    {
                        Success = true,
                        Message = "OK",
                        Status = new MonitorDockStatus
                        {
                            Hardware = _hardwareSampler?.Invoke(request.BoolArg == true),
                            Performance = BuildPerformanceStatus()
                        }
                    };

                case "jet-cool":
                case "jetcool":
                    if (_jetCoolHandler is null)
                    {
                        return Fail("Jet Cool is only available when MonitorDock daemon is running.");
                    }

                    var (jetOk, jetMsg, jetSnap) = _jetCoolHandler(request.StringArg ?? "toggle", request.Value);
                    return new IpcCommandResponse
                    {
                        Success = jetOk,
                        Message = jetMsg,
                        Status = new MonitorDockStatus
                        {
                            Hardware = jetSnap,
                            Performance = BuildPerformanceStatus()
                        }
                    };

                case "refresh":
                    await _monitorManager.RefreshMonitorsAsync(cancellationToken).ConfigureAwait(false);
                    NotifyStateChanged();
                    return Ok("Monitors refreshed.");

                case "toggle-ui":
                    ToggleUiRequested?.Invoke();
                    return new IpcCommandResponse { Success = true, Message = "Toggled UI." };

                case "quit":
                    QuitRequested?.Invoke();
                    return new IpcCommandResponse { Success = true, Message = "MonitorDock shutting down." };

                case "rgb-check":
                    return new IpcCommandResponse
                    {
                        Success = true,
                        Message = "RGB diagnostics complete.",
                        RgbDiagnostics = _rgbDiagnosticsService.Inspect()
                    };

                case "brightness":
                    return await HandleBrightnessAsync(request, cancellationToken).ConfigureAwait(false);

                case "contrast":
                    return await HandleSimpleVcpAsync(request, 0x12, "Contrast", 0, 100, cancellationToken).ConfigureAwait(false);

                case "autocontrast":
                    return await HandleAutoContrastAsync(request, cancellationToken).ConfigureAwait(false);

                case "colorpreset":
                    return await HandleColorPresetAsync(request, cancellationToken).ConfigureAwait(false);

                case "rgb":
                    return await HandleRgbGainAsync(request, cancellationToken).ConfigureAwait(false);

                case "input":
                    return await HandleInputAsync(request, cancellationToken).ConfigureAwait(false);

                case "power":
                    return await HandlePowerAsync(request, cancellationToken).ConfigureAwait(false);

                case "vcp":
                    return await HandleRawVcpAsync(request, cancellationToken).ConfigureAwait(false);

                case "hz":
                    return await HandleRefreshRateAsync(request, cancellationToken).ConfigureAwait(false);

                case "nightmode":
                    return HandleNightMode(request);

                case "extradim":
                    return HandleExtraDim(request);

                case "darkmode":
                    return HandleDarkMode(request);

                case "preset":
                case "mode":
                    return await HandlePresetAsync(request, cancellationToken).ConfigureAwait(false);

                case "reset-luminance":
                    return await HandleResetAsync(request.MonitorId, 0x05, "brightness/contrast", cancellationToken).ConfigureAwait(false);

                case "reset-color":
                    return await HandleResetAsync(request.MonitorId, 0x08, "color", cancellationToken).ConfigureAwait(false);

                case "perf":
                case "performance":
                    return HandlePerformance(request);

                case "autoboost":
                    return HandleAutoBoost(request);

                case "hotkeys":
                    return HandleHotkeys(request);

                case "httpapi":
                    return HandleHttpApi(request);

                case "startup":
                    return HandleStartup(request);

                case "reload-plugins":
                    _pluginService.Reload();
                    NotifyStateChanged();
                    return Ok($"Reloaded {_pluginService.Plugins.Count} plugin(s).");

                case "save-preset":
                    return HandleSavePreset(request);

                case "set-tab":
                    return HandleSetTab(request);

                default:
                    return Fail($"Unknown action '{request.Action}'.");
            }
        }
        catch (Exception ex)
        {
            return Fail($"Error executing '{action}': {ex.Message}");
        }
    }

    public MonitorDockStatus BuildStatus(bool includeRgbDiagnostics = true)
    {
        return new MonitorDockStatus
        {
            Timestamp = DateTimeOffset.Now,
            BrightnessPercent = _settingsService.Current.VirtualBrightness,
            AutoContrastEnabled = _settingsService.Current.AutoContrastEnabled,
            ActiveModeName = _settingsService.Current.ActiveModeName,
            NightModeEnabled = _nightModeService.NightModeEnabled,
            NightModeKelvin = _nightModeService.Kelvin,
            ExtraDimPercent = _nightModeService.ExtraDimPercent,
            UsingOverlayFallback = _nightModeService.UsingOverlayFallback,
            WindowsDarkMode = _themeService.IsDarkModeEnabled(),
            GlobalHotkeysEnabled = _settingsService.Current.EnableGlobalHotkeys,
            LocalHttpApiEnabled = _settingsService.Current.EnableLocalHttpApi,
            LocalHttpPort = _settingsService.Current.LocalHttpPort,
            StartWithWindows = _settingsService.IsStartWithWindowsEnabled(),
            LastActiveTab = _settingsService.Current.LastActiveTab,
            Monitors = _monitorManager.Monitors.ToList(),
            Presets = _settingsService.GetAllPresets(),
            Plugins = _pluginService.Plugins.Select(p => p.Manifest).ToList(),
            RgbDiagnostics = includeRgbDiagnostics ? _rgbDiagnosticsService.Inspect() : new(),
            Performance = BuildPerformanceStatus()
        };
    }

    private PerformanceStatus BuildPerformanceStatus()
    {
        var (profile, planName, _) = _powerModeService.GetCurrentProfile();
        return new PerformanceStatus
        {
            ActiveProfile = PowerModeService.GetDisplayLabel(profile),
            ActivePlanName = planName,
            AutoGameBoostEnabled = _settingsService.Current.AutoGameBoostEnabled,
            AutoBoostTarget = _settingsService.Current.AutoBoostTargetMode,
            IsAutoBoostActive = _autoGameBoostService?.IsBoostActive ?? false,
            AutoBoostProcessName = _autoGameBoostService?.ActiveGameName,
            AvailableProfiles = _powerModeService.GetAvailableProfiles()
                .Select(PowerModeService.GetDisplayLabel)
                .ToList()
        };
    }

    private IpcCommandResponse HandlePerformance(IpcCommandRequest req)
    {
        string? arg = req.StringArg?.Trim();
        if (string.IsNullOrWhiteSpace(arg) || arg.Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            var cur = _powerModeService.GetCurrentProfile();
            return Ok($"Performance mode: {PowerModeService.GetDisplayLabel(cur.Profile)} ({cur.PlanName})");
        }

        PerformanceProfile target;
        if (arg.Equals("toggle", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("cycle", StringComparison.OrdinalIgnoreCase))
        {
            var current = _powerModeService.GetCurrentProfile().Profile;
            target = current is PerformanceProfile.Gaming or PerformanceProfile.Ultra
                ? PerformanceProfile.Balanced
                : PerformanceProfile.Gaming;
        }
        else if (!PowerModeService.TryParseProfile(arg, out target))
        {
            return Fail($"Unknown performance mode '{arg}'. Use eco, balanced, gaming, ultra, toggle, or status.");
        }

        var (ok, applied, msg) = _powerModeService.SetProfile(target);
        if (!ok)
        {
            return Fail(msg);
        }

        _autoGameBoostService?.NotifyManualProfileSelection(applied);
        _settingsService.Current.PreferredPerformanceMode = PowerModeService.GetDisplayLabel(applied);
        _settingsService.Save();
        NotifyStateChanged();
        return Ok(msg);
    }

    private IpcCommandResponse HandleAutoBoost(IpcCommandRequest req)
    {
        string arg = (req.StringArg ?? "toggle").Trim().ToLowerInvariant();
        if (arg is "gaming" or "ultra")
        {
            string normalized = arg == "ultra" ? "Ultra" : "Gaming";
            _settingsService.Current.AutoBoostTargetMode = normalized;
            _settingsService.Save();
            NotifyStateChanged();
            return Ok($"Auto Game Boost target set to {normalized}.");
        }

        bool next = arg switch
        {
            "on" or "true" or "enable" or "1" => true,
            "off" or "false" or "disable" or "0" => false,
            _ => !_settingsService.Current.AutoGameBoostEnabled
        };

        _settingsService.Current.AutoGameBoostEnabled = next;
        _settingsService.Save();
        _autoGameBoostService?.SetEnabled(next);
        NotifyStateChanged();
        return Ok(next
            ? $"Auto Game Boost enabled (→ {_settingsService.Current.AutoBoostTargetMode})."
            : "Auto Game Boost disabled.");
    }

    private IpcCommandResponse HandleHotkeys(IpcCommandRequest req)
    {
        bool enable = req.BoolArg ?? !_settingsService.Current.EnableGlobalHotkeys;
        _settingsService.Current.EnableGlobalHotkeys = enable;
        _settingsService.Save();
        HotkeysChanged?.Invoke(enable);
        NotifyStateChanged();
        return Ok(enable ? "Global hotkeys enabled." : "Global hotkeys disabled.");
    }

    private IpcCommandResponse HandleHttpApi(IpcCommandRequest req)
    {
        bool enable = req.BoolArg ?? !_settingsService.Current.EnableLocalHttpApi;
        _settingsService.Current.EnableLocalHttpApi = enable;
        _settingsService.Save();
        HttpApiChanged?.Invoke(enable);
        NotifyStateChanged();
        return Ok(enable
            ? $"Local HTTP API listening on http://127.0.0.1:{_settingsService.Current.LocalHttpPort}"
            : "Local HTTP API disabled.");
    }

    private IpcCommandResponse HandleStartup(IpcCommandRequest req)
    {
        bool enable = req.BoolArg ?? !_settingsService.IsStartWithWindowsEnabled();
        string exePath = !string.IsNullOrWhiteSpace(req.StringArg)
            ? req.StringArg
            : (Environment.ProcessPath ?? AppContext.BaseDirectory);
        var (ok, _, msg) = _settingsService.SetStartWithWindows(enable, exePath);
        NotifyStateChanged();
        return ok ? Ok(msg) : Fail(msg);
    }

    private IpcCommandResponse HandleSavePreset(IpcCommandRequest req)
    {
        if (req.PresetArg is null || string.IsNullOrWhiteSpace(req.PresetArg.Name))
        {
            return Fail("Preset name is required.");
        }

        _settingsService.SaveCustomPreset(req.PresetArg);
        _settingsService.Current.ActiveModeName = req.PresetArg.Name;
        _settingsService.Save();
        NotifyStateChanged();
        return Ok($"Saved mode '{req.PresetArg.Name}'.");
    }

    private IpcCommandResponse HandleSetTab(IpcCommandRequest req)
    {
        string tab = (req.StringArg ?? string.Empty).Trim();
        string normalized = tab.ToLowerInvariant() switch
        {
            "hardware" => "Hardware",
            "display" => "Display",
            "monitor" => "Monitor",
            "plugins" => "Plugins",
            "system" => "System",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(normalized))
        {
            return Fail($"Unknown tab '{tab}'.");
        }

        if (!string.Equals(_settingsService.Current.LastActiveTab, normalized, StringComparison.Ordinal))
        {
            _settingsService.Current.LastActiveTab = normalized;
            _settingsService.Save();
        }

        return new IpcCommandResponse { Success = true, Message = "OK" };
    }

    private async Task<IpcCommandResponse> HandleBrightnessAsync(IpcCommandRequest req, CancellationToken ct)
    {
        var mon = _monitorManager.ResolveMonitor(req.MonitorId);
        int current = _settingsService.Current.VirtualBrightness;
        int target;

        if (req.Value.HasValue)
        {
            target = Math.Clamp(req.Value.Value, 0, 100);
        }
        else if (!string.IsNullOrWhiteSpace(req.StringArg))
        {
            string s = req.StringArg.Trim();
            if ((s.StartsWith('+') || s.StartsWith('-')) && int.TryParse(s, out int delta))
            {
                target = Math.Clamp(current + delta, 0, 100);
            }
            else if (int.TryParse(s, out int abs))
            {
                target = Math.Clamp(abs, 0, 100);
            }
            else
            {
                return Fail($"Invalid brightness value '{req.StringArg}'.");
            }
        }
        else
        {
            return Fail("Brightness value is required.");
        }

        _settingsService.Current.VirtualBrightness = target;
        _settingsService.Current.ActiveModeName = "Custom";
        _settingsService.Save();

        _nightModeService.Apply(
            _settingsService.Current.NightModeEnabled,
            _settingsService.Current.NightModeKelvin,
            _settingsService.Current.ExtraDimPercent,
            _monitorManager.Monitors.Select(m => m.DeviceName),
            brightnessPercent: target);

        string contrastNote = string.Empty;
        if (mon is not null && mon.SupportsDdc)
        {
            await _monitorManager.SetVcpAsync(mon, 0x10, Math.Clamp(target, 0, mon.BrightnessMax), ct).ConfigureAwait(false);
            if (_settingsService.Current.AutoContrastEnabled)
            {
                int autoContrast = GammaNightModeService.ComputeAutoContrast(target);
                await _monitorManager.SetVcpAsync(mon, 0x12, autoContrast, ct).ConfigureAwait(false);
                contrastNote = $" · Auto Contrast {autoContrast}";
            }
        }

        NotifyStateChanged();
        return Ok($"Brightness set to {target}%{contrastNote}.");
    }

    private async Task<IpcCommandResponse> HandleAutoContrastAsync(IpcCommandRequest req, CancellationToken ct)
    {
        bool enable;
        string mode = (req.StringArg ?? string.Empty).Trim().ToLowerInvariant();
        if (req.BoolArg.HasValue)
        {
            enable = req.BoolArg.Value;
        }
        else if (mode is "on" or "true" or "1")
        {
            enable = true;
        }
        else if (mode is "off" or "false" or "0")
        {
            enable = false;
        }
        else
        {
            enable = !_settingsService.Current.AutoContrastEnabled;
        }

        _settingsService.Current.AutoContrastEnabled = enable;
        _settingsService.Save();

        var mon = _monitorManager.ResolveMonitor(req.MonitorId);
        if (enable && mon is not null && mon.SupportsDdc)
        {
            int autoContrast = GammaNightModeService.ComputeAutoContrast(_settingsService.Current.VirtualBrightness);
            await _monitorManager.SetVcpAsync(mon, 0x12, autoContrast, ct).ConfigureAwait(false);
            NotifyStateChanged();
            return Ok($"Automatic contrast enabled (Contrast synced to {autoContrast}).");
        }

        NotifyStateChanged();
        return Ok(enable ? "Automatic contrast enabled." : "Automatic contrast disabled (manual contrast active).");
    }

    private async Task<IpcCommandResponse> HandleSimpleVcpAsync(
        IpcCommandRequest req,
        byte vcpCode,
        string label,
        int min,
        int max,
        CancellationToken ct)
    {
        var mon = _monitorManager.ResolveMonitor(req.MonitorId);
        if (mon is null) return Fail("No monitor found.");

        int current = vcpCode == 0x12 ? (mon.Contrast ?? 50) : 50;
        int target;

        if (req.Value.HasValue)
        {
            target = Math.Clamp(req.Value.Value, min, max);
        }
        else if (!string.IsNullOrWhiteSpace(req.StringArg))
        {
            string s = req.StringArg.Trim();
            if ((s.StartsWith('+') || s.StartsWith('-')) && int.TryParse(s, out int delta))
            {
                target = Math.Clamp(current + delta, min, max);
            }
            else if (int.TryParse(s, out int abs))
            {
                target = Math.Clamp(abs, min, max);
            }
            else
            {
                return Fail($"Invalid {label} value '{req.StringArg}'.");
            }
        }
        else
        {
            return Fail($"{label} value is required.");
        }

        var (ok, msg) = await _monitorManager.SetVcpAsync(mon, vcpCode, target, ct).ConfigureAwait(false);
        NotifyStateChanged();
        return ok ? Ok($"{label} set to {target} on {mon.DisplayTitle}.") : Fail(msg);
    }

    private async Task<IpcCommandResponse> HandleColorPresetAsync(IpcCommandRequest req, CancellationToken ct)
    {
        var mon = _monitorManager.ResolveMonitor(req.MonitorId);
        if (mon is null) return Fail("No monitor found.");

        int code;
        if (req.Value.HasValue)
        {
            code = req.Value.Value;
        }
        else if (!string.IsNullOrWhiteSpace(req.StringArg))
        {
            code = ParseNamedColorPreset(req.StringArg);
            if (code < 0) return Fail($"Unknown color preset '{req.StringArg}'. Try warm, standard, cool, user, or a hex code.");
        }
        else
        {
            return Fail("Color preset is required.");
        }

        var (ok, msg) = await _monitorManager.SetVcpAsync(mon, 0x14, code, ct).ConfigureAwait(false);
        if (ok)
        {
            await Task.Delay(150, ct).ConfigureAwait(false);
            await _monitorManager.RefreshMonitorValuesAsync(mon, ct).ConfigureAwait(false);
        }
        NotifyStateChanged();
        return ok ? Ok($"Color preset set to {MccsCapabilitiesParser.GetColorPresetLabel(code)}.") : Fail(msg);
    }

    private async Task<IpcCommandResponse> HandleRgbGainAsync(IpcCommandRequest req, CancellationToken ct)
    {
        var mon = _monitorManager.ResolveMonitor(req.MonitorId);
        if (mon is null) return Fail("No monitor found.");

        int max = mon.RgbGainMax > 0 ? mon.RgbGainMax : 100;
        int curR = mon.RedGain ?? 50;
        int curG = mon.GreenGain ?? 50;
        int curB = mon.BlueGain ?? 50;

        int targetR = req.Red ?? curR;
        int targetG = req.Green ?? curG;
        int targetB = req.Blue ?? curB;

        int providedCount = (req.Red.HasValue ? 1 : 0) + (req.Green.HasValue ? 1 : 0) + (req.Blue.HasValue ? 1 : 0);
        byte? changedVcpCode = providedCount == 1
            ? (req.Red.HasValue ? (byte)0x16 : req.Green.HasValue ? (byte)0x18 : (byte)0x1A)
            : null;

        var (safeR, safeG, safeB, adjusted, reason) = MonitorManager.EnforceSafeRgbGain(
            targetR, targetG, targetB, changedVcpCode, max);

        var writes = new List<(byte Code, int Val)>();
        if (req.Red.HasValue || (adjusted && safeR != curR)) writes.Add((0x16, safeR));
        if (req.Green.HasValue || (adjusted && safeG != curG)) writes.Add((0x18, safeG));
        if (req.Blue.HasValue || (adjusted && safeB != curB)) writes.Add((0x1A, safeB));

        // Write non-zero/boosted channels before zeroing others to prevent momentary blackout.
        writes.Sort((a, b) => b.Val.CompareTo(a.Val));

        foreach (var (vcpCode, val) in writes)
        {
            var res = await _monitorManager.SetVcpAsync(mon, vcpCode, val, ct).ConfigureAwait(false);
            if (!res.Success) return Fail(res.Message);
        }

        NotifyStateChanged();
        string msg = $"Hardware RGB gain set to R={mon.RedGain} G={mon.GreenGain} B={mon.BlueGain}.";
        return Ok(adjusted && !string.IsNullOrWhiteSpace(reason) ? $"{msg} ({reason})" : msg);
    }

    private async Task<IpcCommandResponse> HandleInputAsync(IpcCommandRequest req, CancellationToken ct)
    {
        var mon = _monitorManager.ResolveMonitor(req.MonitorId);
        if (mon is null) return Fail("No monitor found.");

        int code;
        if (req.Value.HasValue)
        {
            code = req.Value.Value;
        }
        else if (!string.IsNullOrWhiteSpace(req.StringArg))
        {
            code = ParseNamedInput(req.StringArg);
            if (code < 0) return Fail($"Unknown input '{req.StringArg}'. Try hdmi, vga, dp, or a hex code.");
        }
        else
        {
            return Fail("Input code is required.");
        }

        var (ok, msg) = await _monitorManager.SetVcpAsync(mon, 0x60, code, ct).ConfigureAwait(false);
        NotifyStateChanged();
        return ok ? Ok($"Switched input source to {MccsCapabilitiesParser.GetInputSourceLabel(code)}.") : Fail(msg);
    }

    private async Task<IpcCommandResponse> HandlePowerAsync(IpcCommandRequest req, CancellationToken ct)
    {
        string mode = (req.StringArg ?? "sleep").Trim().ToLowerInvariant();
        if (mode == "sleep")
        {
            await _displayModeService.SleepDisplaysAsync(200).ConfigureAwait(false);
            return Ok("Put display(s) to sleep.");
        }

        var mon = _monitorManager.ResolveMonitor(req.MonitorId);
        if (mon is null) return Fail("No monitor found.");

        int code = mode switch
        {
            "on" => 0x01,
            "standby" => 0x04,
            "off" => 0x05,
            _ when req.Value.HasValue => req.Value.Value,
            _ => -1
        };

        if (code < 0) return Fail($"Unknown power mode '{req.StringArg}'. Use sleep, standby, off, or on.");
        var (ok, msg) = await _monitorManager.SetVcpAsync(mon, 0xD6, code, ct).ConfigureAwait(false);
        NotifyStateChanged();
        return ok ? Ok($"Set monitor power mode to {MccsCapabilitiesParser.GetPowerModeLabel(code)}.") : Fail(msg);
    }

    private async Task<IpcCommandResponse> HandleRawVcpAsync(IpcCommandRequest req, CancellationToken ct)
    {
        var mon = _monitorManager.ResolveMonitor(req.MonitorId);
        if (mon is null) return Fail("No monitor found.");
        if (!PluginService.TryParseHexByte(req.StringArg, out byte code))
        {
            return Fail("Valid hex VCP code is required (e.g. 0x10).");
        }
        if (!req.Value.HasValue)
        {
            var (readOk, cur, max) = await _monitorManager.GetVcpAsync(mon, code, ct).ConfigureAwait(false);
            return readOk ? Ok($"VCP 0x{code:X2} = {cur} (max {max}).") : Fail($"Failed reading VCP 0x{code:X2}.");
        }

        if (code is 0x16 or 0x18 or 0x1A)
        {
            int max = mon.RgbGainMax > 0 ? mon.RgbGainMax : 100;
            int curR = mon.RedGain ?? 50;
            int curG = mon.GreenGain ?? 50;
            int curB = mon.BlueGain ?? 50;
            int targetR = code == 0x16 ? req.Value.Value : curR;
            int targetG = code == 0x18 ? req.Value.Value : curG;
            int targetB = code == 0x1A ? req.Value.Value : curB;

            var (safeR, safeG, safeB, adjusted, reason) = MonitorManager.EnforceSafeRgbGain(
                targetR, targetG, targetB, code, max);

            var writes = new List<(byte Code, int Val)>();
            if (code == 0x16 || (adjusted && safeR != curR)) writes.Add((0x16, safeR));
            if (code == 0x18 || (adjusted && safeG != curG)) writes.Add((0x18, safeG));
            if (code == 0x1A || (adjusted && safeB != curB)) writes.Add((0x1A, safeB));
            writes.Sort((a, b) => b.Val.CompareTo(a.Val));

            string lastMsg = string.Empty;
            foreach (var (vcpCode, val) in writes)
            {
                var (wOk, wMsg) = await _monitorManager.SetVcpAsync(mon, vcpCode, val, ct).ConfigureAwait(false);
                if (!wOk) return Fail(wMsg);
                if (vcpCode == code) lastMsg = wMsg;
            }
            NotifyStateChanged();
            string finalMsg = string.IsNullOrWhiteSpace(lastMsg)
                ? $"Set VCP 0x{code:X2} to {(code == 0x16 ? safeR : code == 0x18 ? safeG : safeB)}."
                : lastMsg;
            return Ok(adjusted && !string.IsNullOrWhiteSpace(reason) ? $"{finalMsg} ({reason})" : finalMsg);
        }

        var (ok, msg) = await _monitorManager.SetVcpAsync(mon, code, req.Value.Value, ct).ConfigureAwait(false);
        NotifyStateChanged();
        return ok ? Ok(msg) : Fail(msg);
    }

    private async Task<IpcCommandResponse> HandleRefreshRateAsync(IpcCommandRequest req, CancellationToken ct)
    {
        var mon = _monitorManager.ResolveMonitor(req.MonitorId);
        if (mon is null) return Fail("No monitor found.");

        int hz = req.Value ?? (int.TryParse(req.StringArg, out int parsed) ? parsed : 0);
        if (hz <= 0) return Fail("Valid refresh rate in Hz is required.");

        var (ok, msg) = _displayModeService.SetRefreshRate(mon.DeviceName, hz);
        if (ok)
        {
            var mode = _displayModeService.GetCurrentMode(mon.DeviceName);
            mon.ResolutionWidth = mode.Width;
            mon.ResolutionHeight = mode.Height;
            mon.CurrentRefreshRateHz = mode.CurrentHz > 0 ? mode.CurrentHz : hz;
            mon.AvailableRefreshRatesHz = mode.AvailableHz.Count > 0 ? mode.AvailableHz : mon.AvailableRefreshRatesHz;
            NotifyStateChanged();
            return Ok(msg);
        }
        return Fail(msg);
    }

    private IpcCommandResponse HandleNightMode(IpcCommandRequest req)
    {
        bool enable;
        string mode = (req.StringArg ?? string.Empty).Trim().ToLowerInvariant();
        if (req.BoolArg.HasValue)
        {
            enable = req.BoolArg.Value;
        }
        else if (mode is "on" or "true" or "1")
        {
            enable = true;
        }
        else if (mode is "off" or "false" or "0")
        {
            enable = false;
        }
        else
        {
            enable = !_nightModeService.NightModeEnabled;
        }

        int kelvin = req.Value ?? req.SecondaryValue ?? _settingsService.Current.NightModeKelvin;
        kelvin = Math.Clamp(kelvin, GammaNightModeService.MinKelvin, GammaNightModeService.MaxKelvin);

        var devices = _monitorManager.Monitors.Select(m => m.DeviceName);
        var (_, _, msg) = _nightModeService.Apply(
            enable,
            kelvin,
            _settingsService.Current.ExtraDimPercent,
            devices,
            brightnessPercent: _settingsService.Current.VirtualBrightness);

        _settingsService.Current.NightModeEnabled = enable;
        _settingsService.Current.NightModeKelvin = kelvin;
        _settingsService.Current.ActiveModeName = "Custom";
        _settingsService.Save();
        NotifyStateChanged();
        return Ok(msg);
    }

    private IpcCommandResponse HandleExtraDim(IpcCommandRequest req)
    {
        int dim = req.Value ?? (int.TryParse(req.StringArg, out int parsed) ? parsed : 0);
        dim = Math.Clamp(dim, 0, GammaNightModeService.MaxExtraDimPercent);

        var devices = _monitorManager.Monitors.Select(m => m.DeviceName);
        var (_, _, msg) = _nightModeService.Apply(
            _settingsService.Current.NightModeEnabled,
            _settingsService.Current.NightModeKelvin,
            dim,
            devices,
            brightnessPercent: _settingsService.Current.VirtualBrightness);

        _settingsService.Current.ExtraDimPercent = dim;
        _settingsService.Current.ActiveModeName = "Custom";
        _settingsService.Save();
        NotifyStateChanged();
        return Ok(msg);
    }

    private IpcCommandResponse HandleDarkMode(IpcCommandRequest req)
    {
        bool target;
        string mode = (req.StringArg ?? string.Empty).Trim().ToLowerInvariant();
        if (req.BoolArg.HasValue)
        {
            target = req.BoolArg.Value;
        }
        else if (mode is "on" or "dark" or "true" or "1")
        {
            target = true;
        }
        else if (mode is "off" or "light" or "false" or "0")
        {
            target = false;
        }
        else
        {
            target = !_themeService.IsDarkModeEnabled();
        }

        var (ok, _, msg) = _themeService.SetDarkMode(target);
        NotifyStateChanged();
        return ok ? Ok(msg) : Fail(msg);
    }

    private async Task<IpcCommandResponse> HandlePresetAsync(IpcCommandRequest req, CancellationToken ct)
    {
        string name = (req.StringArg ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return Fail("Mode name is required.");
        }

        var preset = _settingsService.GetAllPresets()
            .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        if (preset is null)
        {
            preset = _pluginService.Plugins
                .SelectMany(p => p.Manifest.Entries)
                .FirstOrDefault(e => e.Kind.Equals("preset", StringComparison.OrdinalIgnoreCase) &&
                                     e.Preset is not null &&
                                     (string.Equals(e.Title, name, StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(e.Id, name, StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(e.Preset.Name, name, StringComparison.OrdinalIgnoreCase)))
                ?.Preset;
        }

        if (preset is null)
        {
            return Fail($"Mode '{name}' not found.");
        }

        return await ApplyPresetAsync(preset, req.MonitorId, ct).ConfigureAwait(false);
    }

    public async Task<IpcCommandResponse> ApplyPresetAsync(PresetProfile preset, string? monitorId = null, CancellationToken ct = default)
    {
        int targetBrightness = Math.Clamp(preset.Brightness ?? _settingsService.Current.VirtualBrightness, 0, 100);
        int targetContrast = preset.Contrast ?? GammaNightModeService.ComputeAutoContrast(targetBrightness);

        var mon = _monitorManager.ResolveMonitor(monitorId);
        if (mon is not null && mon.SupportsDdc)
        {
            await _monitorManager.SetVcpAsync(mon, 0x10, Math.Clamp(targetBrightness, 0, mon.BrightnessMax), ct).ConfigureAwait(false);
            int contrastValue = _settingsService.Current.AutoContrastEnabled
                ? targetContrast
                : (preset.Contrast ?? mon.Contrast ?? targetContrast);
            await _monitorManager.SetVcpAsync(mon, 0x12, Math.Clamp(contrastValue, 0, mon.ContrastMax), ct).ConfigureAwait(false);

            if (preset.ColorPresetCode.HasValue && (mon.SupportedColorPresets.Count == 0 || mon.SupportedColorPresets.Any(c => c.Code == preset.ColorPresetCode.Value)))
            {
                await _monitorManager.SetVcpAsync(mon, 0x14, preset.ColorPresetCode.Value, ct).ConfigureAwait(false);
            }
            if (preset.RefreshRateHz.HasValue && mon.AvailableRefreshRatesHz.Contains(preset.RefreshRateHz.Value))
            {
                _displayModeService.SetRefreshRate(mon.DeviceName, preset.RefreshRateHz.Value);
                mon.CurrentRefreshRateHz = preset.RefreshRateHz.Value;
            }
        }

        bool nightMode = preset.NightMode ?? _settingsService.Current.NightModeEnabled;
        int kelvin = preset.ColorTempK ?? _settingsService.Current.NightModeKelvin;
        int extraDim = preset.ExtraDimPercent ?? _settingsService.Current.ExtraDimPercent;

        _nightModeService.Apply(
            nightMode,
            kelvin,
            extraDim,
            _monitorManager.Monitors.Select(m => m.DeviceName),
            brightnessPercent: targetBrightness);

        _settingsService.Current.VirtualBrightness = targetBrightness;
        _settingsService.Current.NightModeEnabled = nightMode;
        _settingsService.Current.NightModeKelvin = Math.Clamp(kelvin, GammaNightModeService.MinKelvin, GammaNightModeService.MaxKelvin);
        _settingsService.Current.ExtraDimPercent = Math.Clamp(extraDim, 0, GammaNightModeService.MaxExtraDimPercent);
        _settingsService.Current.ActiveModeName = preset.Name;
        _settingsService.Save();

        if (preset.DarkMode.HasValue)
        {
            _themeService.SetDarkMode(preset.DarkMode.Value);
        }

        NotifyStateChanged();
        return Ok($"Switched to {preset.Name} mode (Brightness {targetBrightness}%, Contrast {targetContrast}).");
    }

    private async Task<IpcCommandResponse> HandleResetAsync(string? monitorId, byte code, string what, CancellationToken ct)
    {
        var mon = _monitorManager.ResolveMonitor(monitorId);
        if (mon is null) return Fail("No monitor found.");

        var (ok, msg) = await _monitorManager.SetVcpAsync(mon, code, 1, ct).ConfigureAwait(false);
        if (ok)
        {
            await Task.Delay(750, ct).ConfigureAwait(false);
            await _monitorManager.RefreshMonitorValuesAsync(mon, ct).ConfigureAwait(false);
        }
        NotifyStateChanged();
        return ok ? Ok($"Restored {what} defaults on {mon.DisplayTitle}.") : Fail(msg);
    }

    private static int ParseNamedColorPreset(string arg)
    {
        string s = arg.Trim().ToLowerInvariant();
        if (s is "warm" or "6500" or "6500k") return 0x05;
        if (s is "standard" or "normal" or "default" or "7500" or "7500k") return 0x06;
        if (s is "cool" or "9300" or "9300k") return 0x08;
        if (s is "user") return 0x0B;
        if (s is "srgb") return 0x01;
        if (s is "5000" or "5000k") return 0x04;
        if (PluginService.TryParseHexByte(s, out byte hex)) return hex;
        return int.TryParse(s, out int dec) ? dec : -1;
    }

    private static int ParseNamedInput(string arg)
    {
        string s = arg.Trim().ToLowerInvariant();
        if (s is "vga" or "vga1" or "vga-1") return 0x01;
        if (s is "dvi" or "dvi1") return 0x03;
        if (s is "dp" or "dp1" or "displayport") return 0x0F;
        if (s is "dp2") return 0x10;
        if (s is "hdmi" or "hdmi1" or "hdmi-1") return 0x11;
        if (s is "hdmi2" or "hdmi-2") return 0x12;
        if (s is "usbc" or "usb-c") return 0x1B;
        if (PluginService.TryParseHexByte(s, out byte hex)) return hex;
        return int.TryParse(s, out int dec) ? dec : -1;
    }

    private void NotifyStateChanged() => StateChanged?.Invoke();

    private IpcCommandResponse Ok(string message) => new()
    {
        Success = true,
        Message = message,
        Status = BuildStatus(includeRgbDiagnostics: false)
    };

    private static IpcCommandResponse Fail(string message) => new()
    {
        Success = false,
        Message = message
    };
}
