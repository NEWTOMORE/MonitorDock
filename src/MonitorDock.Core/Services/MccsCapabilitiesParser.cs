using System.Text.RegularExpressions;
using MonitorDock.Core.Models;

namespace MonitorDock.Core.Services;

/// <summary>
/// Parses MCCS DDC/CI capability strings (e.g. model(RTK)vcp(10 12 14(05 06 08 0B) ...)) into structured metadata.
/// </summary>
public static partial class MccsCapabilitiesParser
{
    public sealed record ParsedCapabilities(
        string ScalerModel,
        string MccsVersion,
        Dictionary<byte, List<byte>> VcpCodes);

    private static readonly Dictionary<string, string> ManufacturerMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DHI"] = "Dahua",
        ["DEL"] = "Dell",
        ["SAM"] = "Samsung",
        ["GSM"] = "LG",
        ["ACI"] = "ASUS",
        ["AUS"] = "ASUS",
        ["MSI"] = "MSI",
        ["BNQ"] = "BenQ",
        ["AOC"] = "AOC",
        ["ACR"] = "Acer",
        ["HWP"] = "HP",
        ["LEN"] = "Lenovo",
        ["PHL"] = "Philips",
        ["VSC"] = "ViewSonic",
        ["GBT"] = "Gigabyte",
        ["GIG"] = "Gigabyte",
        ["IVM"] = "iiyama",
        ["NEC"] = "NEC",
        ["EIZ"] = "EIZO"
    };

    private static readonly Dictionary<int, string> ColorPresetLabels = new()
    {
        [0x01] = "sRGB",
        [0x02] = "Native",
        [0x03] = "4000K",
        [0x04] = "5000K",
        [0x05] = "Warm (6500K)",
        [0x06] = "Standard (7500K)",
        [0x07] = "8200K",
        [0x08] = "Cool (9300K)",
        [0x09] = "10000K",
        [0x0A] = "11500K",
        [0x0B] = "User",
        [0x0C] = "User 2",
        [0x0D] = "User 3"
    };

    private static readonly Dictionary<int, string> InputSourceLabels = new()
    {
        [0x01] = "VGA-1",
        [0x02] = "VGA-2",
        [0x03] = "DVI-1",
        [0x04] = "DVI-2",
        [0x05] = "Composite-1",
        [0x06] = "Composite-2",
        [0x07] = "S-Video-1",
        [0x08] = "S-Video-2",
        [0x09] = "Tuner-1",
        [0x0A] = "Tuner-2",
        [0x0B] = "Tuner-3",
        [0x0C] = "Component-1",
        [0x0D] = "Component-2",
        [0x0E] = "Component-3",
        [0x0F] = "DisplayPort-1",
        [0x10] = "DisplayPort-2",
        [0x11] = "HDMI-1",
        [0x12] = "HDMI-2",
        [0x1B] = "USB-C"
    };

    private static readonly Dictionary<int, string> PowerModeLabels = new()
    {
        [0x01] = "On",
        [0x02] = "Standby",
        [0x03] = "Suspend",
        [0x04] = "Sleep (DPMS Off)",
        [0x05] = "Power Off"
    };

    public static string ResolveManufacturerName(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        return ManufacturerMap.TryGetValue(code.Trim(), out string? fullName)
            ? fullName
            : code.Trim();
    }

    public static string GetColorPresetLabel(int code) =>
        ColorPresetLabels.TryGetValue(code, out string? label) ? label : $"Preset 0x{code:X2}";

    public static string GetInputSourceLabel(int code) =>
        InputSourceLabels.TryGetValue(code, out string? label) ? label : $"Input 0x{code:X2}";

    public static string GetPowerModeLabel(int code) =>
        PowerModeLabels.TryGetValue(code, out string? label) ? label : $"Mode 0x{code:X2}";

    public static ParsedCapabilities Parse(string rawCapabilities)
    {
        var vcpCodes = new Dictionary<byte, List<byte>>();
        if (string.IsNullOrWhiteSpace(rawCapabilities))
        {
            return new ParsedCapabilities(string.Empty, string.Empty, vcpCodes);
        }

        string scalerModel = ExtractTagContent(rawCapabilities, "model");
        string mccsVersion = ExtractTagContent(rawCapabilities, "mccs_ver");
        string vcpBlock = ExtractTagContent(rawCapabilities, "vcp");

        if (!string.IsNullOrWhiteSpace(vcpBlock))
        {
            ParseVcpTokens(vcpBlock, vcpCodes);
        }

        return new ParsedCapabilities(scalerModel, mccsVersion, vcpCodes);
    }

    private static string ExtractTagContent(string input, string tagName)
    {
        var match = Regex.Match(input, $@"(?<![a-zA-Z0-9_]){Regex.Escape(tagName)}\s*\(", RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            return string.Empty;
        }

        int openParen = match.Index + match.Length - 1;
        int depth = 0;
        for (int i = openParen; i < input.Length; i++)
        {
            if (input[i] == '(')
            {
                depth++;
            }
            else if (input[i] == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return input.Substring(openParen + 1, i - openParen - 1).Trim();
                }
            }
        }

        return string.Empty;
    }

    private static void ParseVcpTokens(string vcpBlock, Dictionary<byte, List<byte>> target)
    {
        int i = 0;
        byte? lastCode = null;

        while (i < vcpBlock.Length)
        {
            char c = vcpBlock[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '(')
            {
                int start = i + 1;
                int depth = 1;
                i++;
                while (i < vcpBlock.Length && depth > 0)
                {
                    if (vcpBlock[i] == '(') depth++;
                    else if (vcpBlock[i] == ')') depth--;
                    i++;
                }

                if (lastCode.HasValue)
                {
                    string inner = vcpBlock.Substring(start, Math.Max(0, i - start - 1));
                    var values = ParseHexByteList(inner);
                    target[lastCode.Value] = values;
                }
                continue;
            }

            int tokenStart = i;
            while (i < vcpBlock.Length && !char.IsWhiteSpace(vcpBlock[i]) && vcpBlock[i] != '(' && vcpBlock[i] != ')')
            {
                i++;
            }

            string token = vcpBlock[tokenStart..i];
            if (byte.TryParse(token, System.Globalization.NumberStyles.HexNumber, null, out byte code))
            {
                if (!target.ContainsKey(code))
                {
                    target[code] = [];
                }
                lastCode = code;
            }
            else
            {
                lastCode = null;
            }
        }
    }

    private static List<byte> ParseHexByteList(string text)
    {
        var list = new List<byte>();
        foreach (string part in text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (byte.TryParse(part, System.Globalization.NumberStyles.HexNumber, null, out byte val))
            {
                list.Add(val);
            }
        }
        return list;
    }

    public static List<VcpNamedValue> BuildNamedList(
        Dictionary<byte, List<byte>> vcpMap,
        byte vcpCode,
        Func<int, string> labelResolver)
    {
        if (!vcpMap.TryGetValue(vcpCode, out List<byte>? values) || values.Count == 0)
        {
            return [];
        }

        return values
            .Distinct()
            .Select(v => new VcpNamedValue(v, labelResolver(v)))
            .ToList();
    }
}
