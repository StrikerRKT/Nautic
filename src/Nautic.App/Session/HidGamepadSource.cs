using Nautic.Core.Input;
using Nautic.Platform.Windows.Hid;

namespace Nautic.App.Session;

internal sealed class HidGamepadSource : IGamepadSource, IGamepadDiagnostics, IDisposable
{
    public const string ProviderName = "HID";

    public const int Slots = 16;

    private const string PortNote = "recognised by its USB port: on another port it is a new device";
    private const string UnknownNote = "not known whether it is recognised by device or by port";
    private const string AmbiguousNote = "another connected controller reports the same serial number: not recognised by device";

    private readonly RawHidGamepads _hid = RawHidGamepads.Acquire();
    private readonly Lock _lock = new();
    private readonly nint[] _handles = new nint[Slots];
    private readonly Dictionary<nint, InputDeviceInfo> _described = [];
    private int _generation = -1;
    private readonly Dictionary<(nint Handle, byte ReportId), long> _seen = [];
    private readonly Dictionary<nint, (long Decoded, long Rejected)> _seenVendor = [];

    public string Name => ProviderName;

    public int SlotCount => Slots;

    public string? Problem => _hid.Problem;

    public int SkippedXInputDevices => _hid.SkippedXInputDevices;

    public IReadOnlyList<(ushort VendorId, ushort ProductId)> XInputModels => _hid.XInputModels;

    public InputDeviceInfo? Describe(int slot)
    {
        lock (_lock)
        {
            Sync();
            return slot is >= 0 and < Slots && _handles[slot] != 0 ? _described.GetValueOrDefault(_handles[slot]) : null;
        }
    }

    public GamepadReading Read(int slot)
    {
        nint handle;
        lock (_lock)
        {
            Sync();
            handle = slot is >= 0 and < Slots ? _handles[slot] : 0;
        }

        Span<float> axes = stackalloc float[AxisPositions.Capacity];
        return handle != 0 && _hid.TryRead(handle, out var pressed, axes)
            ? new GamepadReading(true, new ControlSet(pressed)) { Axes = AxisPositions.From(axes[..AxisCount(handle)]) }
            : GamepadReading.Disconnected;
    }

    public HidDiagnostics? Diagnostics(int slot)
    {
        nint handle;
        lock (_lock)
        {
            handle = slot is >= 0 and < Slots ? _handles[slot] : 0;
        }

        return handle == 0 ? null : _hid.Diagnostics(handle);
    }

    public string? Diagnose(int slot)
    {
        nint handle;
        lock (_lock)
        {
            handle = slot is >= 0 and < Slots ? _handles[slot] : 0;
        }

        if (handle == 0 || _hid.Diagnostics(handle) is not { } d)
        {
            return null;
        }

        var parts = new List<string>();
        lock (_lock)
        {
            foreach (var r in d.Reports)
            {
                long before = _seen.GetValueOrDefault((handle, r.ReportId));
                _seen[(handle, r.ReportId)] = r.Count;
                parts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"0x{r.ReportId:X2}x{r.Count - before}({r.Length} B)"));
            }

            var (decoded, rejected) = _seenVendor.GetValueOrDefault(handle);
            _seenVendor[handle] = (d.DecodedVendorReports, d.RejectedVendorReports);
            string reports = parts.Count == 0 ? "no report received yet" : "reports " + string.Join(" ", parts);
            string rejection = d.RejectedVendorReports > rejected && d.LastRejection is { } why ? $", last: {why}" : "";
            return $"{reports}; decoder: {d.Decoder}; vendor decoded +{d.DecodedVendorReports - decoded}, rejected +{d.RejectedVendorReports - rejected}{rejection}";
        }
    }

    public void SetRawView(int slot)
    {
        nint handle;
        lock (_lock)
        {
            handle = slot is >= 0 and < Slots ? _handles[slot] : 0;
        }

        _hid.SetRawView(handle);
    }

    private int AxisCount(nint handle)
    {
        lock (_lock)
        {
            return Math.Min(_described.GetValueOrDefault(handle)?.Axes.Count ?? 0, AxisPositions.Capacity);
        }
    }

    public HidGamepadInfo? Device(int slot)
    {
        lock (_lock)
        {
            Sync();
            nint handle = slot is >= 0 and < Slots ? _handles[slot] : 0;
            return handle == 0 ? null : _hid.Devices.FirstOrDefault(d => d.Handle == handle);
        }
    }

    public void Dispose() => _hid.Dispose();

    private void Sync()
    {
        int generation = _hid.Generation;
        if (generation == _generation)
        {
            return;
        }

        _generation = generation;
        var devices = _hid.Devices;
        var present = devices.Select(d => d.Handle).ToHashSet();
        for (int i = 0; i < Slots; i++)
        {
            if (_handles[i] != 0 && !present.Contains(_handles[i]))
            {
                _described.Remove(_handles[i]);
                _handles[i] = 0;
            }
        }

        foreach (var device in devices)
        {
            if (Array.IndexOf(_handles, device.Handle) >= 0)
            {
                continue;
            }

            int free = Array.IndexOf(_handles, (nint)0);
            if (free < 0)
            {
                break;
            }

            _handles[free] = device.Handle;
        }

        var ambiguous = HidDeviceIdentity.AmbiguousIdentities(devices);
        _described.Clear();
        foreach (var device in devices)
        {
            int slot = Array.IndexOf(_handles, device.Handle);
            if (slot >= 0)
            {
                _described[device.Handle] = Describe(device, slot, ambiguous.Contains(device.Handle));
            }
        }
    }

    public static InputDeviceInfo Describe(HidGamepadInfo device, int slot, bool ambiguous = false)
    {
        var layout = device.Layout;
        var controls = layout.Controls.Select(c => ToControl(c, layout)).ToArray();
        var axes = layout.Axes.Take(AxisPositions.Capacity).Select(a => new InputAxis(a.Label, KindOf(a.Role), a.Role switch
        {
            HidAxisRole.Stick => AxisRest.Center,
            HidAxisRole.Trigger => AxisRest.Low,
            _ => AxisRest.Unknown,
        }) { Usage = a.Name }).ToArray();
        IReadOnlyList<InputControlId>? defaults = null;
        if (device.KnownModel is { DefaultCombination.Count: > 0 } known && known.DefaultCombination.All(id => controls.Any(c => c.Id.Value == id)))
        {
            defaults = known.DefaultCombination.Select(id => new InputControlId(id)).ToArray();
        }

        return new InputDeviceInfo
        {
            Provider = ProviderName,
            Slot = slot,
            Name = device.Name,
            ModelKey = HidDeviceIdentity.ModelKey(device.VendorId, device.ProductId, device.Connection == "Bluetooth" || device.Identity.Bus == "Bluetooth", device.KnownModel?.Family ?? HidReportFamily.None),
            InstanceKey = device.InstanceKey,
            KeySource = ambiguous ? DeviceKeySource.Unknown : device.Identity.Class switch
            {
                HidIdentityClass.Physical => DeviceKeySource.PhysicalDevice,
                HidIdentityClass.Port => DeviceKeySource.UsbPort,
                _ => DeviceKeySource.Unknown,
            },
            IdentityNote = ambiguous ? AmbiguousNote : device.Identity.Class switch
            {
                HidIdentityClass.Physical => null,
                HidIdentityClass.Port => PortNote,
                _ => UnknownNote,
            },
            Controls = controls,
            Axes = axes,
            DefaultCombination = defaults,
        };
    }

    private static InputControlKind KindOf(HidAxisRole role) => role switch
    {
        HidAxisRole.Stick => InputControlKind.StickAxis,
        HidAxisRole.Trigger => InputControlKind.TriggerAxis,
        _ => InputControlKind.Axis,
    };

    private static InputControl ToControl(HidControl c, HidLayout layout)
    {
        var id = new InputControlId(c.Id);
        return c.Kind switch
        {
            HidControlKind.Button => new InputControl(id, c.Label) { Kind = c.IsTrigger ? InputControlKind.Trigger : InputControlKind.Button },
            HidControlKind.HatUp or HidControlKind.HatDown or HidControlKind.HatLeft or HidControlKind.HatRight => new InputControl(id, c.Label) { Kind = InputControlKind.Direction },
            _ when c.ValueIndex < AxisPositions.Capacity => new InputControl(id, c.Label)
            {
                Kind = KindOf(layout.Axes[c.ValueIndex].Role),
                Axis = c.ValueIndex,
                Positive = c.Kind == HidControlKind.AxisPositive,
                DigitalTwin = c.DigitalTwin is { } twin ? new InputControlId(twin) : null,
            },

            _ => new InputControl(id, c.Label) { Kind = KindOf(layout.Axes[c.ValueIndex].Role), Axis = AxisPositions.Capacity },
        };
    }
}
