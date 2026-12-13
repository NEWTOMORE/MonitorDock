using System.Runtime.InteropServices;
using MonitorDock.Core.Models;
using MonitorDock.Core.Native;

namespace MonitorDock.Core.Services;

/// <summary>
/// Reads and switches Windows power plans mapped to minimal Eco / Balanced / Gaming / Ultra profiles.
/// </summary>
public sealed class PowerModeService
{
    private static readonly Guid StandardEcoGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid StandardBalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid StandardHighPerfGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid StandardUltimateGuid = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    private readonly object _lock = new();
    private readonly Dictionary<PerformanceProfile, (Guid Guid, string Name)> _profileMap = [];
    private readonly Dictionary<Guid, (PerformanceProfile Profile, string Name)> _guidMap = [];

    public event Action<PerformanceProfile>? ProfileChanged;

    public PowerModeService()
    {
        RefreshSchemes();
    }

    public void RefreshSchemes()
    {
        lock (_lock)
        {
            _profileMap.Clear();
            _guidMap.Clear();

            var schemes = EnumerateSchemes();

            // Prefer standard GUIDs first, then match by friendly name so custom/duplicated schemes work too.
            AssignProfile(PerformanceProfile.Eco, schemes, StandardEcoGuid, "Power saver", "Power Saver", "Eco");
            AssignProfile(PerformanceProfile.Balanced, schemes, StandardBalancedGuid, "Balanced");
            AssignProfile(PerformanceProfile.Gaming, schemes, StandardHighPerfGuid, "High performance", "High Performance");
            AssignProfile(PerformanceProfile.Ultra, schemes, StandardUltimateGuid, "Ultimate Performance", "Ultimate");

            // Map any remaining schemes by name for accurate live detection.
            foreach (var (guid, name) in schemes)
            {
                if (_guidMap.ContainsKey(guid)) continue;

                if (name.Contains("ultimate", StringComparison.OrdinalIgnoreCase))
                {
                    _guidMap[guid] = (PerformanceProfile.Ultra, name);
                }
                else if (name.Contains("high", StringComparison.OrdinalIgnoreCase))
                {
                    _guidMap[guid] = (PerformanceProfile.Gaming, name);
                }
                else if (name.Contains("saver", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("eco", StringComparison.OrdinalIgnoreCase))
                {
                    _guidMap[guid] = (PerformanceProfile.Eco, name);
                }
                else
                {
                    _guidMap[guid] = (PerformanceProfile.Balanced, name);
                }
            }
        }
    }

    public IReadOnlyList<PerformanceProfile> GetAvailableProfiles()
    {
        lock (_lock)
        {
            return Enum.GetValues<PerformanceProfile>()
                .Where(p => _profileMap.ContainsKey(p))
                .ToList();
        }
    }

    public (PerformanceProfile Profile, string PlanName, Guid SchemeGuid) GetCurrentProfile()
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            uint status = PowrProfNative.PowerGetActiveScheme(IntPtr.Zero, out ptr);
            if (status != PowrProfNative.ERROR_SUCCESS || ptr == IntPtr.Zero)
            {
                return (PerformanceProfile.Balanced, "Balanced", StandardBalancedGuid);
            }

            Guid active = Marshal.PtrToStructure<Guid>(ptr);
            lock (_lock)
            {
                if (_guidMap.TryGetValue(active, out var mapped))
                {
                    return (mapped.Profile, mapped.Name, active);
                }

                string friendly = ReadFriendlyName(active);
                RefreshSchemes();
                if (_guidMap.TryGetValue(active, out mapped))
                {
                    return (mapped.Profile, mapped.Name, active);
                }

                return (PerformanceProfile.Balanced, friendly, active);
            }
        }
        finally
        {
            if (ptr != IntPtr.Zero)
            {
                PowrProfNative.LocalFree(ptr);
            }
        }
    }

    public (bool Success, PerformanceProfile Applied, string Message) SetProfile(PerformanceProfile profile)
    {
        Guid targetGuid;
        string targetName;
        PerformanceProfile resolved = profile;

        lock (_lock)
        {
            if (!_profileMap.TryGetValue(profile, out var target))
            {
                RefreshSchemes();
                if (!_profileMap.TryGetValue(profile, out target))
                {
                    if (profile == PerformanceProfile.Ultra && _profileMap.TryGetValue(PerformanceProfile.Gaming, out target))
                    {
                        resolved = PerformanceProfile.Gaming;
                    }
                    else if (_profileMap.TryGetValue(PerformanceProfile.Balanced, out target))
                    {
                        resolved = PerformanceProfile.Balanced;
                    }
                    else
                    {
                        return (false, profile, $"Power plan for {GetDisplayLabel(profile)} is not available.");
                    }
                }
            }

            targetGuid = target.Guid;
            targetName = target.Name;
        }

        uint res = PowrProfNative.PowerSetActiveScheme(IntPtr.Zero, ref targetGuid);
        if (res != PowrProfNative.ERROR_SUCCESS)
        {
            return (false, resolved, $"Failed to switch power plan (Win32 error {res}).");
        }

        ProfileChanged?.Invoke(resolved);
        return (true, resolved, $"Performance mode: {GetDisplayLabel(resolved)} ({targetName})");
    }

    public static bool TryParseProfile(string? text, out PerformanceProfile profile)
    {
        profile = PerformanceProfile.Balanced;
        if (string.IsNullOrWhiteSpace(text)) return false;

        switch (text.Trim().ToLowerInvariant())
        {
            case "eco":
            case "saver":
            case "powersaver":
            case "power-saver":
            case "battery":
                profile = PerformanceProfile.Eco;
                return true;

            case "balanced":
            case "balance":
            case "normal":
            case "default":
                profile = PerformanceProfile.Balanced;
                return true;

            case "gaming":
            case "game":
            case "high":
            case "highperf":
            case "high-performance":
                profile = PerformanceProfile.Gaming;
                return true;

            case "ultra":
            case "ultimate":
            case "max":
            case "turbo":
                profile = PerformanceProfile.Ultra;
                return true;

            default:
                return false;
        }
    }

    public static string GetDisplayLabel(PerformanceProfile profile) => profile switch
    {
        PerformanceProfile.Eco => "Eco",
        PerformanceProfile.Balanced => "Balanced",
        PerformanceProfile.Gaming => "Gaming",
        PerformanceProfile.Ultra => "Ultra",
        _ => "Balanced"
    };

    private void AssignProfile(
        PerformanceProfile profile,
        List<(Guid Guid, string Name)> schemes,
        Guid preferredGuid,
        params string[] nameHints)
    {
        var match = schemes.FirstOrDefault(s => s.Guid == preferredGuid);
        if (match.Guid == Guid.Empty)
        {
            foreach (string hint in nameHints)
            {
                match = schemes.FirstOrDefault(s => s.Name.Contains(hint, StringComparison.OrdinalIgnoreCase));
                if (match.Guid != Guid.Empty) break;
            }
        }

        if (match.Guid != Guid.Empty)
        {
            _profileMap[profile] = match;
            _guidMap[match.Guid] = (profile, match.Name);
        }
    }

    private static List<(Guid Guid, string Name)> EnumerateSchemes()
    {
        var list = new List<(Guid, string)>();
        uint guidSize = (uint)Marshal.SizeOf<Guid>();
        IntPtr buffer = Marshal.AllocHGlobal((int)guidSize);

        try
        {
            for (uint idx = 0; ; idx++)
            {
                uint size = guidSize;
                uint res = PowrProfNative.PowerEnumerate(
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    PowrProfNative.ACCESS_SCHEME,
                    idx,
                    buffer,
                    ref size);

                if (res == PowrProfNative.ERROR_NO_MORE_ITEMS)
                {
                    break;
                }

                if (res != PowrProfNative.ERROR_SUCCESS)
                {
                    break;
                }

                Guid guid = Marshal.PtrToStructure<Guid>(buffer);
                string name = ReadFriendlyName(guid);
                list.Add((guid, name));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return list;
    }

    private static string ReadFriendlyName(Guid schemeGuid)
    {
        uint size = 0;
        uint res = PowrProfNative.PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
        if ((res != PowrProfNative.ERROR_SUCCESS && res != PowrProfNative.ERROR_MORE_DATA) || size == 0)
        {
            return schemeGuid.ToString();
        }

        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            res = PowrProfNative.PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buf, ref size);
            if (res == PowrProfNative.ERROR_SUCCESS)
            {
                return Marshal.PtrToStringUni(buf)?.TrimEnd('\0') ?? schemeGuid.ToString();
            }
            return schemeGuid.ToString();
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }
}
