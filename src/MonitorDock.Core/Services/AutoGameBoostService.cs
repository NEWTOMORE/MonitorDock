using System.Runtime.InteropServices;
using System.Text;
using MonitorDock.Core.Models;

namespace MonitorDock.Core.Services;

/// <summary>
/// Event-driven, low-overhead foreground monitor that automatically switches to Gaming/Ultra
/// when a fullscreen game or BlueStacks emulator is active, then restores the prior plan.
/// </summary>
public sealed class AutoGameBoostService : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int GWL_STYLE = -16;
    private const int WS_CAPTION = 0x00C00000;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int RevertGraceMs = 8000;
    private const int ActiveCheckMs = 5000;

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "chrome", "msedge", "opera", "firefox", "brave", "vivaldi",
        "vlc", "mpv", "mpc-hc64", "potplayer64", "wmplayer", "video.ui",
        "code", "devenv", "antigravity", "windowsterminal", "powershell", "pwsh", "cmd",
        "notepad", "notepad++", "discord", "whatsapp.root", "ms-teams", "teams",
        "obs64", "blender", "capcut", "paintdotnet", "taskmgr", "applicationframehost",
        "shellexperiencehost", "searchhost", "startmenuexperiencehost", "lockapp",
        "monitordock", "intelgraphicssoftware", "systemsettings"
    };

    private static readonly HashSet<string> KnownEmulatorProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "hd-player", "bluestacks", "dnplayer", "nemuplayer", "ldvboxheadless", "crosvm"
    };

    private static readonly string[] GamePathMarkers =
    [
        @"\games\",
        @"\steamapps\",
        @"\epic games\",
        @"\riot games\",
        @"\ubisoft\",
        @"\ea games\",
        @"\gog galaxy\",
        @"\xboxgames\",
        "fitgirl"
    ];

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    private readonly PowerModeService _powerModeService;
    private readonly SettingsService _settingsService;
    private readonly WinEventDelegate _winEventDelegate;
    private readonly System.Threading.Timer _timer;
    private readonly object _lock = new();

    private IntPtr _hookHandle;
    private bool _enabled;
    private bool _disposed;
    private PerformanceProfile _preBoostProfile = PerformanceProfile.Balanced;
    private DateTime _nonGameSinceUtc = DateTime.MinValue;

    public bool IsBoostActive { get; private set; }
    public string? ActiveGameName { get; private set; }

    public event Action? BoostStateChanged;

    public AutoGameBoostService(PowerModeService powerModeService, SettingsService settingsService)
    {
        _powerModeService = powerModeService;
        _settingsService = settingsService;
        _winEventDelegate = OnForegroundChanged;
        _timer = new System.Threading.Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        _enabled = _settingsService.Current.AutoGameBoostEnabled;
    }

    /// <summary>
    /// Must be called on the UI dispatcher thread so SetWinEventHook receives foreground change events.
    /// </summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _enabled = _settingsService.Current.AutoGameBoostEnabled;

            if (_enabled && _hookHandle == IntPtr.Zero)
            {
                InstallHook();
                EvaluateForeground();
            }
        }
    }

    public void SetEnabled(bool enabled)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_disposed) return;
            _enabled = enabled;

            if (enabled)
            {
                if (_hookHandle == IntPtr.Zero)
                {
                    InstallHook();
                }
                EvaluateForeground();
            }
            else
            {
                RemoveHook();
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
                _nonGameSinceUtc = DateTime.MinValue;
                if (IsBoostActive)
                {
                    RestorePreBoostLocked();
                    changed = true;
                }
            }
        }

        if (changed)
        {
            BoostStateChanged?.Invoke();
        }
    }

    public void NotifyManualProfileSelection(PerformanceProfile profile)
    {
        bool changed = false;
        lock (_lock)
        {
            _preBoostProfile = profile;
            _nonGameSinceUtc = DateTime.MinValue;
            if (IsBoostActive)
            {
                IsBoostActive = false;
                ActiveGameName = null;
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
                changed = true;
            }
        }

        if (changed)
        {
            BoostStateChanged?.Invoke();
        }
    }

    private void InstallHook()
    {
        _hookHandle = SetWinEventHook(
            EVENT_SYSTEM_FOREGROUND,
            EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventDelegate,
            0,
            0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    }

    private void RemoveHook()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWinEvent(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private void OnForegroundChanged(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        lock (_lock)
        {
            if (!_enabled || _disposed) return;
            EvaluateForeground(hwnd);
        }
    }

    private void OnTimerTick(object? state)
    {
        bool raise = false;
        lock (_lock)
        {
            if (!_enabled || _disposed || !IsBoostActive)
            {
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }

            if (TryDetectForegroundGame(GetForegroundWindow(), out string? gameName))
            {
                _nonGameSinceUtc = DateTime.MinValue;
                if (!string.Equals(ActiveGameName, gameName, StringComparison.OrdinalIgnoreCase))
                {
                    ActiveGameName = gameName;
                    raise = true;
                }
                _timer.Change(ActiveCheckMs, Timeout.Infinite);
            }
            else
            {
                if (_nonGameSinceUtc == DateTime.MinValue)
                {
                    _nonGameSinceUtc = DateTime.UtcNow;
                }

                double elapsedMs = (DateTime.UtcNow - _nonGameSinceUtc).TotalMilliseconds;
                if (elapsedMs >= RevertGraceMs)
                {
                    RestorePreBoostLocked();
                    raise = true;
                }
                else
                {
                    int remaining = Math.Max(500, RevertGraceMs - (int)elapsedMs);
                    _timer.Change(remaining, Timeout.Infinite);
                }
            }
        }

        if (raise)
        {
            BoostStateChanged?.Invoke();
        }
    }

    private void EvaluateForeground(IntPtr hwnd = default)
    {
        if (hwnd == IntPtr.Zero)
        {
            hwnd = GetForegroundWindow();
        }

        bool isGame = TryDetectForegroundGame(hwnd, out string? gameName);
        if (isGame)
        {
            _nonGameSinceUtc = DateTime.MinValue;
            PerformanceProfile target = PowerModeService.TryParseProfile(_settingsService.Current.AutoBoostTargetMode, out var parsed)
                ? parsed
                : PerformanceProfile.Gaming;
            if (target is PerformanceProfile.Eco or PerformanceProfile.Balanced)
            {
                target = PerformanceProfile.Gaming;
            }

            bool stateChanged = false;
            if (!IsBoostActive)
            {
                var current = _powerModeService.GetCurrentProfile().Profile;
                _preBoostProfile = current;
                if (current != target)
                {
                    _powerModeService.SetProfile(target);
                }
                IsBoostActive = true;
                ActiveGameName = gameName;
                stateChanged = true;
            }
            else if (!string.Equals(ActiveGameName, gameName, StringComparison.OrdinalIgnoreCase))
            {
                ActiveGameName = gameName;
                stateChanged = true;
            }

            _timer.Change(ActiveCheckMs, Timeout.Infinite);
            if (stateChanged)
            {
                BoostStateChanged?.Invoke();
            }
        }
        else if (IsBoostActive)
        {
            if (_nonGameSinceUtc == DateTime.MinValue)
            {
                _nonGameSinceUtc = DateTime.UtcNow;
            }
            _timer.Change(RevertGraceMs, Timeout.Infinite);
        }
        else
        {
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void RestorePreBoostLocked()
    {
        PerformanceProfile restoreTo = _preBoostProfile;
        IsBoostActive = false;
        ActiveGameName = null;
        _nonGameSinceUtc = DateTime.MinValue;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);

        if (_powerModeService.GetCurrentProfile().Profile != restoreTo)
        {
            _powerModeService.SetProfile(restoreTo);
        }
    }

    private bool TryDetectForegroundGame(IntPtr hwnd, out string? gameName)
    {
        gameName = null;
        if (hwnd == IntPtr.Zero || IsIconic(hwnd))
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;

        string? exePath = TryGetProcessPath(pid);
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        string procName = Path.GetFileNameWithoutExtension(exePath);
        if (string.IsNullOrWhiteSpace(procName) || IgnoredProcesses.Contains(procName))
        {
            return false;
        }

        if (KnownEmulatorProcesses.Contains(procName) ||
            _settingsService.Current.CustomGameProcesses.Any(p => string.Equals(p, procName, StringComparison.OrdinalIgnoreCase)))
        {
            gameName = procName;
            return true;
        }

        if (SHQueryUserNotificationState(out int quns) == 0 && quns == QUNS_RUNNING_D3D_FULL_SCREEN)
        {
            gameName = procName;
            return true;
        }

        if (!IsWindowCoveringMonitor(hwnd))
        {
            return false;
        }

        if (IsGamePath(exePath))
        {
            gameName = procName;
            return true;
        }

        int style = GetWindowLong(hwnd, GWL_STYLE);
        if ((style & WS_CAPTION) == 0)
        {
            gameName = procName;
            return true;
        }

        return false;
    }

    private static bool IsWindowCoveringMonitor(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out RECT rect)) return false;
        IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return false;

        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(hMon, ref mi)) return false;

        return rect.Left <= mi.rcMonitor.Left &&
               rect.Top <= mi.rcMonitor.Top &&
               rect.Right >= mi.rcMonitor.Right &&
               rect.Bottom >= mi.rcMonitor.Bottom;
    }

    private static bool IsGamePath(string exePath)
    {
        foreach (string marker in GamePathMarkers)
        {
            if (exePath.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (exePath.StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase))
        {
            if (!exePath.StartsWith(@"D:\pc condition report\", StringComparison.OrdinalIgnoreCase) &&
                !exePath.StartsWith(@"D:\AI_Toolkit\", StringComparison.OrdinalIgnoreCase) &&
                !exePath.StartsWith(@"D:\download\", StringComparison.OrdinalIgnoreCase) &&
                !exePath.StartsWith(@"D:\web series\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? TryGetProcessPath(uint pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;

        try
        {
            var sb = new StringBuilder(512);
            uint len = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(handle, 0, sb, ref len) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            RemoveHook();
            _timer.Dispose();
            if (IsBoostActive)
            {
                RestorePreBoostLocked();
            }
        }
    }
}
