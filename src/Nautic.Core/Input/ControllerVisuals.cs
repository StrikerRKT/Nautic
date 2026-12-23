using System.Globalization;

namespace Nautic.Core.Input;

public enum PadVisual
{
    Generic,

    XboxGeneric,
    Xbox360,
    XboxOne,
    XboxSeries,
    DualShock4,
    DualSense,
    SwitchPro,

    DualShock3,

    GameCube,
}

public sealed record PadIdentity(PadVisual Visual, bool MayBeCompatible, ushort? VendorId, ushort? ProductId)
{
    public static PadIdentity Generic { get; } = new(PadVisual.Generic, false, null, null);
}

public readonly record struct PadPositions(float LeftX, float LeftY, float RightX, float RightY, float LeftTrigger, float RightTrigger)
{
    public static PadPositions Unknown { get; } = new(float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN);
}

public static class ControllerVisuals
{
    public const ushort Microsoft = 0x045E;
    public const ushort Sony = 0x054C;
    public const ushort Nintendo = 0x057E;

    public static PadIdentity Identify(InputDeviceInfo device, int xinputSlots, IReadOnlyList<(ushort VendorId, ushort ProductId)> xinputHidModels)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(xinputHidModels);
        if (device.ModelKey == "xinput")
        {
            if (xinputSlots == 1 && xinputHidModels.Count == 1 && xinputHidModels[0] is (Microsoft, var pid))
            {
                var visual = XboxModel(pid);
                if (visual != PadVisual.XboxGeneric)
                {
                    return new(visual, visual == PadVisual.Xbox360, Microsoft, pid);
                }
            }

            return new(PadVisual.XboxGeneric, false, null, null);
        }

        if (!TryParseHidKey(device.ModelKey, out ushort vendor, out ushort product))
        {
            return PadIdentity.Generic;
        }

        var hid = (vendor, product) switch
        {
            (Sony, 0x05C4 or 0x09CC or 0x0BA0) => PadVisual.DualShock4,
            (Sony, 0x0CE6 or 0x0DF2) => PadVisual.DualSense,
            (Nintendo, 0x2009) => PadVisual.SwitchPro,
            _ => PadVisual.Generic,
        };
        return new(hid, false, vendor, product);
    }

    public static PadVisual XboxModel(ushort productId) => productId switch
    {
        0x028E or 0x0719 => PadVisual.Xbox360,
        0x02D1 or 0x02DD or 0x02E3 or 0x02EA or 0x0B00 or 0x02E0 or 0x02FD => PadVisual.XboxOne,
        0x0B12 or 0x0B13 => PadVisual.XboxSeries,
        _ => PadVisual.XboxGeneric,
    };

    public static bool TryParseHidKey(string? modelKey, out ushort vendorId, out ushort productId)
    {
        vendorId = productId = 0;
        if (modelKey is null || !modelKey.StartsWith("hid:", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = modelKey.Split(':');
        return parts.Length is 3 or 4
            && ushort.TryParse(parts[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out vendorId)
            && ushort.TryParse(parts[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out productId);
    }

    public static string ArtKey(PadVisual visual) => visual switch
    {
        PadVisual.XboxGeneric => "xgen",
        PadVisual.Xbox360 => "x360",
        PadVisual.XboxOne => "xone",
        PadVisual.XboxSeries => "xseries",
        PadVisual.DualShock4 => "ds4",
        PadVisual.DualSense => "ds5",
        PadVisual.SwitchPro => "switch",
        _ => "gen",
    };

    public static PadPositions Positions(InputDeviceInfo device, PadVisual visual, GamepadReading reading)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!reading.Connected)
        {
            return PadPositions.Unknown;
        }

        if (reading.Positions is { } own)
        {
            return own;
        }

        bool sony = visual is PadVisual.DualShock4 or PadVisual.DualSense;
        if (!sony && ArtKey(visual) != "gen")
        {
            return PadPositions.Unknown;
        }

        float Axis(string usage, bool stick)
        {
            for (int i = 0; i < device.Axes.Count && i < reading.Axes.Count; i++)
            {
                if (device.Axes[i].Usage == usage)
                {
                    float v = reading.Axes[i];
                    return float.IsNaN(v) ? float.NaN : stick ? (v * 2) - 1 : v;
                }
            }

            return float.NaN;
        }

        return new(Axis("x", true), Axis("y", true), Axis("z", true), Axis("rz", true),
            sony ? Axis("rx", false) : float.NaN, sony ? Axis("ry", false) : float.NaN);
    }
}
