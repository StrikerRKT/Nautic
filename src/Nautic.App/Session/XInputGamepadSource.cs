using Nautic.Core.Input;
using Nautic.Platform.Windows;

namespace Nautic.App.Session;

internal sealed class XInputGamepadSource : IGamepadSource
{
    public const string ProviderName = "XInput";

    public const byte TriggerThreshold = 128;

    public static IReadOnlyList<InputControl> Controls { get; } =
    [
        new(new("A"), "A"), new(new("B"), "B"), new(new("X"), "X"), new(new("Y"), "Y"),
        new(new("LB"), "Left bumper (LB)"), new(new("RB"), "Right bumper (RB)"),
        new(new("LT"), "Left trigger (LT)") { Kind = InputControlKind.Trigger }, new(new("RT"), "Right trigger (RT)") { Kind = InputControlKind.Trigger },
        new(new("START"), "Start"), new(new("BACK"), "Back"),
        new(new("LS"), "Left stick click (LS)"), new(new("RS"), "Right stick click (RS)"),
        new(new("UP"), "D-pad up") { Kind = InputControlKind.Direction }, new(new("DOWN"), "D-pad down") { Kind = InputControlKind.Direction },
        new(new("LEFT"), "D-pad left") { Kind = InputControlKind.Direction }, new(new("RIGHT"), "D-pad right") { Kind = InputControlKind.Direction },
    ];

    public static IReadOnlyList<InputControlId> DefaultCombination { get; } = [new("RB"), new("A"), new("START")];

    private static readonly (XInputButtons From, int To)[] ButtonMap =
    [
        (XInputButtons.A, 0), (XInputButtons.B, 1), (XInputButtons.X, 2), (XInputButtons.Y, 3),
        (XInputButtons.LeftShoulder, 4), (XInputButtons.RightShoulder, 5),
        (XInputButtons.Start, 8), (XInputButtons.Back, 9),
        (XInputButtons.LeftThumb, 10), (XInputButtons.RightThumb, 11),
        (XInputButtons.DPadUp, 12), (XInputButtons.DPadDown, 13), (XInputButtons.DPadLeft, 14), (XInputButtons.DPadRight, 15),
    ];

    public string Name => ProviderName;

    public int SlotCount => XInputPads.SlotCount;

    public InputDeviceInfo? Describe(int slot) => XInputPads.TryRead(slot, out _) ? DescribeSlot(ProviderName, slot) : null;

    public GamepadReading Read(int slot) =>
        XInputPads.TryRead(slot, out var sample) ? new GamepadReading(true, Convert(sample)) { Positions = PositionsOf(sample) } : GamepadReading.Disconnected;

    public static PadPositions PositionsOf(XInputSample sample) => new(
        Stick(sample.ThumbLX), -Stick(sample.ThumbLY), Stick(sample.ThumbRX), -Stick(sample.ThumbRY),
        sample.LeftTrigger / 255f, sample.RightTrigger / 255f);

    private static float Stick(short value) => Math.Clamp(value / 32767f, -1f, 1f);

    public static InputDeviceInfo DescribeSlot(string provider, int slot) => new()
    {
        Provider = provider,
        Slot = slot,
        Name = $"XInput controller {slot + 1}",
        ModelKey = "xinput",
        InstanceKey = null,
        Controls = Controls,
        DefaultCombination = DefaultCombination,
    };

    public static ControlSet Convert(XInputSample sample)
    {
        var set = ControlSet.Empty;
        foreach (var (from, to) in ButtonMap)
        {
            if ((sample.Buttons & from) != 0)
            {
                set = set.With(to);
            }
        }

        if (sample.LeftTrigger >= TriggerThreshold)
        {
            set = set.With(6);
        }

        if (sample.RightTrigger >= TriggerThreshold)
        {
            set = set.With(7);
        }

        return set;
    }
}

internal sealed class ForegroundGameCheck
{
    private readonly Lock _lock = new();
    private nint _window;
    private int _processId;
    private bool _result;

    public bool IsGameInForeground(int processId)
    {
        nint foreground = Win32Windows.Foreground();
        if (foreground == 0 || Win32Windows.GetProcessId(foreground) != processId)
        {
            return false;
        }

        lock (_lock)
        {
            if (foreground != _window || processId != _processId || !Win32Windows.IsAlive(foreground))
            {
                _window = foreground;
                _processId = processId;
                _result = Win32WindowTracker.Find(processId) == foreground;
            }

            return _result;
        }
    }
}
