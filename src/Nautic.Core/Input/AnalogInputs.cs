namespace Nautic.Core.Input;

public sealed record AnalogInputSettings
{
    public const double DefaultThreshold = 0.75;
    public const double DefaultDeadzone = 0.10;
    public const double DefaultHysteresis = 0.10;
    public const double MinimumThreshold = 0.55;
    public const double MaximumThreshold = 0.95;
    public const double MaximumDeadzone = 0.40;
    public const double MaximumHysteresis = 0.30;

    public bool Enabled { get; init; }

    public double Threshold { get; init; } = DefaultThreshold;

    public double Deadzone { get; init; } = DefaultDeadzone;

    public double Hysteresis { get; init; } = DefaultHysteresis;

    public string? Problem()
    {
        if (!double.IsFinite(Threshold) || Threshold < MinimumThreshold || Threshold > MaximumThreshold)
        {
            return $"the analog threshold must be between {MinimumThreshold:P0} and {MaximumThreshold:P0}";
        }

        if (!double.IsFinite(Deadzone) || Deadzone < 0 || Deadzone > MaximumDeadzone)
        {
            return $"the analog dead zone must be between 0% and {MaximumDeadzone:P0}";
        }

        return !double.IsFinite(Hysteresis) || Hysteresis < 0 || Hysteresis > MaximumHysteresis
            ? $"the analog hysteresis must be between 0% and {MaximumHysteresis:P0}"
            : null;
    }
}

public readonly record struct AxisStatus(AxisRest Rest, float Position, double Positive, double Negative, bool PositivePressed, bool NegativePressed);

public sealed class AnalogInputFilter
{
    public static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(300);

    private readonly SlotState[] _slots;

    public AnalogInputFilter(int slotCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(slotCount);
        _slots = new SlotState[slotCount];
        for (int i = 0; i < slotCount; i++)
        {
            _slots[i] = new SlotState();
        }
    }

    public void Reset(int slot)
    {
        if (slot >= 0 && slot < _slots.Length)
        {
            _slots[slot].Device = null;
        }
    }

    public GamepadReading Apply(int slot, InputDeviceInfo device, GamepadReading reading, AnalogInputSettings settings, TimeSpan now)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, _slots.Length);
        var state = _slots[slot];
        if (!reading.Connected)
        {
            state.Device = null;
            return reading;
        }

        if (!ReferenceEquals(state.Device, device))
        {
            state.Start(device);
        }

        var pressed = new ControlSet(reading.Pressed.Bits & ~state.AnalogMask.Bits);
        int axes = Math.Min(device.Axes.Count, AxisPositions.Capacity);
        for (int i = 0; i < axes; i++)
        {
            ref var axis = ref state.Axes[i];
            axis.Update(device.Axes[i].Rest, reading.Axes[i], settings, now);
        }

        if (settings.Enabled && settings.Problem() is null)
        {
            foreach (var (index, axisIndex, positive) in state.AnalogControls)
            {
                if (axisIndex < axes && (positive ? state.Axes[axisIndex].PositivePressed : state.Axes[axisIndex].NegativePressed))
                {
                    pressed = pressed.With(index);
                }
            }
        }

        return reading with { Pressed = pressed };
    }

    public AxisStatus Status(int slot, int axis)
    {
        if (slot < 0 || slot >= _slots.Length || _slots[slot].Device is null || axis < 0 || axis >= AxisPositions.Capacity)
        {
            return default;
        }

        var a = _slots[slot].Axes[axis];
        return new AxisStatus(a.Rest, a.Position, a.PositiveDeflection, a.NegativeDeflection, a.PositivePressed, a.NegativePressed);
    }

    public static (double Positive, double Negative) Deflection(AxisRest rest, float position)
    {
        if (float.IsNaN(position))
        {
            return (0, 0);
        }

        double p = Math.Clamp(position, 0f, 1f);
        return rest switch
        {
            AxisRest.Center => (Math.Max(0, (p - 0.5) * 2), Math.Max(0, (0.5 - p) * 2)),
            AxisRest.Low => (p, 0),
            _ => (0, 0),
        };
    }

    public static double AfterDeadzone(double deflection, double deadzone) =>
        deflection <= deadzone ? 0 : (deflection - deadzone) / (1 - deadzone);

    private sealed class SlotState
    {
        public InputDeviceInfo? Device;
        public ControlSet AnalogMask;
        public (int Index, int Axis, bool Positive)[] AnalogControls = [];
        public AxisState[] Axes = new AxisState[AxisPositions.Capacity];

        public void Start(InputDeviceInfo device)
        {
            Device = device;
            Array.Clear(Axes);
            var mask = ControlSet.Empty;
            var controls = new List<(int, int, bool)>();
            for (int i = 0; i < device.Controls.Count && i < ControlSet.Capacity; i++)
            {
                if (device.Controls[i].IsAnalog)
                {
                    mask = mask.With(i);
                    controls.Add((i, device.Controls[i].Axis, device.Controls[i].Positive));
                }
            }

            AnalogMask = mask;
            AnalogControls = [.. controls];
        }
    }

    private struct AxisState
    {
        public AxisRest Rest;
        public float Position;
        public double PositiveDeflection;
        public double NegativeDeflection;
        public bool PositivePressed;
        public bool NegativePressed;
        private AxisRest _candidate;
        private TimeSpan _candidateSince;

        public void Update(AxisRest documented, float position, AnalogInputSettings settings, TimeSpan now)
        {
            Position = position;
            if (documented != AxisRest.Unknown)
            {
                Rest = documented;
            }
            else if (Rest == AxisRest.Unknown)
            {
                Learn(position, settings.Deadzone, now);
            }

            var (positive, negative) = Deflection(Rest, position);
            PositiveDeflection = AfterDeadzone(positive, settings.Deadzone);
            NegativeDeflection = AfterDeadzone(negative, settings.Deadzone);
            double release = settings.Threshold - settings.Hysteresis;
            PositivePressed = PositiveDeflection >= (PositivePressed ? release : settings.Threshold);
            NegativePressed = NegativeDeflection >= (NegativePressed ? release : settings.Threshold);
        }

        private void Learn(float position, double deadzone, TimeSpan now)
        {
            double tolerance = Math.Clamp(deadzone, 0.05, 0.2);
            var zone = float.IsNaN(position) ? AxisRest.Unknown
                : Math.Abs(position - 0.5) <= tolerance ? AxisRest.Center
                : position <= tolerance ? AxisRest.Low
                : AxisRest.Unknown;
            if (zone == AxisRest.Unknown || zone != _candidate)
            {
                _candidate = zone;
                _candidateSince = now;
                return;
            }

            if (now - _candidateSince >= SettleTime)
            {
                Rest = zone;
            }
        }
    }
}

public sealed class AnalogGamepadSource : IGamepadSource, IGamepadDiagnostics, IDisposable
{
    private readonly IGamepadSource _inner;
    private readonly Func<InputDeviceInfo, AnalogInputSettings> _settingsFor;
    private readonly Func<TimeSpan> _clock;
    private readonly InputDeviceInfo?[] _devices;
    private readonly AnalogInputSettings?[] _settings;

    public AnalogGamepadSource(IGamepadSource inner, Func<InputDeviceInfo, AnalogInputSettings> settingsFor, Func<TimeSpan> clock)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(settingsFor);
        ArgumentNullException.ThrowIfNull(clock);
        _inner = inner;
        _settingsFor = settingsFor;
        _clock = clock;
        Filter = new AnalogInputFilter(Math.Max(1, inner.SlotCount));
        _devices = new InputDeviceInfo?[Math.Max(1, inner.SlotCount)];
        _settings = new AnalogInputSettings?[_devices.Length];
    }

    public string Name => _inner.Name;

    public int SlotCount => _inner.SlotCount;

    public AnalogInputFilter Filter { get; }

    public InputDeviceInfo? Describe(int slot) => _inner.Describe(slot);

    public string? Diagnose(int slot) => (_inner as IGamepadDiagnostics)?.Diagnose(slot);

    public GamepadReading Read(int slot)
    {
        var reading = _inner.Read(slot);
        if (slot < 0 || slot >= _devices.Length)
        {
            return reading;
        }

        if (!reading.Connected || reading.Axes.Count == 0)
        {
            if (!reading.Connected)
            {
                Filter.Reset(slot);
                _devices[slot] = null;
            }

            return reading;
        }

        if (_inner.Describe(slot) is not { } device || device.Axes.Count == 0)
        {
            return reading;
        }

        if (!ReferenceEquals(device, _devices[slot]))
        {
            _devices[slot] = device;
            _settings[slot] = _settingsFor(device);
        }

        return Filter.Apply(slot, device, reading, _settings[slot]!, _clock());
    }

    public void Reconfigure() => Array.Clear(_devices);

    public void Dispose() => (_inner as IDisposable)?.Dispose();
}

public static class CaptureFilter
{
    public static bool IsCapturable(InputControl control, bool analogEnabled)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.Kind switch
        {
            InputControlKind.Button or InputControlKind.Trigger or InputControlKind.Direction => !control.IsAnalog,
            InputControlKind.StickAxis or InputControlKind.TriggerAxis or InputControlKind.Axis => analogEnabled && control.IsAnalog,
            _ => false,
        };
    }

    public static ControlSet Capturable(InputDeviceInfo device, bool analogEnabled)
    {
        ArgumentNullException.ThrowIfNull(device);
        var set = ControlSet.Empty;
        for (int i = 0; i < device.Controls.Count && i < ControlSet.Capacity; i++)
        {
            if (IsCapturable(device.Controls[i], analogEnabled))
            {
                set = set.With(i);
            }
        }

        return set;
    }

    public static IReadOnlyList<InputControlId> Refine(InputDeviceInfo device, IReadOnlyList<InputControlId> captured)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(captured);
        return [.. captured.Where(id => device.IndexOf(id) is not (var i and >= 0)
            || device.Controls[i].DigitalTwin is not { } twin
            || !captured.Contains(twin))];
    }

    public static bool UsesAnalog(InputDeviceInfo device, IEnumerable<InputControlId> combination)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(combination);
        return combination.Any(id => device.IndexOf(id) is var i and >= 0 && device.Controls[i].IsAnalog);
    }
}
