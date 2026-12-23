namespace Nautic.Core.Input;

public sealed class InGameResetDetector
{
    private readonly SlotState[] _slots;

    public InGameResetDetector(int slotCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(slotCount);
        _slots = new SlotState[slotCount];
    }

    public bool Fired { get; private set; }

    public int? Update(TimeSpan now, bool active, ReadOnlySpan<GamepadReading> readings, ReadOnlySpan<ResetBinding?> bindings)
    {
        if (Fired)
        {
            return null;
        }

        for (int slot = 0; slot < _slots.Length; slot++)
        {
            if (Step(ref _slots[slot], now, active, Get(readings, slot, GamepadReading.Disconnected), slot < bindings.Length ? bindings[slot] : null))
            {
                Fired = true;
                return slot;
            }
        }

        return null;
    }

    public double Progress(int slot, TimeSpan now)
    {
        var state = _slots[slot];
        if (state.HeldSince is not { } since || state.Binding is null)
        {
            return 0;
        }

        return Math.Clamp((now - since) / state.Binding.Hold, 0, 1);
    }

    public ResetHoldPhase Phase(int slot)
    {
        var state = _slots[slot];
        return state.Binding is null ? ResetHoldPhase.NoBinding
            : state.HeldSince is not null ? ResetHoldPhase.Holding
            : state.Armed ? ResetHoldPhase.Armed
            : ResetHoldPhase.WaitingForRelease;
    }

    public TimeSpan? HeldSince(int slot) => _slots[slot].HeldSince;

    private static T Get<T>(ReadOnlySpan<T> span, int index, T fallback) => index < span.Length ? span[index] : fallback;

    private static bool Step(ref SlotState state, TimeSpan now, bool active, GamepadReading reading, ResetBinding? binding)
    {
        if (!active || binding is null || binding.Required.IsEmpty || !reading.Connected)
        {
            state = new SlotState { Binding = binding };
            return false;
        }

        if (!ReferenceEquals(binding, state.Binding))
        {
            state = new SlotState { Binding = binding };
        }

        if (!reading.Pressed.ContainsAll(binding.Required))
        {
            state = new SlotState { Binding = binding, Armed = true };
            return false;
        }

        if (!state.Armed)
        {
            return false;
        }

        if (state.HeldSince is not { } since)
        {
            state.HeldSince = now;
            return false;
        }

        return now - since >= binding.Hold;
    }

    private struct SlotState
    {
        public ResetBinding? Binding;
        public bool Armed;
        public TimeSpan? HeldSince;
    }
}

public enum ResetHoldPhase
{
    NoBinding,

    WaitingForRelease,

    Armed,

    Holding,
}

public sealed class CombinationTest(ResetBinding binding)
{
    private readonly InGameResetDetector _detector = new(1);
    private readonly ResetBinding?[] _binding = [binding];

    public bool Completed { get; private set; }

    public ResetHoldPhase Phase => Completed ? ResetHoldPhase.Holding : _detector.Phase(0);

    public double Update(TimeSpan now, GamepadReading reading)
    {
        if (Completed)
        {
            return 1;
        }

        if (_detector.Update(now, active: true, [reading], _binding) is not null)
        {
            Completed = true;
            return 1;
        }

        return _detector.Progress(0, now);
    }
}
