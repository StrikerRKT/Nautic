using System.Globalization;

namespace Nautic.Core.Input;

public readonly record struct InputControlId
{
    public InputControlId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value.Trim();
    }

    public string Value { get; }

    public override string ToString() => Value;
}

public enum InputControlKind
{
    Button,

    Trigger,

    Direction,

    StickAxis,

    TriggerAxis,

    Axis,
}

public enum AxisRest
{
    Unknown,

    Center,

    Low,
}

public sealed record InputAxis(string Name, InputControlKind Kind, AxisRest Rest)
{
    public string? Usage { get; init; }
}

public sealed record InputControl(InputControlId Id, string Label)
{
    public InputControlKind Kind { get; init; } = InputControlKind.Button;

    public int Axis { get; init; } = -1;

    public bool Positive { get; init; } = true;

    public InputControlId? DigitalTwin { get; init; }

    public bool IsAnalog => Axis >= 0;
}

public enum DeviceIdentityKind
{
    Slot,

    Instance,
}

public enum DeviceKeySource
{
    Unknown,

    PhysicalDevice,

    UsbPort,

    Slot,
}

public sealed record InputDeviceInfo
{
    public required string Provider { get; init; }

    public required int Slot { get; init; }

    public required string Name { get; init; }

    public string? ModelKey { get; init; }

    public string? InstanceKey { get; init; }

    public string? IdentityNote { get; init; }

    public required IReadOnlyList<InputControl> Controls { get; init; }

    public IReadOnlyList<InputAxis> Axes { get; init; } = [];

    public IReadOnlyList<InputControlId>? DefaultCombination { get; init; }

    public DeviceIdentityKind Identity => InstanceKey is null ? DeviceIdentityKind.Slot : DeviceIdentityKind.Instance;

    public DeviceKeySource KeySource
    {
        get => InstanceKey is null ? DeviceKeySource.Slot : keySource is DeviceKeySource.Slot ? DeviceKeySource.Unknown : keySource;
        init => keySource = value;
    }

    public bool ModelProfilePossible => ModelKey is not null && InstanceKey is not null;

    private readonly DeviceKeySource keySource;

    public int IndexOf(InputControlId id)
    {
        for (int i = 0; i < Controls.Count && i < ControlSet.Capacity; i++)
        {
            if (Controls[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    public ControlSet? ToSet(IEnumerable<InputControlId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var set = ControlSet.Empty;
        foreach (var id in ids)
        {
            int index = IndexOf(id);
            if (index < 0)
            {
                return null;
            }

            set = set.With(index);
        }

        return set;
    }

    public string Describe(IEnumerable<InputControlId> ids) =>
        string.Join(" + ", ids.Select(id => IndexOf(id) is var i and >= 0 ? Controls[i].Label : id.Value));
}

public readonly record struct ControlSet(UInt128 Bits)
{
    public const int Capacity = 128;

    public static ControlSet Empty => default;

    public bool IsEmpty => Bits == UInt128.Zero;

    public int Count => (int)UInt128.PopCount(Bits);

    public ControlSet With(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Capacity);
        return new ControlSet(Bits | (UInt128.One << index));
    }

    public bool Contains(int index) => index is >= 0 and < Capacity && (Bits & (UInt128.One << index)) != UInt128.Zero;

    public bool ContainsAll(ControlSet other) => (Bits & other.Bits) == other.Bits;

    public IEnumerable<int> Indices()
    {
        var bits = Bits;
        while (bits != UInt128.Zero)
        {
            int index = (int)UInt128.TrailingZeroCount(bits);
            yield return index;
            bits &= bits - UInt128.One;
        }
    }

    public override string ToString() => string.Join(",", Indices().Select(i => i.ToString(CultureInfo.InvariantCulture)));
}

public readonly record struct GamepadReading(bool Connected, ControlSet Pressed)
{
    public static GamepadReading Disconnected { get; } = new(false, ControlSet.Empty);

    public AxisPositions Axes { get; init; }

    public PadPositions? Positions { get; init; }
}

public struct AxisPositions : IEquatable<AxisPositions>
{
    public const int Capacity = 16;

    private Buffer _values;

    public int Count { get; private set; }

    public readonly float this[int index] => index >= 0 && index < Count ? _values[index] : float.NaN;

    public static AxisPositions From(ReadOnlySpan<float> values)
    {
        var result = default(AxisPositions);
        result.Count = Math.Min(values.Length, Capacity);
        values[..result.Count].CopyTo(result._values);
        return result;
    }

    public readonly bool Equals(AxisPositions other)
    {
        if (Count != other.Count)
        {
            return false;
        }

        for (int i = 0; i < Count; i++)
        {
            if (!_values[i].Equals(other._values[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override readonly bool Equals(object? obj) => obj is AxisPositions other && Equals(other);

    public override readonly int GetHashCode() => Count;

    public static bool operator ==(AxisPositions left, AxisPositions right) => left.Equals(right);

    public static bool operator !=(AxisPositions left, AxisPositions right) => !left.Equals(right);

    [System.Runtime.CompilerServices.InlineArray(Capacity)]
    private struct Buffer
    {
        private float _element;
    }
}

public interface IGamepadSource
{
    string Name { get; }

    int SlotCount { get; }

    InputDeviceInfo? Describe(int slot);

    GamepadReading Read(int slot);
}

public interface IGamepadDiagnostics
{
    string? Diagnose(int slot);
}

public static class GamepadDevices
{
    public static IReadOnlyList<(int Slot, InputDeviceInfo Device)> ConnectedSlots(IGamepadSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var devices = new List<(int, InputDeviceInfo)>();
        for (int slot = 0; slot < source.SlotCount; slot++)
        {
            if (source.Read(slot).Connected && source.Describe(slot) is { } device)
            {
                devices.Add((slot, device));
            }
        }

        return devices;
    }

    public static string FormatIds(IEnumerable<InputControlId> ids) => string.Join("+", ids.Select(i => i.Value));
}
