using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Nautic.Platform.Windows.Hid;

public readonly record struct HidButtonCap(ushort UsagePage, byte ReportId, ushort UsageMin, ushort UsageMax);

public readonly record struct HidValueCap(ushort UsagePage, byte ReportId, ushort Usage, int LogicalMin, int LogicalMax, ushort BitSize, ushort ReportCount);

public enum HidControlKind
{
    Button,
    HatUp,
    HatDown,
    HatLeft,
    HatRight,
    AxisPositive,
    AxisNegative,
}

public enum HidAxisRole
{
    Unknown,

    Stick,

    Trigger,
}

public sealed record HidControl(string Id, string Label, HidControlKind Kind, ushort Usage, byte ReportId, int ValueIndex)
{
    public bool IsTrigger { get; init; }

    public string? DigitalTwin { get; init; }
}

public sealed record HidValueInput(ushort UsagePage, ushort Usage, byte ReportId, int LogicalMin, int LogicalMax, ushort BitSize, bool IsHat, int FirstControl, int ControlCount);

public sealed record HidAxis(ushort UsagePage, ushort Usage, byte ReportId, int LogicalMin, int LogicalMax, ushort BitSize, string Name, string Label, HidAxisRole Role);

public interface IHidReportReader
{
    bool TryReadButtons(Span<ushort> usages, out int count);

    bool TryReadValue(ushort usagePage, ushort usage, out uint value);
}

public enum HidReportFamily
{
    None,
    DualShock4,
    DualSense,
    SwitchPro,
}

public sealed record HidKnownAxis(string Label, HidAxisRole Role, string? DigitalTwin = null);

public sealed record HidKnownModel(string Name, IReadOnlyDictionary<ushort, string> ButtonLabels, string HatLabel, IReadOnlyList<string> DefaultCombination)
{
    public IReadOnlySet<ushort> TriggerButtons { get; init; } = new HashSet<ushort>();

    public IReadOnlyDictionary<string, HidKnownAxis> Axes { get; init; } = new Dictionary<string, HidKnownAxis>();

    public HidReportFamily Family { get; init; }
}

public readonly record struct HidDecodedReport(uint Buttons, byte Hat, byte X, byte Y, byte Z, byte Rz, byte Rx, byte Ry)
{
    public bool AxesUnknown { get; init; }
}

public sealed class HidLayout
{
    public const int MaximumControls = 128;
    public const int MaximumAxes = 16;
    public const ushort UsagePageGenericDesktop = 0x01;
    public const ushort UsagePageSimulation = 0x02;
    public const ushort UsagePageButton = 0x09;
    public const ushort UsagePageSensors = 0x20;
    public const ushort UsageHat = 0x39;
    private const int MaximumButtons = 64;
    private const int MaximumHats = 4;

    private static readonly string[] AxisNames = ["x", "y", "z", "rx", "ry", "rz", "slider", "dial", "wheel"];

    private readonly Dictionary<(byte ReportId, ushort Usage), int> _buttons = [];
    private readonly Dictionary<byte, UInt128> _buttonMasks = [];
    private readonly int[] _buttonByUsage = new int[33];

    private HidLayout(IReadOnlyList<HidControl> controls, IReadOnlyList<HidValueInput> hats, IReadOnlyList<HidAxis> axes, IReadOnlyList<string> ignored, bool usesReportIds, HidKnownModel? known)
    {
        Controls = controls;
        Hats = hats;
        Axes = axes;
        IgnoredInputs = ignored;
        UsesReportIds = usesReportIds;
        KnownModel = known;
        Array.Fill(_buttonByUsage, -1);
        for (int i = 0; i < controls.Count; i++)
        {
            if (controls[i].Kind == HidControlKind.Button)
            {
                _buttons[(controls[i].ReportId, controls[i].Usage)] = i;
                _buttonMasks[controls[i].ReportId] = _buttonMasks.GetValueOrDefault(controls[i].ReportId) | (UInt128.One << i);
                if (controls[i].Usage < _buttonByUsage.Length && _buttonByUsage[controls[i].Usage] < 0)
                {
                    _buttonByUsage[controls[i].Usage] = i;
                }
            }
        }
    }

    public IReadOnlyList<HidControl> Controls { get; }

    public IReadOnlyList<HidValueInput> Hats { get; }

    public IReadOnlyList<HidAxis> Axes { get; }

    public IReadOnlyList<string> IgnoredInputs { get; }

    public bool UsesReportIds { get; }

    public HidKnownModel? KnownModel { get; }

    public static HidLayout Build(IEnumerable<HidButtonCap> buttonCaps, IEnumerable<HidValueCap> valueCaps, HidKnownModel? known = null)
    {
        ArgumentNullException.ThrowIfNull(buttonCaps);
        ArgumentNullException.ThrowIfNull(valueCaps);
        var buttons = buttonCaps.ToArray();
        var values = valueCaps.ToArray();
        bool usesReportIds = buttons.Any(b => b.ReportId != 0) || values.Any(v => v.ReportId != 0);
        var controls = new List<HidControl>();
        var ignored = new List<string>();

        var seen = new HashSet<ushort>();
        foreach (var (usage, reportId) in buttons
            .Where(b => b.UsagePage == UsagePageButton && b.UsageMin > 0 && b.UsageMax >= b.UsageMin)
            .SelectMany(b => Enumerable.Range(b.UsageMin, Math.Min(b.UsageMax - b.UsageMin + 1, 256)).Select(u => ((ushort)u, b.ReportId)))
            .OrderBy(x => x.Item1))
        {
            if (controls.Count >= MaximumButtons || !seen.Add(usage))
            {
                continue;
            }

            string label = known?.ButtonLabels.GetValueOrDefault(usage) ?? string.Create(CultureInfo.InvariantCulture, $"Button {usage}");
            controls.Add(new HidControl(string.Create(CultureInfo.InvariantCulture, $"button:{usage}"), label, HidControlKind.Button, usage, reportId, -1)
            {
                IsTrigger = known?.TriggerButtons.Contains(usage) == true,
            });
        }

        int otherButtons = buttons.Where(b => b.UsagePage != UsagePageButton).Sum(b => b.UsageMax - b.UsageMin + 1);
        if (otherButtons > 0)
        {
            ignored.Add(string.Create(CultureInfo.InvariantCulture, $"{otherButtons} non-button switch(es) (vendor or other usage pages)"));
        }

        var hats = new List<HidValueInput>();
        int hat = 0;
        foreach (var cap in values.Where(v => v.UsagePage == UsagePageGenericDesktop && v.Usage == UsageHat && v.ReportCount == 1 && v.BitSize is > 0 and <= 32))
        {
            if (hat >= MaximumHats || controls.Count + 4 > MaximumControls)
            {
                break;
            }

            hat++;
            string prefix = hat == 1 ? "hat" : string.Create(CultureInfo.InvariantCulture, $"hat{hat}");
            string label = hat == 1 ? (known?.HatLabel ?? "Hat") : string.Create(CultureInfo.InvariantCulture, $"Hat {hat}");
            hats.Add(new HidValueInput(cap.UsagePage, cap.Usage, cap.ReportId, cap.LogicalMin, cap.LogicalMax, cap.BitSize, true, controls.Count, 4));
            int index = hats.Count - 1;
            controls.Add(new HidControl(prefix + ":up", label + " up", HidControlKind.HatUp, cap.Usage, cap.ReportId, index));
            controls.Add(new HidControl(prefix + ":down", label + " down", HidControlKind.HatDown, cap.Usage, cap.ReportId, index));
            controls.Add(new HidControl(prefix + ":left", label + " left", HidControlKind.HatLeft, cap.Usage, cap.ReportId, index));
            controls.Add(new HidControl(prefix + ":right", label + " right", HidControlKind.HatRight, cap.Usage, cap.ReportId, index));
        }

        var axes = new List<HidAxis>();
        var axisKeys = new HashSet<(ushort, ushort)>();
        foreach (var cap in values.OrderBy(v => v.UsagePage).ThenBy(v => v.Usage))
        {
            if (cap.UsagePage == UsagePageGenericDesktop && cap.Usage == UsageHat)
            {
                continue;
            }

            var (name, role) = AxisOf(cap.UsagePage, cap.Usage);
            if (name is null)
            {
                ignored.Add(Describe(cap));
                continue;
            }

            if (cap.ReportCount != 1 || cap.BitSize is 0 or > 32 || cap.LogicalMax <= cap.LogicalMin)
            {
                ignored.Add(Describe(cap) + " (not a single value)");
                continue;
            }

            if (!axisKeys.Add((cap.UsagePage, cap.Usage)) || axes.Count >= MaximumAxes || controls.Count + 2 > MaximumControls)
            {
                continue;
            }

            var knownAxis = known?.Axes.GetValueOrDefault(name);
            role = knownAxis?.Role ?? role;
            string label = knownAxis?.Label ?? "Axis " + name.ToUpperInvariant();
            axes.Add(new HidAxis(cap.UsagePage, cap.Usage, cap.ReportId, cap.LogicalMin, cap.LogicalMax, cap.BitSize, name, label, role));
            int index = axes.Count - 1;
            controls.Add(new HidControl($"axis:{name}:pos", label + (role == HidAxisRole.Trigger ? string.Empty : " +"), HidControlKind.AxisPositive, cap.Usage, cap.ReportId, index)
            {
                DigitalTwin = knownAxis?.DigitalTwin,
            });

            if (role != HidAxisRole.Trigger)
            {
                controls.Add(new HidControl($"axis:{name}:neg", label + " -", HidControlKind.AxisNegative, cap.Usage, cap.ReportId, index));
            }
        }

        return new HidLayout(controls, hats, axes, ignored, usesReportIds, known);
    }

    public static (string? Name, HidAxisRole Role) AxisOf(ushort usagePage, ushort usage) => (usagePage, usage) switch
    {
        (UsagePageGenericDesktop, >= 0x30 and <= 0x38) => (AxisNames[usage - 0x30], HidAxisRole.Unknown),
        (UsagePageSimulation, 0xC4) => ("accelerator", HidAxisRole.Trigger),
        (UsagePageSimulation, 0xC5) => ("brake", HidAxisRole.Trigger),
        _ => (null, HidAxisRole.Unknown),
    };

    private static string Describe(HidValueCap cap)
    {
        string what = (cap.UsagePage, cap.Usage) switch
        {
            (UsagePageGenericDesktop, >= 0x40 and <= 0x45) => "motion " + new[] { "Vx", "Vy", "Vz", "Vbrx", "Vbry", "Vbrz" }[cap.Usage - 0x40],
            (UsagePageSensors, _) => "sensor",
            (>= 0xFF00, _) => "vendor-defined",
            _ => "other",
        };
        return string.Create(CultureInfo.InvariantCulture, $"{what} (page 0x{cap.UsagePage:X2} usage 0x{cap.Usage:X2}, report 0x{cap.ReportId:X2}, {cap.ReportCount} x {cap.BitSize} bit)");
    }

    public UInt128 Apply<TReader>(UInt128 pressed, Span<float> axes, byte reportId, ref TReader report)
        where TReader : IHidReportReader
    {
        if (_buttonMasks.TryGetValue(reportId, out var buttonMask))
        {
            Span<ushort> usages = stackalloc ushort[256];
            if (report.TryReadButtons(usages, out int count))
            {
                pressed &= ~buttonMask;
                foreach (ushort usage in usages[..Math.Min(count, usages.Length)])
                {
                    if (_buttons.TryGetValue((reportId, usage), out int index))
                    {
                        pressed |= UInt128.One << index;
                    }
                }
            }
        }

        for (int h = 0; h < Hats.Count; h++)
        {
            var input = Hats[h];
            if (input.ReportId == reportId && report.TryReadValue(input.UsagePage, input.Usage, out uint raw))
            {
                pressed = SetHat(pressed, input.FirstControl, HatDirections(SignExtend(raw, input.LogicalMin, input.BitSize), input.LogicalMin, input.LogicalMax));
            }
        }

        for (int i = 0; i < Axes.Count && i < axes.Length; i++)
        {
            var axis = Axes[i];
            if (axis.ReportId == reportId && report.TryReadValue(axis.UsagePage, axis.Usage, out uint raw))
            {
                axes[i] = Position(SignExtend(raw, axis.LogicalMin, axis.BitSize), axis.LogicalMin, axis.LogicalMax);
            }
        }

        return pressed;
    }

    public UInt128 ApplyDecoded(Span<float> axes, in HidDecodedReport report)
    {
        UInt128 pressed = UInt128.Zero;
        for (int usage = 1; usage < _buttonByUsage.Length; usage++)
        {
            if ((report.Buttons & (1u << (usage - 1))) != 0 && _buttonByUsage[usage] >= 0)
            {
                pressed |= UInt128.One << _buttonByUsage[usage];
            }
        }

        if (Hats.Count > 0)
        {
            pressed = SetHat(pressed, Hats[0].FirstControl, HatDirections(report.Hat, 0, 7));
        }

        for (int i = 0; i < Axes.Count && i < axes.Length; i++)
        {
            if (report.AxesUnknown)
            {
                axes[i] = float.NaN;
                continue;
            }

            if (Axes[i].UsagePage != UsagePageGenericDesktop)
            {
                continue;
            }

            int? value = Axes[i].Usage switch
            {
                0x30 => report.X,
                0x31 => report.Y,
                0x32 => report.Z,
                0x35 => report.Rz,
                0x33 => report.Rx,
                0x34 => report.Ry,
                _ => null,
            };
            if (value is { } v)
            {
                axes[i] = v / 255f;
            }
        }

        return pressed;
    }

    private static UInt128 SetHat(UInt128 pressed, int first, (bool Up, bool Down, bool Left, bool Right) d)
    {
        pressed &= ~(((UInt128)0xF) << first);
        return pressed | Bit(first, d.Up) | Bit(first + 1, d.Down) | Bit(first + 2, d.Left) | Bit(first + 3, d.Right);
    }

    private static UInt128 Bit(int index, bool set) => set ? UInt128.One << index : UInt128.Zero;

    public static float Position(int value, int logicalMin, int logicalMax)
    {
        double range = (double)logicalMax - logicalMin;
        if (range <= 0)
        {
            return float.NaN;
        }

        double p = (value - (double)logicalMin) / range;
        return p is < -0.05 or > 1.05 ? float.NaN : (float)Math.Clamp(p, 0, 1);
    }

    public static int SignExtend(uint raw, int logicalMin, ushort bitSize)
    {
        if (logicalMin >= 0 || bitSize is 0 or >= 32)
        {
            return unchecked((int)raw);
        }

        int shift = 32 - bitSize;
        return unchecked((int)(raw << shift)) >> shift;
    }

    public static (bool Up, bool Down, bool Left, bool Right) HatDirections(int value, int logicalMin, int logicalMax)
    {
        long positions = (long)logicalMax - logicalMin + 1;
        if (positions < 4 || value < logicalMin || value > logicalMax)
        {
            return default;
        }

        double angle = (value - logicalMin) * 360.0 / positions;
        static bool Near(double angle, double target)
        {
            double d = Math.Abs(angle - target) % 360;
            return Math.Min(d, 360 - d) < 67.5;
        }

        return (Near(angle, 0), Near(angle, 180), Near(angle, 270), Near(angle, 90));
    }
}

public static class HidDeviceIdentity
{
    public static bool IsXInputDevice(string devicePath) =>
        devicePath?.Contains("IG_", StringComparison.OrdinalIgnoreCase) ?? throw new ArgumentNullException(nameof(devicePath));

    public static string InstanceKey(string devicePath)
    {
        ArgumentNullException.ThrowIfNull(devicePath);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(devicePath.ToUpperInvariant()));
        return "hid-" + Convert.ToHexStringLower(hash.AsSpan(0, 8));
    }

    public static string ModelKey(ushort vendorId, ushort productId) =>
        string.Create(CultureInfo.InvariantCulture, $"hid:{vendorId:x4}:{productId:x4}");

    public static string ModelKey(ushort vendorId, ushort productId, bool bluetooth, HidReportFamily family)
    {
        string key = ModelKey(vendorId, productId);
        return bluetooth && family is not (HidReportFamily.DualShock4 or HidReportFamily.DualSense) ? key + ":bt" : key;
    }

    public static IReadOnlySet<nint> AmbiguousIdentities(IEnumerable<HidGamepadInfo> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return devices
            .Where(d => d.SerialNumber is not null)
            .GroupBy(d => (d.VendorId, d.ProductId, Serial: d.SerialNumber!.ToUpperInvariant()))
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(d => d.Handle))
            .ToHashSet();
    }

    public static bool IsBluetooth(string devicePath) =>
        devicePath.Contains("{00001124-0000-1000-8000-00805f9b34fb}", StringComparison.OrdinalIgnoreCase)
        || devicePath.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase)
        || devicePath.Contains("BTHLEDEVICE", StringComparison.OrdinalIgnoreCase);
}

public static class HidKnownModels
{
    private const ushort Sony = 0x054C;
    private const ushort Nintendo = 0x057E;

    private static readonly Dictionary<ushort, string> SonyLabels = new()
    {
        [1] = "Square", [2] = "Cross", [3] = "Circle", [4] = "Triangle",
        [5] = "L1", [6] = "R1", [7] = "L2", [8] = "R2",
        [9] = "Share / Create", [10] = "Options", [11] = "L3", [12] = "R3",
        [13] = "PS", [14] = "Touchpad", [15] = "Mute",
    };

    private static readonly Dictionary<string, HidKnownAxis> SonyAxes = new()
    {
        ["x"] = new("Left stick X", HidAxisRole.Stick),
        ["y"] = new("Left stick Y", HidAxisRole.Stick),
        ["z"] = new("Right stick X", HidAxisRole.Stick),
        ["rz"] = new("Right stick Y", HidAxisRole.Stick),
        ["rx"] = new("L2 (analog)", HidAxisRole.Trigger, "button:7"),
        ["ry"] = new("R2 (analog)", HidAxisRole.Trigger, "button:8"),
    };

    private static readonly HashSet<ushort> SonyTriggers = [7, 8];

    private static readonly string[] SonyDefault = ["button:6", "button:2", "button:10"];

    public static HidKnownModel? Find(ushort vendorId, ushort productId) => (vendorId, productId) switch
    {
        (Sony, 0x05C4 or 0x09CC or 0x0BA0) => SonyModel("DualShock 4", HidReportFamily.DualShock4),
        (Sony, 0x0CE6 or 0x0DF2) => SonyModel("DualSense", HidReportFamily.DualSense),
        (Nintendo, 0x2009) => SwitchProProtocol,
        _ => null,
    };

    private static readonly HidKnownModel SwitchProProtocol = new("Switch Pro Controller protocol", new Dictionary<ushort, string>(), "Hat", [])
    {
        Family = HidReportFamily.SwitchPro,
    };

    private static HidKnownModel SonyModel(string name, HidReportFamily family) => new(name, SonyLabels, "D-pad", SonyDefault)
    {
        TriggerButtons = SonyTriggers,
        Axes = SonyAxes,
        Family = family,
    };
}
