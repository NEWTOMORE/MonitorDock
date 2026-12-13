using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDock.Core.Models;
using MonitorDock.Core.Services;
using MonitorDock.Helpers;

namespace MonitorDock.Views;

public partial class FlyoutWindow : Window
{
    private static readonly SolidColorBrush DdcActiveBgBrush = CreateFrozenBrush(22, 50, 38);
    private static readonly SolidColorBrush DdcActiveFgBrush = CreateFrozenBrush(74, 222, 128);
    private static readonly SolidColorBrush DdcWarnBgBrush = CreateFrozenBrush(56, 36, 22);
    private static readonly SolidColorBrush DdcWarnFgBrush = CreateFrozenBrush(251, 191, 36);
    private static readonly SolidColorBrush ActiveSubtitleBrush = CreateFrozenBrush(219, 234, 254);
    private static readonly SolidColorBrush RgbOkFgBrush = CreateFrozenBrush(74, 222, 128);
    private static readonly SolidColorBrush RgbMissingFgBrush = CreateFrozenBrush(252, 165, 165);
    private static readonly SolidColorBrush PerfEcoBadgeBg = CreateFrozenBrush(20, 48, 34);
    private static readonly SolidColorBrush PerfEcoBadgeFg = CreateFrozenBrush(74, 222, 128);
    private static readonly SolidColorBrush PerfBalancedBadgeBg = CreateFrozenBrush(30, 41, 59);
    private static readonly SolidColorBrush PerfBalancedBadgeFg = CreateFrozenBrush(147, 197, 253);
    private static readonly SolidColorBrush PerfGamingBadgeBg = CreateFrozenBrush(56, 36, 22);
    private static readonly SolidColorBrush PerfGamingBadgeFg = CreateFrozenBrush(251, 191, 36);
    private static readonly SolidColorBrush PerfUltraBadgeBg = CreateFrozenBrush(58, 24, 28);
    private static readonly SolidColorBrush PerfUltraBadgeFg = CreateFrozenBrush(252, 165, 165);

    private static readonly SolidColorBrush TempCoolBrush = CreateFrozenBrush(56, 189, 248);
    private static readonly SolidColorBrush TempWarmBrush = CreateFrozenBrush(245, 158, 11);
    private static readonly SolidColorBrush TempHotBrush = CreateFrozenBrush(255, 42, 95);
    private static readonly SolidColorBrush TempUnavailableBrush = CreateFrozenBrush(100, 116, 139);
    private static readonly SolidColorBrush DetailsCardBgBrush = CreateFrozenBrush(18, 22, 34);
    private static readonly SolidColorBrush DetailsCardBorderBrush = CreateFrozenBrush(39, 45, 63);
    private static readonly SolidColorBrush JetCoolGlowBrush = CreateFrozenBrush(0, 240, 255);

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private readonly Stopwatch _animStopwatch = Stopwatch.StartNew();
    private readonly DispatcherTimer _telemetryTimer;
    private readonly Dictionary<byte, DispatcherTimer> _vcpDebounceTimers = [];
    private readonly Dictionary<byte, int> _pendingVcpValues = [];
    private DispatcherTimer? _nightModeDebounceTimer;
    private DispatcherTimer? _extraDimDebounceTimer;
    private DispatcherTimer? _rgbDebounceTimer;
    private (int Red, int Green, int Blue, string? SafetyNote)? _pendingRgbGain;

    private MonitorDockStatus _status;
    private string? _selectedMonitorId;
    private bool _isUiReady;
    private bool _isSyncingUi = true;
    private bool _isPinned;
    private bool _rgbDiagnosticsLoaded;
    private bool _autoRefreshTriggered;
    private bool _isSamplingTelemetry;
    private bool _isRenderingHooked;
    private double _lastRenderSeconds;
    private int? _pendingInputCode;
    private int _pendingKelvin;
    private bool _pendingNightOn;
    private int _pendingExtraDim;
    private float? _currentCpuFanRpm;
    private float? _currentGpuFanRpm;
    private bool _isJetCoolActive;

    public FlyoutWindow(MonitorDockStatus? initialStatus)
    {
        _status = initialStatus ?? new MonitorDockStatus();

        InitializeComponent();
        _isUiReady = true;

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _telemetryTimer.Tick += async (_, _) => await RefreshTelemetryAsync();

        SourceInitialized += (_, _) => DwmHelper.ApplyWindows11FlyoutChrome(this);
        SizeChanged += (_, _) => PositionNearTaskbar();
        Deactivated += (_, _) =>
        {
            if (!_isPinned && IsVisible)
            {
                Close();
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
        Closed += (_, _) =>
        {
            _telemetryTimer.Stop();
            SetFanAnimationActive(false);
        };

        ApplyActiveTab(_status.LastActiveTab);
        SyncFromStatus(_status);

        if (!_autoRefreshTriggered &&
            (_status.Monitors is null ||
             _status.Monitors.Count == 0 ||
             _status.Monitors.Any(m => !m.SupportsDdc || string.IsNullOrWhiteSpace(m.RawCapabilities))))
        {
            _autoRefreshTriggered = true;
            _ = AutoRefreshIncompleteMonitorsAsync();
        }

        if (TabHardwareBtn.IsChecked == true)
        {
            if (_status.Hardware is not null)
            {
                ApplyHardwareSnapshot(_status.Hardware);
            }
            else
            {
                _ = RefreshTelemetryAsync();
            }
            _telemetryTimer.Start();
            SetFanAnimationActive(true);
        }
        else if (TabSystemBtn.IsChecked == true && !_rgbDiagnosticsLoaded)
        {
            _ = LoadRgbDiagnosticsAsync();
        }
    }

    private void ApplyActiveTab(string? tabName)
    {
        string normalized = (tabName ?? "Hardware").Trim().ToLowerInvariant();
        _isSyncingUi = true;
        try
        {
            TabHardwareBtn.IsChecked = normalized == "hardware";
            TabDisplayBtn.IsChecked = normalized == "display";
            TabMonitorBtn.IsChecked = normalized == "monitor";
            TabPluginsBtn.IsChecked = normalized == "plugins";
            TabSystemBtn.IsChecked = normalized == "system";

            if (TabHardwareBtn.IsChecked != true &&
                TabDisplayBtn.IsChecked != true &&
                TabMonitorBtn.IsChecked != true &&
                TabPluginsBtn.IsChecked != true &&
                TabSystemBtn.IsChecked != true)
            {
                TabHardwareBtn.IsChecked = true;
            }

            PanelHardware.Visibility = TabHardwareBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelDisplay.Visibility = TabDisplayBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelMonitor.Visibility = TabMonitorBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelPlugins.Visibility = TabPluginsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelSystem.Visibility = TabSystemBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    public void ShowAnchored()
    {
        PositionNearTaskbar();
        if (!IsVisible)
        {
            Show();
        }
        Activate();
        PositionNearTaskbar();
    }

    private void PositionNearTaskbar()
    {
        var workArea = SystemParameters.WorkArea;
        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : 540;

        if (workArea.Left > 0)
        {
            Left = workArea.Left + 10;
            Top = Math.Max(workArea.Top + 8, workArea.Bottom - height - 10);
        }
        else if (workArea.Top > 0)
        {
            Left = Math.Max(workArea.Left + 8, workArea.Right - width - 10);
            Top = workArea.Top + 10;
        }
        else
        {
            Left = Math.Max(workArea.Left + 8, workArea.Right - width - 10);
            Top = Math.Max(workArea.Top + 8, workArea.Bottom - height - 10);
        }
    }

    private async Task AutoRefreshIncompleteMonitorsAsync()
    {
        try
        {
            var res = await SendIpcAsync(new IpcCommandRequest { Action = "refresh" }, 6500);
            if (IsLoaded && res.Success && _status.Monitors.Any(m => m.SupportsDdc))
            {
                SetFooter("Monitor DDC/CI reconnected.");
            }
        }
        catch
        {
            // Non-critical background self-heal when flyout opens.
        }
    }

    private async Task<IpcCommandResponse> SendIpcAsync(IpcCommandRequest req, int timeoutMs = 5000)
    {
        var res = await IpcPipeClient.TrySendAsync(req, timeoutMs);
        if (res is null)
        {
            return new IpcCommandResponse { Success = false, Message = "MonitorDock service is not responding." };
        }

        if (res.Status is not null)
        {
            _status = res.Status;
            SyncFromStatus(_status, skipPendingSliders: true);
        }

        return res;
    }

    private void SyncFromStatus(MonitorDockStatus status, bool skipPendingSliders = false)
    {
        _isSyncingUi = true;
        try
        {
            var monitors = status.Monitors ?? [];
            string? selectedBefore = (MonitorComboBox.SelectedItem as MonitorInfo)?.Id ?? _selectedMonitorId;

            MonitorComboBox.ItemsSource = monitors;
            var selected = monitors.FirstOrDefault(m => string.Equals(m.Id, selectedBefore, StringComparison.OrdinalIgnoreCase))
                           ?? monitors.FirstOrDefault(m => m.IsPrimary)
                           ?? monitors.FirstOrDefault();

            if (selected is not null)
            {
                _selectedMonitorId = selected.Id;
                MonitorComboBox.SelectedItem = selected;
                UpdateSelectedMonitorControls(selected, skipPendingSliders);
            }
            else
            {
                MonitorMetaText.Text = "No active monitor detected";
                DdcBadge.Visibility = Visibility.Collapsed;
            }

            AutoContrastToggle.IsChecked = status.AutoContrastEnabled;
            NightModeToggle.IsChecked = status.NightModeEnabled;
            NightStatusBadge.Text = status.NightModeEnabled ? $"{status.NightModeKelvin}K" : "Off";

            if (!skipPendingSliders || _nightModeDebounceTimer is not { IsEnabled: true })
            {
                KelvinSlider.Value = Math.Clamp(status.NightModeKelvin, GammaNightModeService.MinKelvin, GammaNightModeService.MaxKelvin);
                KelvinValueText.Text = $"{status.NightModeKelvin}K";
            }

            if (!skipPendingSliders || _extraDimDebounceTimer is not { IsEnabled: true })
            {
                ExtraDimSlider.Value = Math.Clamp(status.ExtraDimPercent, 0, GammaNightModeService.MaxExtraDimPercent);
                ExtraDimValueText.Text = $"{status.ExtraDimPercent}%";
            }

            BrightnessSlider.IsEnabled = true;
            BrightnessSlider.Maximum = 100;
            if (!skipPendingSliders || !_vcpDebounceTimers.TryGetValue(0x10, out var bTimer) || !bTimer.IsEnabled)
            {
                BrightnessSlider.Value = Math.Clamp(status.BrightnessPercent, 0, 100);
                BrightnessValueText.Text = $"{(int)BrightnessSlider.Value}%";
            }
            UpdateAutoContrastDisplay(SelectedMonitor);

            bool isDark = status.WindowsDarkMode;
            DarkModeToggle.IsChecked = isDark;
            DarkModeSubtext.Text = isDark ? "Dark theme active" : "Light theme active";

            StartupToggle.IsChecked = status.StartWithWindows;
            HotkeysToggle.IsChecked = status.GlobalHotkeysEnabled;
            HttpBridgeToggle.IsChecked = status.LocalHttpApiEnabled;
            HttpBridgeSubtext.Text = status.LocalHttpApiEnabled
                ? $"Listening on http://127.0.0.1:{status.LocalHttpPort}"
                : $"http://127.0.0.1:{status.LocalHttpPort} (Off)";

            RenderPresets();
            RenderPlugins();
            SyncPerformanceUiInternal();
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    public void SyncPerformanceUi()
    {
        bool prev = _isSyncingUi;
        _isSyncingUi = true;
        try
        {
            SyncPerformanceUiInternal();
        }
        finally
        {
            _isSyncingUi = prev;
        }
    }

    private void SyncPerformanceUiInternal()
    {
        if (PerfEcoBtn is null) return;

        var perf = _status.Performance ?? new PerformanceStatus();
        PowerModeService.TryParseProfile(perf.ActiveProfile, out var profile);
        var pillStyle = (Style)FindResource("PillButtonStyle");

        PerfEcoBtn.Style = profile == PerformanceProfile.Eco ? (Style)FindResource("PerfEcoActiveStyle") : pillStyle;
        PerfBalancedBtn.Style = profile == PerformanceProfile.Balanced ? (Style)FindResource("PerfBalancedActiveStyle") : pillStyle;
        PerfGamingBtn.Style = profile == PerformanceProfile.Gaming ? (Style)FindResource("PerfGamingActiveStyle") : pillStyle;
        PerfUltraBtn.Style = profile == PerformanceProfile.Ultra ? (Style)FindResource("PerfUltraActiveStyle") : pillStyle;

        bool autoActive = perf.IsAutoBoostActive && !string.IsNullOrWhiteSpace(perf.AutoBoostProcessName);
        PerfStatusBadgeText.Text = autoActive
            ? $"Auto: {perf.AutoBoostProcessName}"
            : profile == PerformanceProfile.Eco
                ? "Saving"
                : profile == PerformanceProfile.Balanced
                    ? "Balance"
                    : PowerModeService.GetDisplayLabel(profile);

        (PerfStatusBadge.Background, PerfStatusBadgeText.Foreground) = profile switch
        {
            PerformanceProfile.Eco => (PerfEcoBadgeBg, PerfEcoBadgeFg),
            PerformanceProfile.Gaming => (PerfGamingBadgeBg, PerfGamingBadgeFg),
            PerformanceProfile.Ultra => (PerfUltraBadgeBg, PerfUltraBadgeFg),
            _ => (PerfBalancedBadgeBg, PerfBalancedBadgeFg)
        };

        bool autoEnabled = perf.AutoGameBoostEnabled;
        string target = string.Equals(perf.AutoBoostTarget, "Ultra", StringComparison.OrdinalIgnoreCase)
            ? "Ultra"
            : "Gaming";

        AutoBoostToggle.IsChecked = autoEnabled;
        AutoBoostTargetBtn.Content = $"→ {target}";
        AutoBoostTargetBtn.IsEnabled = autoEnabled;
        AutoBoostStatusText.Text = !autoEnabled
            ? "Manual switching only"
            : autoActive
                ? $"Boosted for {perf.AutoBoostProcessName}"
                : $"Auto → {target} on games & BlueStacks";
    }

    private MonitorInfo? SelectedMonitor => MonitorComboBox.SelectedItem as MonitorInfo;

    private void UpdateSelectedMonitorControls(MonitorInfo mon, bool skipPendingSliders = false)
    {
        string inputLabel = mon.InputSource.HasValue
            ? MccsCapabilitiesParser.GetInputSourceLabel(mon.InputSource.Value)
            : "Display";
        MonitorMetaText.Text = $"{mon.ResolutionWidth}×{mon.ResolutionHeight} · {mon.CurrentRefreshRateHz}Hz · {inputLabel}";

        DdcBadge.Visibility = Visibility.Visible;
        if (mon.SupportsDdc)
        {
            DdcBadge.Background = DdcActiveBgBrush;
            DdcBadgeText.Foreground = DdcActiveFgBrush;
            DdcBadgeText.Text = "DDC/CI Active";
        }
        else
        {
            DdcBadge.Background = DdcWarnBgBrush;
            DdcBadgeText.Foreground = DdcWarnFgBrush;
            DdcBadgeText.Text = "Software Only";
        }

        bool autoContrast = _status.AutoContrastEnabled;
        ContrastSlider.IsEnabled = mon.SupportsDdc && mon.Contrast.HasValue && !autoContrast;
        ContrastSlider.Maximum = mon.ContrastMax > 0 ? mon.ContrastMax : 100;
        if (!skipPendingSliders || !_vcpDebounceTimers.TryGetValue(0x12, out var cTimer) || !cTimer.IsEnabled)
        {
            ContrastSlider.Value = mon.Contrast ?? 50;
            ContrastValueText.Text = mon.Contrast.HasValue ? $"{mon.Contrast.Value}%" : "N/A";
        }
        UpdateAutoContrastDisplay(mon);

        RedGainSlider.IsEnabled = mon.SupportsDdc && mon.RedGain.HasValue;
        GreenGainSlider.IsEnabled = mon.SupportsDdc && mon.GreenGain.HasValue;
        BlueGainSlider.IsEnabled = mon.SupportsDdc && mon.BlueGain.HasValue;
        RedGainSlider.Maximum = mon.RgbGainMax > 0 ? mon.RgbGainMax : 100;
        GreenGainSlider.Maximum = mon.RgbGainMax > 0 ? mon.RgbGainMax : 100;
        BlueGainSlider.Maximum = mon.RgbGainMax > 0 ? mon.RgbGainMax : 100;

        bool rgbBusy = skipPendingSliders && _rgbDebounceTimer is { IsEnabled: true };
        if (!rgbBusy)
        {
            RedGainSlider.Value = mon.RedGain ?? 50;
            RedGainText.Text = (mon.RedGain ?? 50).ToString();
            GreenGainSlider.Value = mon.GreenGain ?? 50;
            GreenGainText.Text = (mon.GreenGain ?? 50).ToString();
            BlueGainSlider.Value = mon.BlueGain ?? 50;
            BlueGainText.Text = (mon.BlueGain ?? 50).ToString();
        }

        RenderColorPresets(mon);
        RenderRefreshRates(mon);
        RenderInputSources(mon);
    }

    private void RenderPresets()
    {
        PresetsPanel.Children.Clear();
        string? activeMode = _status.ActiveModeName;

        foreach (var preset in _status.Presets ?? [])
        {
            bool isActive = string.Equals(activeMode, preset.Name, StringComparison.OrdinalIgnoreCase);

            var content = new StackPanel { Orientation = System.Windows.Controls.Orientation.Vertical };
            var topRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            if (!string.IsNullOrWhiteSpace(preset.Icon))
            {
                topRow.Children.Add(new TextBlock
                {
                    Text = preset.Icon + " ",
                    FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            topRow.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(topRow);

            string subtitle = !string.IsNullOrWhiteSpace(preset.Subtitle)
                ? preset.Subtitle
                : $"{preset.Brightness ?? 80}% · {(preset.NightMode == true ? $"{preset.ColorTempK ?? 3600}K" : "Neutral")}";
            content.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 10,
                Foreground = isActive
                    ? ActiveSubtitleBrush
                    : (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                Margin = new Thickness(0, 1, 0, 0)
            });

            var btn = new System.Windows.Controls.Button
            {
                Content = content,
                Style = (Style)FindResource(isActive ? "ActivePillButtonStyle" : "PillButtonStyle"),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 6, 6)
            };
            btn.Click += async (_, _) =>
            {
                var res = await SendIpcAsync(new IpcCommandRequest
                {
                    Action = "mode",
                    MonitorId = SelectedMonitor?.Id,
                    StringArg = preset.Name
                });
                SetFooter(res.Message);
            };
            PresetsPanel.Children.Add(btn);
        }
    }

    private void UpdateAutoContrastDisplay(MonitorInfo? mon)
    {
        if (AutoContrastSummaryText is null) return;
        bool auto = _status.AutoContrastEnabled;
        int cVal = auto
            ? GammaNightModeService.ComputeAutoContrast(_status.BrightnessPercent)
            : (mon?.Contrast ?? 50);

        AutoContrastSummaryText.Text = auto
            ? $"Auto Contrast: {cVal} (Automatic)"
            : $"Manual Contrast: {cVal}";
    }

    private void RenderColorPresets(MonitorInfo mon)
    {
        ColorPresetsPanel.Children.Clear();
        if (mon.SupportedColorPresets.Count == 0)
        {
            ColorPresetsPanel.Children.Add(new TextBlock
            {
                Text = "No MCCS color presets advertised by monitor.",
                FontSize = 11.5,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush")
            });
            return;
        }

        foreach (var item in mon.SupportedColorPresets)
        {
            bool active = mon.ColorPreset == item.Code;
            var btn = new System.Windows.Controls.Button
            {
                Content = item.Label,
                Style = (Style)FindResource(active ? "ActivePillButtonStyle" : "PillButtonStyle"),
                Margin = new Thickness(0, 0, 6, 6)
            };
            btn.Click += async (_, _) =>
            {
                var res = await SendIpcAsync(new IpcCommandRequest
                {
                    Action = "colorpreset",
                    MonitorId = mon.Id,
                    Value = item.Code
                });
                SetFooter(res.Message);
            };
            ColorPresetsPanel.Children.Add(btn);
        }
    }

    private void RenderRefreshRates(MonitorInfo mon)
    {
        RefreshRatesPanel.Children.Clear();
        foreach (int hz in mon.AvailableRefreshRatesHz)
        {
            bool active = mon.CurrentRefreshRateHz == hz;
            var btn = new System.Windows.Controls.Button
            {
                Content = $"{hz} Hz",
                Style = (Style)FindResource(active ? "ActivePillButtonStyle" : "PillButtonStyle"),
                Margin = new Thickness(0, 0, 6, 6)
            };
            btn.Click += async (_, _) =>
            {
                var res = await SendIpcAsync(new IpcCommandRequest
                {
                    Action = "hz",
                    MonitorId = mon.Id,
                    Value = hz
                });
                SetFooter(res.Message);
            };
            RefreshRatesPanel.Children.Add(btn);
        }
    }

    private void RenderInputSources(MonitorInfo mon)
    {
        InputSourcesPanel.Children.Clear();
        if (mon.SupportedInputs.Count == 0)
        {
            InputSourcesPanel.Children.Add(new TextBlock
            {
                Text = "No MCCS input sources advertised.",
                FontSize = 11.5,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush")
            });
            return;
        }

        foreach (var item in mon.SupportedInputs)
        {
            bool active = mon.InputSource == item.Code;
            var btn = new System.Windows.Controls.Button
            {
                Content = item.Label,
                Style = (Style)FindResource(active ? "ActivePillButtonStyle" : "PillButtonStyle"),
                Margin = new Thickness(0, 0, 6, 6)
            };
            btn.Click += (_, _) =>
            {
                if (active)
                {
                    SetFooter($"{item.Label} is already active.");
                    return;
                }

                _pendingInputCode = item.Code;
                InputConfirmText.Text = $"Switch input to {item.Label}?";
                InputConfirmBar.Visibility = Visibility.Visible;
            };
            InputSourcesPanel.Children.Add(btn);
        }
    }

    private void RenderPlugins()
    {
        PluginsListPanel.Children.Clear();
        var plugins = _status.Plugins ?? [];
        PluginCountText.Text = $"{plugins.Count} plugin{(plugins.Count == 1 ? "" : "s")} loaded";

        if (plugins.Count == 0)
        {
            PluginsListPanel.Children.Add(new TextBlock
            {
                Text = "Drop .json plugin manifests into the plugins folder to extend MonitorDock with custom presets, VCP sliders, or commands.",
                FontSize = 12,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4)
            });
            return;
        }

        foreach (var manifest in plugins)
        {
            var card = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("BgCardBrush"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 9)
            };

            var stack = new StackPanel();
            var header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            header.Children.Add(new TextBlock
            {
                Text = manifest.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush")
            });
            header.Children.Add(new TextBlock
            {
                Text = $"v{manifest.Version}",
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            });
            stack.Children.Add(header);

            if (!string.IsNullOrWhiteSpace(manifest.Description))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = manifest.Description,
                    FontSize = 11.5,
                    Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8)
                });
            }

            foreach (var entry in manifest.Entries)
            {
                string kind = entry.Kind.Trim().ToLowerInvariant();
                if (kind == "vcp_slider" && PluginService.TryParseHexByte(entry.VcpCodeHex, out byte vcpCode))
                {
                    stack.Children.Add(CreatePluginSlider(entry, vcpCode));
                }
                else
                {
                    var btn = new System.Windows.Controls.Button
                    {
                        Content = string.IsNullOrWhiteSpace(entry.Subtitle) ? entry.Title : $"{entry.Title}  —  {entry.Subtitle}",
                        Style = (Style)FindResource("PillButtonStyle"),
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    btn.Click += async (_, _) => await ExecutePluginEntryAsync(entry);
                    stack.Children.Add(btn);
                }
            }

            card.Child = stack;
            PluginsListPanel.Children.Add(card);
        }
    }

    private UIElement CreatePluginSlider(PluginEntry entry, byte vcpCode)
    {
        var mon = SelectedMonitor;
        var container = new StackPanel { Margin = new Thickness(0, 2, 0, 8) };
        var labelRow = new Grid();
        labelRow.Children.Add(new TextBlock
        {
            Text = $"{entry.Title} ({entry.VcpCodeHex})",
            FontSize = 12,
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush")
        });

        int initialVal = entry.Min;
        if (mon is not null)
        {
            initialVal = vcpCode switch
            {
                0x10 => mon.Brightness ?? entry.Min,
                0x12 => mon.Contrast ?? entry.Min,
                0x16 => mon.RedGain ?? entry.Min,
                0x18 => mon.GreenGain ?? entry.Min,
                0x1A => mon.BlueGain ?? entry.Min,
                _ => entry.Min
            };
        }

        var valText = new TextBlock
        {
            Text = initialVal.ToString(),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        labelRow.Children.Add(valText);
        container.Children.Add(labelRow);

        var slider = new Slider
        {
            Style = (Style)FindResource("ModernSliderStyle"),
            Minimum = entry.Min,
            Maximum = Math.Max(entry.Min + 1, entry.Max),
            Value = Math.Clamp(initialVal, entry.Min, Math.Max(entry.Min + 1, entry.Max)),
            IsEnabled = mon?.SupportsDdc == true
        };
        slider.ValueChanged += (_, args) =>
        {
            int val = (int)Math.Round(args.NewValue);
            valText.Text = val.ToString();
            if (!_isSyncingUi)
            {
                ScheduleVcpWrite(vcpCode, val, entry.Title);
            }
        };
        container.Children.Add(slider);
        return container;
    }

    private async Task ExecutePluginEntryAsync(PluginEntry entry)
    {
        string kind = entry.Kind.Trim().ToLowerInvariant();
        switch (kind)
        {
            case "preset" when entry.Preset is not null:
                var pRes = await SendIpcAsync(new IpcCommandRequest
                {
                    Action = "mode",
                    MonitorId = SelectedMonitor?.Id,
                    StringArg = string.IsNullOrWhiteSpace(entry.Id) ? entry.Preset.Name : entry.Id
                });
                SetFooter(pRes.Message);
                break;

            case "vcp_action" when PluginService.TryParseHexByte(entry.VcpCodeHex, out byte code) && entry.Value.HasValue:
                var vRes = await SendIpcAsync(new IpcCommandRequest
                {
                    Action = "vcp",
                    MonitorId = SelectedMonitor?.Id,
                    StringArg = $"0x{code:X2}",
                    Value = entry.Value.Value
                });
                SetFooter(vRes.Message);
                break;

            case "command":
                var cRes = PluginService.ExecuteCommandEntry(entry);
                SetFooter(cRes.Message);
                break;

            default:
                SetFooter($"Plugin entry '{entry.Title}' has incomplete configuration.");
                break;
        }
    }

    private async Task LoadRgbDiagnosticsAsync()
    {
        RgbBoardText.Text = "Scanning motherboard & USB lighting...";
        var res = await SendIpcAsync(new IpcCommandRequest { Action = "rgb-check" });
        var report = res.RgbDiagnostics;
        if (report is null)
        {
            RgbBoardText.Text = "Scan unavailable.";
            return;
        }

        RgbBoardText.Text = $"Motherboard: {report.MotherboardManufacturer} {report.MotherboardProduct}";
        RgbHeadersText.Text = report.HeaderSummary;
        RgbHeadersText.Foreground = report.HasOnboardRgbHeaders || report.DetectedUsbRgbControllers.Count > 0
            ? RgbOkFgBrush
            : RgbMissingFgBrush;
        RgbVerdictText.Text = report.Verdict;
        RgbUpgradeText.Text = report.UpgradeGuidance;
        _rgbDiagnosticsLoaded = true;
    }

    private void ScheduleVcpWrite(byte vcpCode, int value, string label)
    {
        var mon = SelectedMonitor;
        if (mon is null || !mon.SupportsDdc) return;

        _pendingVcpValues[vcpCode] = value;

        if (!_vcpDebounceTimers.TryGetValue(vcpCode, out var timer))
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                if (!_pendingVcpValues.TryGetValue(vcpCode, out int targetVal)) return;
                var activeMon = SelectedMonitor;
                if (activeMon is null) return;

                string action = vcpCode switch
                {
                    0x12 => "contrast",
                    _ => "vcp"
                };

                var req = action == "contrast"
                    ? new IpcCommandRequest { Action = "contrast", MonitorId = activeMon.Id, Value = targetVal }
                    : new IpcCommandRequest { Action = "vcp", MonitorId = activeMon.Id, StringArg = $"0x{vcpCode:X2}", Value = targetVal };

                var res = await SendIpcAsync(req);
                SetFooter(res.Success ? $"{label}: {targetVal}" : res.Message);
            };
            _vcpDebounceTimers[vcpCode] = timer;
        }

        timer.Stop();
        timer.Start();
    }

    private void MonitorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || SelectedMonitor is null) return;
        _selectedMonitorId = SelectedMonitor.Id;
        UpdateSelectedMonitorControls(SelectedMonitor);
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isUiReady) return;
        int val = (int)Math.Round(e.NewValue);
        if (BrightnessValueText is not null) BrightnessValueText.Text = $"{val}%";
        if (_isSyncingUi) return;

        if (_status.AutoContrastEnabled)
        {
            int autoC = GammaNightModeService.ComputeAutoContrast(val);
            _isSyncingUi = true;
            ContrastSlider.Value = autoC;
            ContrastValueText.Text = $"{autoC}%";
            _isSyncingUi = false;
            AutoContrastSummaryText.Text = $"Auto Contrast: {autoC} (Automatic)";
        }

        _pendingVcpValues[0x10] = val;
        if (!_vcpDebounceTimers.TryGetValue(0x10, out var timer))
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                if (!_pendingVcpValues.TryGetValue(0x10, out int targetVal)) return;
                var res = await SendIpcAsync(new IpcCommandRequest
                {
                    Action = "brightness",
                    MonitorId = SelectedMonitor?.Id,
                    Value = targetVal
                });
                SetFooter(res.Message);
            };
            _vcpDebounceTimers[0x10] = timer;
        }

        timer.Stop();
        timer.Start();
    }

    private async void AutoContrastToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isUiReady || _isSyncingUi) return;
        bool enable = AutoContrastToggle.IsChecked == true;
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "autocontrast",
            MonitorId = SelectedMonitor?.Id,
            BoolArg = enable
        });
        SetFooter(res.Message);
    }

    private void ContrastSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isUiReady) return;
        int val = (int)Math.Round(e.NewValue);
        if (ContrastValueText is not null) ContrastValueText.Text = $"{val}%";
        if (_isSyncingUi) return;
        ScheduleVcpWrite(0x12, val, "Contrast");
    }

    private void RgbSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isUiReady || _isSyncingUi) return;

        byte changedVcp = sender == RedGainSlider
            ? (byte)0x16
            : sender == GreenGainSlider
                ? (byte)0x18
                : (byte)0x1A;

        int rawR = (int)Math.Round(RedGainSlider.Value);
        int rawG = (int)Math.Round(GreenGainSlider.Value);
        int rawB = (int)Math.Round(BlueGainSlider.Value);
        int max = (int)Math.Round(RedGainSlider.Maximum);

        var (safeR, safeG, safeB, adjusted, reason) = MonitorManager.EnforceSafeRgbGain(
            rawR, rawG, rawB, changedVcp, max);

        _isSyncingUi = true;
        try
        {
            if (rawR != safeR) RedGainSlider.Value = safeR;
            if (rawG != safeG) GreenGainSlider.Value = safeG;
            if (rawB != safeB) BlueGainSlider.Value = safeB;
            RedGainText.Text = safeR.ToString();
            GreenGainText.Text = safeG.ToString();
            BlueGainText.Text = safeB.ToString();
        }
        finally
        {
            _isSyncingUi = false;
        }

        var mon = SelectedMonitor;
        if (mon is null || !mon.SupportsDdc) return;

        _pendingRgbGain = (safeR, safeG, safeB, adjusted ? reason : null);
        _rgbDebounceTimer ??= CreateTimer(45, async () =>
        {
            if (_pendingRgbGain is not { } target) return;
            var activeMon = SelectedMonitor;
            if (activeMon is null) return;

            var res = await SendIpcAsync(new IpcCommandRequest
            {
                Action = "rgb",
                MonitorId = activeMon.Id,
                Red = target.Red,
                Green = target.Green,
                Blue = target.Blue
            });
            SetFooter(target.SafetyNote ?? res.Message);
        });
        _rgbDebounceTimer.Stop();
        _rgbDebounceTimer.Start();
    }

    private async void NightModeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isUiReady || _isSyncingUi) return;
        bool on = NightModeToggle.IsChecked == true;
        int k = (int)Math.Round(KelvinSlider.Value);
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "nightmode",
            StringArg = on ? "on" : "off",
            Value = k
        });
        SetFooter(res.Message);
    }

    private void KelvinSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isUiReady) return;
        int k = (int)Math.Round(e.NewValue);
        if (KelvinValueText is not null) KelvinValueText.Text = $"{k}K";
        if (_isSyncingUi) return;

        if (NightModeToggle.IsChecked != true)
        {
            _isSyncingUi = true;
            NightModeToggle.IsChecked = true;
            _isSyncingUi = false;
        }

        _pendingNightOn = true;
        _pendingKelvin = k;
        _nightModeDebounceTimer ??= CreateTimer(40, async () =>
        {
            var res = await SendIpcAsync(new IpcCommandRequest
            {
                Action = "nightmode",
                StringArg = _pendingNightOn ? "on" : "off",
                Value = _pendingKelvin
            });
            SetFooter(res.Message);
        });
        _nightModeDebounceTimer.Stop();
        _nightModeDebounceTimer.Start();
    }

    private void ExtraDimSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isUiReady) return;
        int dim = (int)Math.Round(e.NewValue);
        if (ExtraDimValueText is not null) ExtraDimValueText.Text = $"{dim}%";
        if (_isSyncingUi) return;

        _pendingExtraDim = dim;
        _extraDimDebounceTimer ??= CreateTimer(40, async () =>
        {
            var res = await SendIpcAsync(new IpcCommandRequest
            {
                Action = "extradim",
                Value = _pendingExtraDim
            });
            SetFooter(res.Message);
        });
        _extraDimDebounceTimer.Stop();
        _extraDimDebounceTimer.Start();
    }

    private static DispatcherTimer CreateTimer(int ms, Func<Task> callback)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            await callback();
        };
        return timer;
    }

    private async void DarkModeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi) return;
        bool target = DarkModeToggle.IsChecked == true;
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "darkmode",
            StringArg = target ? "on" : "off"
        });
        SetFooter(res.Message);
    }

    private async void SleepDisplay_Click(object sender, RoutedEventArgs e)
    {
        SetFooter("Putting display to sleep...");
        await SendIpcAsync(new IpcCommandRequest { Action = "power", StringArg = "sleep" });
        Close();
    }

    private void OpenWinNightLight_Click(object sender, RoutedEventArgs e)
    {
        new WindowsThemeService().OpenWindowsNightLightSettings();
    }

    private async void PerfModeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string mode) return;
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "perf",
            StringArg = mode
        });
        SetFooter(res.Message);
    }

    private async void AutoBoostToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isUiReady || _isSyncingUi) return;
        bool on = AutoBoostToggle.IsChecked == true;
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "autoboost",
            StringArg = on ? "on" : "off"
        });
        SetFooter(res.Message);
    }

    private async void AutoBoostTargetBtn_Click(object sender, RoutedEventArgs e)
    {
        string nextTarget = string.Equals(_status.Performance?.AutoBoostTarget, "Ultra", StringComparison.OrdinalIgnoreCase)
            ? "gaming"
            : "ultra";
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "autoboost",
            StringArg = nextTarget
        });
        SetFooter(res.Message);
    }

    private async void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelHardware is null || PanelDisplay is null) return;
        bool hardwareActive = TabHardwareBtn.IsChecked == true;
        PanelHardware.Visibility = hardwareActive ? Visibility.Visible : Visibility.Collapsed;
        PanelDisplay.Visibility = TabDisplayBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelMonitor.Visibility = TabMonitorBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelPlugins.Visibility = TabPluginsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSystem.Visibility = TabSystemBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (!_isSyncingUi)
        {
            string activeTab = hardwareActive ? "Hardware"
                : TabDisplayBtn.IsChecked == true ? "Display"
                : TabMonitorBtn.IsChecked == true ? "Monitor"
                : TabPluginsBtn.IsChecked == true ? "Plugins"
                : "System";
            _ = IpcPipeClient.TrySendAsync(new IpcCommandRequest
            {
                Action = "set-tab",
                StringArg = activeTab
            }, 500);
        }

        if (hardwareActive)
        {
            if (!_telemetryTimer.IsEnabled) _telemetryTimer.Start();
            SetFanAnimationActive(true);
            _ = RefreshTelemetryAsync();
        }
        else
        {
            _telemetryTimer.Stop();
            SetFanAnimationActive(false);
        }

        if (TabSystemBtn.IsChecked == true && !_rgbDiagnosticsLoaded)
        {
            await LoadRgbDiagnosticsAsync();
        }
    }

    private void SetFanAnimationActive(bool active)
    {
        if (active && !_isRenderingHooked)
        {
            _lastRenderSeconds = _animStopwatch.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnCompositionRendering;
            _isRenderingHooked = true;
        }
        else if (!active && _isRenderingHooked)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _isRenderingHooked = false;
        }
    }

    private async Task RefreshTelemetryAsync()
    {
        if (_isSamplingTelemetry) return;
        _isSamplingTelemetry = true;
        try
        {
            bool includeStorage = DetailsTempPanel.Visibility == Visibility.Visible;
            var res = await IpcPipeClient.TrySendAsync(new IpcCommandRequest
            {
                Action = "hw-sample",
                BoolArg = includeStorage
            }, 900);

            if (res?.Status?.Hardware is not null)
            {
                _status.Hardware = res.Status.Hardware;
                if (res.Status.Performance is not null)
                {
                    _status.Performance = res.Status.Performance;
                    SyncPerformanceUi();
                }
                ApplyHardwareSnapshot(res.Status.Hardware);
            }
        }
        finally
        {
            _isSamplingTelemetry = false;
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        double now = _animStopwatch.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastRenderSeconds, 0.0, 0.05);
        _lastRenderSeconds = now;
        if (dt <= 0.0) return;

        double maxDegPerSec = _isJetCoolActive ? 720.0 : 560.0;

        if (_currentCpuFanRpm is > 0f)
        {
            double degPerSec = Math.Clamp(70.0 + _currentCpuFanRpm.Value * 0.22, 90.0, maxDegPerSec);
            CpuFanRotate.Angle = (CpuFanRotate.Angle + degPerSec * dt) % 360.0;
        }

        if (_currentGpuFanRpm is > 0f)
        {
            double degPerSec = Math.Clamp(70.0 + _currentGpuFanRpm.Value * 0.22, 90.0, maxDegPerSec);
            double delta = degPerSec * dt;
            GpuFanLeftRotate.Angle = (GpuFanLeftRotate.Angle + delta) % 360.0;
            GpuFanRightRotate.Angle = (GpuFanRightRotate.Angle + delta) % 360.0;
        }
    }

    private void ApplyHardwareSnapshot(HardwareSnapshot snap)
    {
        _currentCpuFanRpm = snap.CpuFanRpm;
        _currentGpuFanRpm = snap.GpuFanRpm;
        _isJetCoolActive = snap.JetCoolActive;

        string missingSensorReason = !snap.IsPawnIoInstalled
            ? "PawnIO req."
            : !snap.IsElevated
                ? "Admin req."
                : "No sensor";

        CpuModelLabel.Text = snap.CpuName.ToUpperInvariant();
        GpuModelLabel.Text = snap.GpuName.ToUpperInvariant();

        // Overall PC Temp
        if (snap.OverallTempC.HasValue)
        {
            string cleanTrend = snap.OverallTrendText.TrimStart('•', ' ');
            OverallTempBadgeText.Text = $"Overall: {snap.OverallTempC.Value:F1}°C · {cleanTrend}";
            OverallTempBadgeText.Foreground = GetTempBrush(snap.OverallTempC);
        }
        else
        {
            OverallTempBadgeText.Text = "Overall: No sensor";
            OverallTempBadgeText.Foreground = TempUnavailableBrush;
        }

        // CPU Callouts
        CpuRpmText.Text = FormatRpm(snap.CpuFanRpm, missingSensorReason);
        CpuRpmText.Foreground = snap.CpuFanRpm.HasValue ? DdcActiveFgBrush : TempUnavailableBrush;

        CpuCoreTempText.Text = FormatTemp(snap.CpuCoreTempC, missingSensorReason);
        CpuCoreTempText.Foreground = GetTempBrush(snap.CpuCoreTempC);

        CpuHotspotLabelText.Text = snap.CpuHotspotLabel;
        CpuHotspotText.Text = FormatTemp(snap.CpuHotspotTempC, missingSensorReason);
        CpuHotspotText.Foreground = GetTempBrush(snap.CpuHotspotTempC);

        CpuAvgTempText.Text = FormatTemp(snap.CpuAverageTempC ?? snap.CpuCoreTempC, "--");
        CpuAvgTempText.Foreground = GetTempBrush(snap.CpuAverageTempC ?? snap.CpuCoreTempC);
        CpuTrendText.Text = snap.CpuTrendText;
        CpuThermalRing.Stroke = GetTempBrush(snap.CpuCoreTempC ?? snap.CpuHotspotTempC);

        var cpuMetaParts = new List<string>();
        if (snap.CpuLoadPercent.HasValue) cpuMetaParts.Add($"Load {snap.CpuLoadPercent.Value:F0}%");
        if (snap.CpuClockMhz.HasValue) cpuMetaParts.Add($"{snap.CpuClockMhz.Value:F0} MHz");
        if (snap.CpuPowerWatts.HasValue) cpuMetaParts.Add($"{snap.CpuPowerWatts.Value:F0}W");
        CpuLoadPowerText.Text = cpuMetaParts.Count > 0 ? string.Join(" · ", cpuMetaParts) : "Load: --";

        // GPU Callouts
        GpuRpmText.Text = FormatRpm(snap.GpuFanRpm, "No fan sensor");
        GpuRpmText.Foreground = snap.GpuFanRpm is > 0 ? DdcActiveFgBrush : TempUnavailableBrush;

        GpuClockText.Text = snap.GpuCoreClockMhz.HasValue
            ? $"{snap.GpuCoreClockMhz.Value:F0} MHz"
            : "No sensor";

        GpuVramTempText.Text = FormatTemp(snap.GpuVramTempC, "No sensor");
        GpuVramTempText.Foreground = GetTempBrush(snap.GpuVramTempC);

        GpuCoreTempText.Text = FormatTemp(snap.GpuCoreTempC, "No sensor");
        GpuCoreTempText.Foreground = GetTempBrush(snap.GpuCoreTempC);

        GpuAvgTempText.Text = FormatTemp(snap.GpuAverageTempC ?? snap.GpuCoreTempC, "--");
        GpuAvgTempText.Foreground = GetTempBrush(snap.GpuAverageTempC ?? snap.GpuCoreTempC);
        GpuTrendText.Text = snap.GpuTrendText;
        GpuThermalBar.Background = GetTempBrush(snap.GpuCoreTempC ?? snap.GpuVramTempC);

        var gpuMetaParts = new List<string>();
        if (snap.GpuLoadPercent.HasValue) gpuMetaParts.Add($"Load {snap.GpuLoadPercent.Value:F0}%");
        if (snap.GpuPowerWatts.HasValue) gpuMetaParts.Add($"{snap.GpuPowerWatts.Value:F0}W");
        if (snap.GpuVramUsedMb.HasValue) gpuMetaParts.Add($"{snap.GpuVramUsedMb.Value / 1024.0:F1}GB VRAM");
        GpuLoadPowerText.Text = gpuMetaParts.Count > 0 ? string.Join(" · ", gpuMetaParts) : "Load: --";

        // Jet Cool UI State & Glow
        if (snap.JetCoolActive)
        {
            JetCoolBtn.Style = (Style)FindResource("JetCoolActiveStyle");
            JetCoolBtnLabel.Text = $"❄ JET COOLING · {snap.JetCoolRemainingSeconds}s";
            string deltaStr = snap.JetCoolTempDeltaC.HasValue ? $" · {snap.JetCoolTempDeltaC.Value:+0.0;-0.0;0.0}°C" : "";
            JetCoolBtnSubtext.Text = $"Click to Stop{deltaStr}";
            CpuThermalRing.Stroke = JetCoolGlowBrush;
            GpuThermalBar.Background = JetCoolGlowBrush;
        }
        else
        {
            JetCoolBtn.Style = (Style)FindResource("JetCoolIdleStyle");
            JetCoolBtnLabel.Text = "✈ JET COOL";
            JetCoolBtnSubtext.Text = snap.JetCoolControllableFans > 0
                ? $"20s Turbo · {snap.JetCoolControllableFans} PWM fan(s) · Safe"
                : "20s Jet Boost · Safe Auto-Restore";
        }

        // Conditional PawnIO / Admin Unlock Banner
        if (!snap.IsElevated || !snap.IsPawnIoInstalled)
        {
            SensorUnlockBanner.Visibility = Visibility.Visible;
            SetupAutoSensorsBtn.Visibility = Visibility.Visible;
            UnlockAdminBtn.Visibility = snap.IsElevated ? Visibility.Collapsed : Visibility.Visible;
            SensorUnlockText.Text = !snap.IsPawnIoInstalled
                ? "CPU temp & mobo fans need a 1-time sensor setup (no future UAC):"
                : "Enable 1-time auto-elevation (or run Admin once) for CPU & mobo sensors:";
        }
        else
        {
            SensorUnlockBanner.Visibility = Visibility.Collapsed;
        }

        if (DetailsTempPanel.Visibility == Visibility.Visible)
        {
            RenderDetailsPanel(snap.Categories);
        }
    }

    private void RenderDetailsPanel(List<SensorCategory> categories)
    {
        DetailsTempPanel.Children.Clear();
        foreach (var cat in categories)
        {
            var card = new Border
            {
                Background = DetailsCardBgBrush,
                BorderBrush = DetailsCardBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 7)
            };

            var stack = new StackPanel();
            var header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            header.Children.Add(new TextBlock
            {
                Text = cat.Title,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = TempHotBrush
            });
            header.Children.Add(new TextBlock
            {
                Text = cat.Subtitle,
                FontSize = 9.5,
                Foreground = TempUnavailableBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 220
            });
            stack.Children.Add(header);

            foreach (var entry in cat.Entries)
            {
                var row = new Grid { Margin = new Thickness(0, 1.5, 0, 1.5) };
                row.Children.Add(new TextBlock
                {
                    Text = entry.Name,
                    FontSize = 11,
                    Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 230
                });
                row.Children.Add(new TextBlock
                {
                    Text = entry.ValueText,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = entry.NumericTempC.HasValue
                        ? GetTempBrush(entry.NumericTempC)
                        : (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Right
                });
                stack.Children.Add(row);
            }

            card.Child = stack;
            DetailsTempPanel.Children.Add(card);
        }
    }

    private async void JetCoolBtn_Click(object sender, RoutedEventArgs e)
    {
        JetCoolBtn.IsEnabled = false;
        try
        {
            var res = await SendIpcAsync(new IpcCommandRequest
            {
                Action = "jet-cool",
                StringArg = "toggle",
                Value = HardwareTelemetryService.DefaultJetCoolSeconds
            });
            if (res.Status?.Hardware is not null)
            {
                _status.Hardware = res.Status.Hardware;
                ApplyHardwareSnapshot(res.Status.Hardware);
            }
            SetFooter(res.Message);
        }
        finally
        {
            JetCoolBtn.IsEnabled = true;
        }
    }

    private async void DetailsDropdownBtn_Click(object sender, RoutedEventArgs e)
    {
        bool opening = DetailsTempPanel.Visibility != Visibility.Visible;
        DetailsTempPanel.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        DetailsChevronText.Text = opening ? "⌃" : "⌄";
        if (opening)
        {
            await RefreshTelemetryAsync();
        }
    }

    private void SetupAutoSensorsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string scriptPath = Path.Combine(AppContext.BaseDirectory, "Setup-FullSensors.ps1");
            if (!File.Exists(scriptPath))
            {
                SetFooter("Setup-FullSensors.ps1 not found next to MonitorDock.exe.");
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-ExecutionPolicy Bypass -File \"{scriptPath}\"",
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true,
                Verb = "runas"
            });
            Close();
        }
        catch (Exception ex)
        {
            SetFooter($"Auto-sensor setup cancelled: {ex.Message}");
        }
    }

    private void UnlockAdminBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                exePath = Path.Combine(AppContext.BaseDirectory, "MonitorDock.exe");
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--flyout --elevated-relaunch",
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true,
                Verb = "runas"
            });
            Close();
        }
        catch (Exception ex)
        {
            SetFooter($"Admin unlock cancelled: {ex.Message}");
        }
    }

    private static string FormatRpm(float? rpm, string fallback)
    {
        if (!rpm.HasValue) return fallback;
        return rpm.Value <= 0 ? "0 RPM (Idle)" : $"{rpm.Value:N0} RPM";
    }

    private static string FormatTemp(float? tempC, string fallback)
    {
        return tempC.HasValue ? $"{tempC.Value:F1} °C" : fallback;
    }

    private static SolidColorBrush GetTempBrush(float? tempC)
    {
        if (!tempC.HasValue) return TempUnavailableBrush;
        if (tempC.Value > 72f) return TempHotBrush;
        if (tempC.Value >= 50f) return TempWarmBrush;
        return TempCoolBrush;
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        SetFooter("Refreshing monitor capabilities...");
        var res = await SendIpcAsync(new IpcCommandRequest { Action = "refresh" }, 6000);
        SetFooter(res.Success ? "Monitors refreshed." : res.Message);
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        _isPinned = !_isPinned;
        PinGlyph.Opacity = _isPinned ? 1.0 : 0.55;
        SetFooter(_isPinned ? "Flyout pinned open." : "Flyout auto-hide enabled.");
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleSavePreset_Click(object sender, RoutedEventArgs e)
    {
        SavePresetBar.Visibility = SavePresetBar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (SavePresetBar.Visibility == Visibility.Visible)
        {
            PresetNameInput.Text = "Custom";
            PresetNameInput.Focus();
            PresetNameInput.SelectAll();
        }
    }

    private async void ConfirmSavePreset_Click(object sender, RoutedEventArgs e)
    {
        string name = PresetNameInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetFooter("Enter a preset name.");
            return;
        }

        var mon = SelectedMonitor;
        int bVal = _status.BrightnessPercent;
        var preset = new PresetProfile
        {
            Name = name,
            Icon = "⭐",
            Subtitle = $"{bVal}% · {(_status.NightModeEnabled ? $"{_status.NightModeKelvin}K" : "Neutral")}",
            Brightness = bVal,
            Contrast = _status.AutoContrastEnabled
                ? GammaNightModeService.ComputeAutoContrast(bVal)
                : mon?.Contrast,
            NightMode = _status.NightModeEnabled,
            ColorTempK = _status.NightModeKelvin,
            ExtraDimPercent = _status.ExtraDimPercent,
            ColorPresetCode = mon?.ColorPreset,
            RefreshRateHz = mon?.CurrentRefreshRateHz,
            DarkMode = _status.WindowsDarkMode
        };

        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "save-preset",
            PresetArg = preset
        });

        SavePresetBar.Visibility = Visibility.Collapsed;
        SetFooter(res.Message);
    }

    private void CancelSavePreset_Click(object sender, RoutedEventArgs e) => SavePresetBar.Visibility = Visibility.Collapsed;

    private async void ConfirmInputSwitch_Click(object sender, RoutedEventArgs e)
    {
        InputConfirmBar.Visibility = Visibility.Collapsed;
        if (!_pendingInputCode.HasValue || SelectedMonitor is null) return;

        int code = _pendingInputCode.Value;
        _pendingInputCode = null;
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "input",
            MonitorId = SelectedMonitor.Id,
            Value = code
        });
        SetFooter(res.Message);
    }

    private void RequestPowerOff_Click(object sender, RoutedEventArgs e) => PowerConfirmBar.Visibility = Visibility.Visible;

    private async void ConfirmPowerOff_Click(object sender, RoutedEventArgs e)
    {
        PowerConfirmBar.Visibility = Visibility.Collapsed;
        if (SelectedMonitor is null) return;
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "power",
            MonitorId = SelectedMonitor.Id,
            StringArg = "off"
        });
        SetFooter(res.Message);
    }

    private void CancelPendingConfirm_Click(object sender, RoutedEventArgs e)
    {
        _pendingInputCode = null;
        InputConfirmBar.Visibility = Visibility.Collapsed;
        PowerConfirmBar.Visibility = Visibility.Collapsed;
    }

    private async void ResetLuminance_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedMonitor is null) return;
        SetFooter("Resetting brightness/contrast...");
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "reset-luminance",
            MonitorId = SelectedMonitor.Id
        }, 6500);
        SetFooter(res.Message);
    }

    private async void ResetColor_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedMonitor is null) return;
        SetFooter("Resetting colors...");
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "reset-color",
            MonitorId = SelectedMonitor.Id
        }, 6500);
        SetFooter(res.Message);
    }

    private async void ReloadPlugins_Click(object sender, RoutedEventArgs e)
    {
        var res = await SendIpcAsync(new IpcCommandRequest { Action = "reload-plugins" });
        SetFooter(res.Message);
    }

    private void OpenPluginsFolder_Click(object sender, RoutedEventArgs e)
    {
        string appPlugins = Path.Combine(AppContext.BaseDirectory, "plugins");
        string userPlugins = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MonitorDock",
            "plugins");
        string dir = Directory.Exists(appPlugins) ? appPlugins : userPlugins;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private async void StartupToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi) return;
        bool enable = StartupToggle.IsChecked == true;
        string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MonitorDock.exe");
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "startup",
            BoolArg = enable,
            StringArg = exePath
        });
        SetFooter(res.Message);
    }

    private async void HotkeysToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi) return;
        bool enable = HotkeysToggle.IsChecked == true;
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "hotkeys",
            BoolArg = enable
        });
        SetFooter(res.Message);
    }

    private async void HttpBridgeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi) return;
        bool enable = HttpBridgeToggle.IsChecked == true;
        var res = await SendIpcAsync(new IpcCommandRequest
        {
            Action = "httpapi",
            BoolArg = enable
        });
        SetFooter(res.Message);
    }

    private void CopyApiExample_Click(object sender, RoutedEventArgs e)
    {
        int port = _status.LocalHttpPort > 0 ? _status.LocalHttpPort : 47821;
        string sample = $"Invoke-RestMethod -Method Post -Uri http://127.0.0.1:{port}/api/command -ContentType 'application/json' -Body '{{\"action\":\"perf\",\"stringArg\":\"gaming\"}}'";
        System.Windows.Clipboard.SetText(sample);
        SetFooter("Copied PowerShell API snippet to clipboard.");
    }

    private async void RescanRgb_Click(object sender, RoutedEventArgs e)
    {
        await LoadRgbDiagnosticsAsync();
        SetFooter("Re-scanned motherboard and USB RGB devices.");
    }

    private void SetFooter(string text)
    {
        StatusFooterText.Text = text;
    }
}
