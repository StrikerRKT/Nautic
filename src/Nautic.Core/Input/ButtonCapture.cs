namespace Nautic.Core.Input;

public enum CaptureStatus
{
    WaitingForRelease,

    Listening,

    Pressing,

    Completed,

    Disconnected,

    TooManyControls,
}

public sealed class ButtonCapture
{
    private readonly int _maximumControls;
    private readonly ControlSet? _capturable;
    private readonly List<int> _order = [];
    private ControlSet _seen;

    public ButtonCapture(int maximumControls = CombinationEditor.MaximumControls, ControlSet? capturable = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumControls);
        _maximumControls = maximumControls;
        _capturable = capturable;
    }

    public static ButtonCapture For(InputDeviceInfo device, bool analogEnabled, int maximumControls = CombinationEditor.MaximumControls) =>
        new(maximumControls, CaptureFilter.Capturable(device, analogEnabled));

    public CaptureStatus Status { get; private set; } = CaptureStatus.WaitingForRelease;

    public IReadOnlyList<int> Controls => _order;

    public CaptureStatus Feed(GamepadReading reading)
    {
        if (Status is CaptureStatus.Completed or CaptureStatus.Disconnected or CaptureStatus.TooManyControls)
        {
            return Status;
        }

        if (!reading.Connected)
        {
            return Status = CaptureStatus.Disconnected;
        }

        var pressed = _capturable is { } allowed ? new ControlSet(reading.Pressed.Bits & allowed.Bits) : reading.Pressed;
        switch (Status)
        {
            case CaptureStatus.WaitingForRelease:
                if (pressed.IsEmpty)
                {
                    Status = CaptureStatus.Listening;
                }

                break;
            case CaptureStatus.Listening when pressed.IsEmpty:
                break;
            default:
                foreach (int index in pressed.Indices())
                {
                    if (!_seen.Contains(index))
                    {
                        _seen = _seen.With(index);
                        _order.Add(index);
                    }
                }

                if (_order.Count > _maximumControls)
                {
                    return Status = CaptureStatus.TooManyControls;
                }

                Status = pressed.IsEmpty ? CaptureStatus.Completed : CaptureStatus.Pressing;
                break;
        }

        return Status;
    }

    public IReadOnlyList<InputControlId> Result(InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return CaptureFilter.Refine(device, [.. _order.Where(i => i < device.Controls.Count).Select(i => device.Controls[i].Id)]);
    }
}
