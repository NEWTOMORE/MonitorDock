using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using MonitorDock.Core.Models;

namespace MonitorDock.Helpers;

/// <summary>
/// Reads strictly real hardware sensors via LibreHardwareMonitorLib plus Win32 CPU/RAM fallbacks.
/// Primary computer avoids slow USB/SMBus/HDD scans; storage SMART is lazily polled only on demand.
/// </summary>
public sealed class HardwareTelemetryService : IDisposable
{
    public const int DefaultJetCoolSeconds = 20;
    private const int MaxJetCoolSeconds = 25;
    private const float SafeJetCoolDutyPercent = 95f;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    private readonly object _lock = new();
    private readonly Queue<float> _cpuHistory = new();
    private readonly Queue<float> _gpuHistory = new();
    private readonly Queue<float> _overallHistory = new();

    private Computer? _computer;
    private Computer? _storageComputer;
    private List<SensorEntry> _cachedStorageEntries = [];
    private List<(string Name, float Temp)> _cachedStorageTemps = [];
    private DateTime _lastStoragePollUtc = DateTime.MinValue;

    private readonly List<IControl> _activeJetControls = [];
    private System.Threading.Timer? _jetCoolTimer;
    private bool _jetCoolActive;
    private DateTime _jetCoolEndsUtc;
    private float? _jetCoolStartOverallTempC;
    private int _lastControllableFanCount;

    private bool _initialized;
    private bool _disposed;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasPrevCpuTimes;

    public bool IsElevated { get; }
    public bool IsPawnIoInstalled { get; }
    public event Action<bool>? JetCoolAutoCompleted;

    public HardwareTelemetryService()
    {
        IsElevated = CheckIsElevated();
        IsPawnIoInstalled = CheckIsPawnIoInstalled();
        TrySampleWin32CpuLoad();
    }

    public Task InitializeAsync()
    {
        return Task.Run(() =>
        {
            lock (_lock)
            {
                if (_initialized || _disposed) return;
                try
                {
                    var computer = new Computer
                    {
                        IsCpuEnabled = true,
                        IsGpuEnabled = true,
                        IsMotherboardEnabled = true,
                        IsControllerEnabled = false,
                        IsMemoryEnabled = false,
                        IsStorageEnabled = false,
                        IsNetworkEnabled = false,
                        IsBatteryEnabled = false,
                        IsPsuEnabled = false
                    };
                    computer.Open();
                    _computer = computer;

                    // Pre-sample once so the very first flyout open gets warm deltas immediately.
                    foreach (var hw in _computer.Hardware)
                    {
                        UpdateRecursive(hw);
                    }
                }
                catch
                {
                    _computer = null;
                }
                _initialized = true;
            }
        });
    }

    public HardwareSnapshot Sample(bool includeStorage = false)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return new HardwareSnapshot { IsElevated = IsElevated, IsPawnIoInstalled = IsPawnIoInstalled };
            }

            if (_computer is not null)
            {
                foreach (var hw in _computer.Hardware)
                {
                    UpdateRecursive(hw);
                }
            }

            var cpuHw = _computer?.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
            var gpuHw = _computer?.Hardware.FirstOrDefault(h =>
                h.HardwareType is HardwareType.GpuIntel or HardwareType.GpuAmd or HardwareType.GpuNvidia);
            var moboHw = _computer?.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard);

            // --- CPU ---
            string cpuName = cpuHw?.Name ?? ReadCpuNameFromRegistry();
            var cpuSensors = cpuHw is not null ? CollectSensors(cpuHw) : [];
            var cpuTemps = cpuSensors.Where(s => s.SensorType == SensorType.Temperature && IsValidTemp(s.Value)).ToList();

            var cpuCoreSensor = FindBestSensor(cpuTemps, "Core (Tctl/Tdie)", "Package", "Core Average", "Tdie", "Tctl")
                                ?? cpuTemps.FirstOrDefault();
            float? cpuCoreTemp = cpuCoreSensor?.Value;

            var cpuHotspotSensor = FindBestSensor(cpuTemps, "Core Max", "CCD1 (Tdie)", "CCD #1", "Tctl", "Package");
            float? cpuHotspotTemp = cpuHotspotSensor?.Value;
            string cpuHotspotLabel = cpuHotspotSensor?.Name switch
            {
                { } n when n.Contains("Max", StringComparison.OrdinalIgnoreCase) => "Hotspot (Max)",
                { } n when n.Contains("CCD", StringComparison.OrdinalIgnoreCase) => "Hotspot (CCD)",
                { } n when n.Contains("Tctl", StringComparison.OrdinalIgnoreCase) => "Hotspot (Tctl)",
                _ => "Hotspot"
            };
            if (!cpuHotspotTemp.HasValue && cpuTemps.Count > 0)
            {
                var maxTempSensor = cpuTemps.OrderByDescending(s => s.Value!.Value).First();
                cpuHotspotTemp = maxTempSensor.Value;
                cpuHotspotLabel = $"Hotspot ({maxTempSensor.Name})";
            }

            float? cpuAvgTemp = cpuTemps.Count > 0
                ? cpuTemps.Average(s => s.Value!.Value)
                : null;

            float? cpuLoad = FindBestSensor(cpuSensors.Where(s => s.SensorType == SensorType.Load && IsValidReading(s.Value)), "CPU Total", "Total")?.Value
                             ?? TrySampleWin32CpuLoad();
            float? cpuPower = FindBestSensor(cpuSensors.Where(s => s.SensorType == SensorType.Power && IsValidPositive(s.Value, 0.05f)), "Package", "Cores")?.Value;

            var cpuCoreClocks = cpuSensors
                .Where(s => s.SensorType == SensorType.Clock && IsValidPositive(s.Value, 10f) &&
                            s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Value!.Value)
                .ToList();
            float? cpuClock = cpuCoreClocks.Count > 0
                ? cpuCoreClocks.Average()
                : FindBestSensor(cpuSensors.Where(s => s.SensorType == SensorType.Clock && IsValidPositive(s.Value, 10f)), "Bus")?.Value;

            // --- Motherboard & Fans ---
            var moboSensors = moboHw is not null ? CollectSensors(moboHw) : [];
            var fanSensors = moboSensors
                .Where(s => s.SensorType == SensorType.Fan && IsValidReading(s.Value))
                .ToList();

            var cpuFanSensor = FindBestSensor(fanSensors, "CPU", "Fan #1", "Fan 1")
                               ?? fanSensors.FirstOrDefault(s => s.Value!.Value > 0)
                               ?? fanSensors.FirstOrDefault();
            float? cpuFanRpm = cpuFanSensor?.Value;

            // --- GPU ---
            string gpuName = gpuHw?.Name ?? "Intel Arc GPU";
            var gpuSensors = gpuHw is not null ? CollectSensors(gpuHw) : [];
            var gpuTemps = gpuSensors.Where(s => s.SensorType == SensorType.Temperature && IsValidTemp(s.Value)).ToList();

            var gpuCoreSensor = FindBestSensor(gpuTemps, "GPU Core", "Core")
                                ?? gpuTemps.FirstOrDefault(s => !s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase) &&
                                                                !s.Name.Contains("VRAM", StringComparison.OrdinalIgnoreCase));
            float? gpuCoreTemp = gpuCoreSensor?.Value;

            var gpuVramTempSensor = FindBestSensor(gpuTemps, "GPU Memory", "VRAM", "Memory Junction", "Memory");
            float? gpuVramTemp = gpuVramTempSensor?.Value;

            var gpuHotspotSensor = FindBestSensor(gpuTemps, "Hot Spot", "Hotspot", "VR");
            float? gpuHotspotTemp = gpuHotspotSensor?.Value;

            float? gpuAvgTemp = gpuTemps.Count > 0 ? gpuTemps.Average(s => s.Value!.Value) : null;

            var gpuFanSensor = gpuSensors.FirstOrDefault(s => s.SensorType == SensorType.Fan && IsValidReading(s.Value));
            float? gpuFanRpm = gpuFanSensor?.Value;

            var gpuClocks = gpuSensors.Where(s => s.SensorType == SensorType.Clock && IsValidReading(s.Value)).ToList();
            float? gpuCoreClock = FindBestSensor(gpuClocks, "GPU Core", "Core", "Graphics")?.Value ?? gpuClocks.FirstOrDefault()?.Value;
            float? gpuMemClock = FindBestSensor(gpuClocks, "GPU Memory", "Memory", "VRAM")?.Value;

            var gpuLoads = gpuSensors.Where(s => s.SensorType == SensorType.Load && IsValidReading(s.Value)).ToList();
            float? gpuLoad = FindBestSensor(gpuLoads, "GPU Core", "D3D 3D", "Core")?.Value ?? gpuLoads.FirstOrDefault()?.Value;

            float? gpuPower = FindBestSensor(gpuSensors.Where(s => s.SensorType == SensorType.Power && IsValidReading(s.Value)), "GPU Power", "GPU Package", "Total", "Core")?.Value;

            var gpuSmallData = gpuSensors.Where(s => s.SensorType == SensorType.SmallData && IsValidReading(s.Value)).ToList();
            float? gpuVramUsed = FindBestSensor(gpuSmallData, "GPU Memory Used", "D3D Dedicated Memory Used", "Dedicated Memory Used")?.Value;
            float? gpuVramTotal = FindBestSensor(gpuSmallData, "GPU Memory Total")?.Value;

            // --- RAM ---
            var (ramUsedGb, ramTotalGb, ramLoad) = ReadWin32Memory();
            var dimmTempEntries = new List<SensorEntry>();

            // --- Storage (lazy + 15s cache so D: HDD never stalls flyout open) ---
            if (includeStorage)
            {
                PollStorageIfStale();
            }

            // --- Overall PC ---
            var allTemps = CollectAllValidTemps(cpuCoreTemp, gpuCoreTemp, moboSensors);

            float? overallTemp = allTemps.Count > 0 ? allTemps.Average(x => x.Value) : null;
            (string Name, float Value)? peak = allTemps.Count > 0
                ? allTemps.OrderByDescending(x => x.Value).First()
                : null;

            string cpuTrend = UpdateTrend(_cpuHistory, cpuAvgTemp ?? cpuCoreTemp);
            string gpuTrend = UpdateTrend(_gpuHistory, gpuAvgTemp ?? gpuCoreTemp);
            string overallTrend = UpdateTrend(_overallHistory, overallTemp);

            int controllableFans = CollectControllableFanSensors().Count;
            int remainingSec = _jetCoolActive
                ? Math.Max(0, (int)Math.Ceiling((_jetCoolEndsUtc - DateTime.UtcNow).TotalSeconds))
                : 0;
            float? deltaC = (_jetCoolActive && _jetCoolStartOverallTempC.HasValue && overallTemp.HasValue)
                ? (overallTemp.Value - _jetCoolStartOverallTempC.Value)
                : null;

            var categories = BuildCategories(
                overallTemp,
                peak,
                overallTrend,
                cpuName,
                cpuSensors,
                cpuLoad,
                moboHw?.Name ?? "Motherboard",
                moboSensors,
                gpuName,
                gpuSensors,
                ramUsedGb,
                ramTotalGb,
                ramLoad,
                dimmTempEntries,
                _cachedStorageEntries);

            return new HardwareSnapshot
            {
                IsElevated = IsElevated,
                IsPawnIoInstalled = IsPawnIoInstalled,
                CpuName = cpuName,
                CpuFanRpm = cpuFanRpm,
                CpuCoreTempC = cpuCoreTemp,
                CpuHotspotTempC = cpuHotspotTemp,
                CpuHotspotLabel = cpuHotspotLabel,
                CpuAverageTempC = cpuAvgTemp,
                CpuLoadPercent = cpuLoad,
                CpuPowerWatts = cpuPower,
                CpuClockMhz = cpuClock,
                CpuTrendText = cpuTrend,
                GpuName = gpuName,
                GpuFanRpm = gpuFanRpm,
                GpuCoreClockMhz = gpuCoreClock,
                GpuMemoryClockMhz = gpuMemClock,
                GpuVramTempC = gpuVramTemp,
                GpuCoreTempC = gpuCoreTemp,
                GpuHotspotTempC = gpuHotspotTemp,
                GpuAverageTempC = gpuAvgTemp,
                GpuLoadPercent = gpuLoad,
                GpuPowerWatts = gpuPower,
                GpuVramUsedMb = gpuVramUsed,
                GpuVramTotalMb = gpuVramTotal,
                GpuTrendText = gpuTrend,
                RamUsedGb = ramUsedGb,
                RamTotalGb = ramTotalGb,
                RamLoadPercent = ramLoad,
                RamDimmTempSensors = dimmTempEntries,
                OverallTempC = overallTemp,
                PeakTempC = peak?.Value,
                PeakSensorName = peak?.Name,
                OverallTrendText = overallTrend,
                JetCoolActive = _jetCoolActive,
                JetCoolRemainingSeconds = remainingSec,
                JetCoolControllableFans = controllableFans,
                JetCoolTempDeltaC = deltaC,
                Categories = categories
            };
        }
    }

    private void PollStorageIfStale()
    {
        if ((DateTime.UtcNow - _lastStoragePollUtc).TotalSeconds < 15 && _cachedStorageEntries.Count > 0)
        {
            return;
        }

        try
        {
            if (_storageComputer is null)
            {
                _storageComputer = new Computer { IsStorageEnabled = true };
                _storageComputer.Open();
            }

            var entries = new List<SensorEntry>();
            var temps = new List<(string Name, float Temp)>();
            foreach (var st in _storageComputer.Hardware)
            {
                UpdateRecursive(st);
                var stSensors = CollectSensors(st);
                var t = stSensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && IsValidTemp(s.Value));
                if (t is not null)
                {
                    temps.Add((st.Name, t.Value!.Value));
                    entries.Add(new SensorEntry
                    {
                        Name = st.Name,
                        ValueText = $"{t.Value!.Value:F1} °C",
                        NumericTempC = t.Value
                    });
                }
                else
                {
                    entries.Add(new SensorEntry
                    {
                        Name = st.Name,
                        ValueText = IsElevated ? "No SMART temp" : "Admin req."
                    });
                }
            }

            _cachedStorageEntries = entries;
            _cachedStorageTemps = temps;
            _lastStoragePollUtc = DateTime.UtcNow;
        }
        catch
        {
            // Ignore transient storage probe failure.
        }
    }

    private List<SensorCategory> BuildCategories(
        float? overallTemp,
        (string Name, float Value)? peak,
        string overallTrend,
        string cpuName,
        List<ISensor> cpuSensors,
        float? cpuLoad,
        string moboName,
        List<ISensor> moboSensors,
        string gpuName,
        List<ISensor> gpuSensors,
        float? ramUsedGb,
        float? ramTotalGb,
        float? ramLoad,
        List<SensorEntry> dimmTempEntries,
        List<SensorEntry> storageEntries)
    {
        var list = new List<SensorCategory>();

        // 1. Overall PC
        var overallEntries = new List<SensorEntry>
        {
            new()
            {
                Name = "Overall Average Temp",
                ValueText = overallTemp.HasValue ? $"{overallTemp.Value:F1} °C ({overallTrend})" : "Waiting for thermal sensors",
                NumericTempC = overallTemp
            },
            new()
            {
                Name = "Hottest Sensor",
                ValueText = peak.HasValue ? $"{peak.Value.Value:F1} °C ({peak.Value.Name})" : "No thermal sensor",
                NumericTempC = peak?.Value
            }
        };
        list.Add(new SensorCategory { Title = "OVERALL PC", Subtitle = "Live thermal summary", Entries = overallEntries });

        // 2. CPU
        var cpuEntries = new List<SensorEntry>();
        if (cpuLoad.HasValue)
        {
            cpuEntries.Add(new SensorEntry { Name = "CPU Utilization", ValueText = $"{cpuLoad.Value:F1} %" });
        }
        foreach (var s in cpuSensors.Where(x => (x.SensorType == SensorType.Temperature && IsValidTemp(x.Value)) ||
                                                (x.SensorType == SensorType.Power && IsValidPositive(x.Value, 0.05f))))
        {
            cpuEntries.Add(new SensorEntry
            {
                Name = s.Name,
                ValueText = FormatSensorValue(s),
                NumericTempC = s.SensorType == SensorType.Temperature ? s.Value : null
            });
        }
        var cpuClocks = cpuSensors.Where(x => x.SensorType == SensorType.Clock && IsValidPositive(x.Value, 10f) && x.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)).ToList();
        if (cpuClocks.Count > 0)
        {
            cpuEntries.Add(new SensorEntry
            {
                Name = "Core Clock (Avg / Max)",
                ValueText = $"{cpuClocks.Average(c => c.Value!.Value):F0} / {cpuClocks.Max(c => c.Value!.Value):F0} MHz"
            });
        }
        if (cpuEntries.All(e => !e.NumericTempC.HasValue))
        {
            cpuEntries.Add(new SensorEntry
            {
                Name = "CPU Thermal Sensors",
                ValueText = !IsPawnIoInstalled ? "Requires PawnIO" : !IsElevated ? "Requires Admin" : "Unavailable"
            });
        }
        list.Add(new SensorCategory { Title = "CPU", Subtitle = cpuName, Entries = cpuEntries });

        // 3. GPU
        var gpuEntries = new List<SensorEntry>();
        foreach (var s in gpuSensors.Where(x => IsValidReading(x.Value) &&
                                                x.SensorType is SensorType.Temperature or SensorType.Fan or SensorType.Clock or SensorType.Power or SensorType.Load or SensorType.SmallData))
        {
            gpuEntries.Add(new SensorEntry
            {
                Name = s.Name,
                ValueText = FormatSensorValue(s),
                NumericTempC = s.SensorType == SensorType.Temperature ? s.Value : null
            });
        }
        if (gpuEntries.Count == 0)
        {
            gpuEntries.Add(new SensorEntry { Name = "GPU Sensors", ValueText = "No telemetry reported by driver" });
        }
        list.Add(new SensorCategory { Title = "GPU", Subtitle = gpuName, Entries = gpuEntries });

        // 4. Motherboard & Fans
        var moboEntries = moboSensors
            .Where(x => IsValidReading(x.Value) && x.SensorType is SensorType.Temperature or SensorType.Fan)
            .Select(x => new SensorEntry
            {
                Name = x.Name,
                ValueText = FormatSensorValue(x),
                NumericTempC = x.SensorType == SensorType.Temperature ? x.Value : null
            })
            .ToList();
        if (moboEntries.Count == 0)
        {
            moboEntries.Add(new SensorEntry
            {
                Name = "Super I/O Fans & Board Temps",
                ValueText = !IsPawnIoInstalled ? "Requires PawnIO" : !IsElevated ? "Requires Admin" : "No Super I/O sensors"
            });
        }
        list.Add(new SensorCategory { Title = "MOTHERBOARD & FANS", Subtitle = moboName, Entries = moboEntries });

        // 5. RAM
        var ramEntries = new List<SensorEntry>();
        if (ramUsedGb.HasValue && ramTotalGb.HasValue)
        {
            ramEntries.Add(new SensorEntry
            {
                Name = "Memory Used",
                ValueText = $"{ramUsedGb.Value:F2} / {ramTotalGb.Value:F2} GB ({ramLoad ?? 0:F0}%)"
            });
        }
        if (dimmTempEntries.Count > 0)
        {
            ramEntries.AddRange(dimmTempEntries);
        }
        else
        {
            ramEntries.Add(new SensorEntry
            {
                Name = "DIMM Thermal Sensors",
                ValueText = "No thermal sensor on DDR4 DIMMs"
            });
        }
        list.Add(new SensorCategory { Title = "RAM", Subtitle = "DDR4 Dual-Channel", Entries = ramEntries });

        // 6. Storage
        if (storageEntries.Count > 0)
        {
            list.Add(new SensorCategory { Title = "STORAGE", Subtitle = "NVMe & SATA Drives", Entries = storageEntries });
        }

        return list;
    }

    private static string FormatSensorValue(ISensor sensor)
    {
        float v = sensor.Value!.Value;
        return sensor.SensorType switch
        {
            SensorType.Temperature => $"{v:F1} °C",
            SensorType.Fan => v == 0 ? "0 RPM (Idle)" : $"{v:F0} RPM",
            SensorType.Clock => $"{v:F0} MHz",
            SensorType.Power => $"{v:F1} W",
            SensorType.Load => $"{v:F1} %",
            SensorType.SmallData => $"{v:F0} MB",
            SensorType.Data => $"{v:F2} GB",
            _ => $"{v:F1}"
        };
    }

    private static string UpdateTrend(Queue<float> history, float? current)
    {
        if (!current.HasValue) return "—";
        history.Enqueue(current.Value);
        while (history.Count > 12)
        {
            history.Dequeue();
        }

        if (history.Count < 3) return "• Steady";
        float oldest = history.Peek();
        float delta = current.Value - oldest;
        if (delta <= -0.6f) return "↓ Cooling";
        if (delta >= 0.6f) return "↑ Heating";
        return "• Steady";
    }

    private static void UpdateRecursive(IHardware hardware)
    {
        try
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware)
            {
                UpdateRecursive(sub);
            }
        }
        catch
        {
            // Ignore transient sub-hardware poll errors.
        }
    }

    private static List<ISensor> CollectSensors(IHardware hardware)
    {
        var result = new List<ISensor>();
        result.AddRange(hardware.Sensors);
        foreach (var sub in hardware.SubHardware)
        {
            result.AddRange(CollectSensors(sub));
        }
        return result;
    }

    private static ISensor? FindBestSensor(IEnumerable<ISensor> sensors, params string[] hints)
    {
        var list = sensors as IList<ISensor> ?? sensors.ToList();
        foreach (string hint in hints)
        {
            var exact = list.FirstOrDefault(s => string.Equals(s.Name, hint, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }
        foreach (string hint in hints)
        {
            var partial = list.FirstOrDefault(s => s.Name.Contains(hint, StringComparison.OrdinalIgnoreCase));
            if (partial is not null) return partial;
        }
        return null;
    }

    private static bool IsValidReading(float? val) => val.HasValue && !float.IsNaN(val.Value) && !float.IsInfinity(val.Value);
    private static bool IsValidTemp(float? val) => IsValidReading(val) && val!.Value > 0.5f && val.Value < 150f;
    private static bool IsValidPositive(float? val, float min) => IsValidReading(val) && val!.Value >= min;

    private float? TrySampleWin32CpuLoad()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return null;
        }

        ulong idle = FileTimeToUInt64(idleFt);
        ulong kernel = FileTimeToUInt64(kernelFt);
        ulong user = FileTimeToUInt64(userFt);

        if (!_hasPrevCpuTimes)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasPrevCpuTimes = true;
            return null;
        }

        ulong idleDiff = idle - _prevIdle;
        ulong kernelDiff = kernel - _prevKernel;
        ulong userDiff = user - _prevUser;
        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        ulong total = kernelDiff + userDiff;
        if (total == 0) return null;

        float busy = (float)((total - idleDiff) * 100.0 / total);
        return Math.Clamp(busy, 0f, 100f);
    }

    private static ulong FileTimeToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    private static (float? UsedGb, float? TotalGb, float? LoadPct) ReadWin32Memory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
        {
            return (null, null, null);
        }

        const double gbDiv = 1024.0 * 1024.0 * 1024.0;
        float totalGb = (float)(mem.ullTotalPhys / gbDiv);
        float usedGb = (float)((mem.ullTotalPhys - mem.ullAvailPhys) / gbDiv);
        float pct = mem.dwMemoryLoad;
        return (usedGb, totalGb, pct);
    }

    private static string ReadCpuNameFromRegistry()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            return key?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? "AMD Ryzen CPU";
        }
        catch
        {
            return "CPU";
        }
    }

    private static bool CheckIsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static bool CheckIsPawnIoInstalled()
    {
        try
        {
            using var svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO", writable: false);
            if (svc is not null) return true;
            return Directory.Exists(@"C:\Program Files\PawnIO");
        }
        catch
        {
            return false;
        }
    }

    public (bool Active, int RemainingSeconds, int ControlledFans, string Message) StartJetCool(int durationSeconds = DefaultJetCoolSeconds)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return (false, 0, 0, "Telemetry service unavailable.");
            }

            durationSeconds = Math.Clamp(durationSeconds, 5, MaxJetCoolSeconds);

            if (_computer is null)
            {
                try
                {
                    var computer = new Computer
                    {
                        IsCpuEnabled = true,
                        IsGpuEnabled = true,
                        IsMotherboardEnabled = true,
                        IsControllerEnabled = false,
                        IsMemoryEnabled = false,
                        IsStorageEnabled = false,
                        IsNetworkEnabled = false,
                        IsBatteryEnabled = false,
                        IsPsuEnabled = false
                    };
                    computer.Open();
                    _computer = computer;
                    foreach (var hw in _computer.Hardware)
                    {
                        UpdateRecursive(hw);
                    }
                }
                catch
                {
                    return (false, 0, 0, "Unable to access hardware fan controls.");
                }
            }
            else
            {
                foreach (var hw in _computer.Hardware)
                {
                    UpdateRecursive(hw);
                }
            }

            RestoreControlsLocked();
            _jetCoolStartOverallTempC = ComputeCurrentOverallTempLocked();

            var fanControls = CollectControllableFanSensors();
            foreach (var sensor in fanControls)
            {
                var ctrl = sensor.Control;
                if (ctrl is null) continue;
                try
                {
                    float minBound = Math.Max(50f, ctrl.MinSoftwareValue);
                    float maxBound = Math.Max(minBound, Math.Min(100f, ctrl.MaxSoftwareValue));
                    float safeTarget = Math.Clamp(SafeJetCoolDutyPercent, minBound, maxBound);
                    ctrl.SetSoftware(safeTarget);
                    _activeJetControls.Add(ctrl);
                }
                catch
                {
                    // Skip locked or read-only PWM header without failing the rest.
                }
            }

            _jetCoolActive = true;
            _jetCoolEndsUtc = DateTime.UtcNow.AddSeconds(durationSeconds);
            _jetCoolTimer = new System.Threading.Timer(
                _ => OnJetCoolTimerExpired(),
                null,
                TimeSpan.FromSeconds(durationSeconds),
                Timeout.InfiniteTimeSpan);

            string message = _activeJetControls.Count > 0
                ? $"Jet Cool active ({durationSeconds}s) — {_activeJetControls.Count} fan channel(s) boosted to {SafeJetCoolDutyPercent:F0}% (auto-restores)."
                : $"Jet Cool ({durationSeconds}s) — BIOS/driver locked software PWM (audio + live monitor only).";

            return (true, durationSeconds, _activeJetControls.Count, message);
        }
    }

    public (bool WasActive, string Message) StopJetCool()
    {
        lock (_lock)
        {
            bool wasActive = _jetCoolActive;
            RestoreControlsLocked();
            return (wasActive, wasActive
                ? "Jet Cool stopped — fans restored to BIOS/auto curve."
                : "Jet Cool is not active.");
        }
    }

    public (bool Active, int RemainingSeconds, int ControlledFans, string Message) ToggleJetCool(int durationSeconds = DefaultJetCoolSeconds)
    {
        lock (_lock)
        {
            if (_jetCoolActive)
            {
                RestoreControlsLocked();
                return (false, 0, _lastControllableFanCount, "Jet Cool stopped — fans restored to BIOS/auto curve.");
            }

            return StartJetCool(durationSeconds);
        }
    }

    private void OnJetCoolTimerExpired()
    {
        bool completed = false;
        lock (_lock)
        {
            if (_jetCoolActive)
            {
                RestoreControlsLocked();
                completed = true;
            }
        }

        if (completed)
        {
            JetCoolAutoCompleted?.Invoke(true);
        }
    }

    private void RestoreControlsLocked()
    {
        try { _jetCoolTimer?.Dispose(); } catch { }
        _jetCoolTimer = null;

        foreach (var ctrl in _activeJetControls)
        {
            try
            {
                ctrl.SetDefault();
            }
            catch
            {
                // Best-effort restore on hardware channels.
            }
        }

        _activeJetControls.Clear();
        _jetCoolActive = false;
        _jetCoolEndsUtc = DateTime.MinValue;
        _jetCoolStartOverallTempC = null;
    }

    private List<ISensor> CollectControllableFanSensors()
    {
        var controls = new List<ISensor>();
        if (_computer is null)
        {
            _lastControllableFanCount = 0;
            return controls;
        }

        foreach (var hw in _computer.Hardware)
        {
            if (hw.HardwareType is HardwareType.Motherboard or HardwareType.GpuIntel or HardwareType.GpuAmd or HardwareType.GpuNvidia)
            {
                controls.AddRange(CollectSensors(hw).Where(s => s.SensorType == SensorType.Control && s.Control is not null));
            }
        }

        _lastControllableFanCount = controls.Count;
        return controls;
    }

    private List<(string Name, float Value)> CollectAllValidTemps(float? cpuCoreTemp, float? gpuCoreTemp, List<ISensor> moboSensors)
    {
        var allTemps = new List<(string Name, float Value)>();
        if (cpuCoreTemp.HasValue) allTemps.Add(("CPU", cpuCoreTemp.Value));
        if (gpuCoreTemp.HasValue) allTemps.Add(("GPU", gpuCoreTemp.Value));
        foreach (var mt in moboSensors.Where(s => s.SensorType == SensorType.Temperature && IsValidTemp(s.Value)))
        {
            allTemps.Add((mt.Name, mt.Value!.Value));
        }
        foreach (var st in _cachedStorageTemps)
        {
            allTemps.Add(st);
        }
        return allTemps;
    }

    private float? ComputeCurrentOverallTempLocked()
    {
        var cpuHw = _computer?.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        var gpuHw = _computer?.Hardware.FirstOrDefault(h =>
            h.HardwareType is HardwareType.GpuIntel or HardwareType.GpuAmd or HardwareType.GpuNvidia);
        var moboHw = _computer?.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard);

        var cpuTemps = cpuHw is not null
            ? CollectSensors(cpuHw).Where(s => s.SensorType == SensorType.Temperature && IsValidTemp(s.Value)).ToList()
            : [];
        float? cpuCore = (FindBestSensor(cpuTemps, "Core (Tctl/Tdie)", "Package", "Core Average", "Tdie", "Tctl") ?? cpuTemps.FirstOrDefault())?.Value;

        var gpuTemps = gpuHw is not null
            ? CollectSensors(gpuHw).Where(s => s.SensorType == SensorType.Temperature && IsValidTemp(s.Value)).ToList()
            : [];
        float? gpuCore = (FindBestSensor(gpuTemps, "GPU Core", "Core")
                          ?? gpuTemps.FirstOrDefault(s => !s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase) &&
                                                          !s.Name.Contains("VRAM", StringComparison.OrdinalIgnoreCase)))?.Value;

        var moboSensors = moboHw is not null ? CollectSensors(moboHw) : [];
        var all = CollectAllValidTemps(cpuCore, gpuCore, moboSensors);
        return all.Count > 0 ? all.Average(x => x.Value) : null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            RestoreControlsLocked();
            try
            {
                _computer?.Close();
                _storageComputer?.Close();
            }
            catch
            {
                // Ignore close errors.
            }
            _computer = null;
            _storageComputer = null;
        }
    }
}
