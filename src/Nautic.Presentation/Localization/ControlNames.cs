using System.Text.RegularExpressions;
using Nautic.Core.Input;

namespace Nautic.Presentation.Localization;

public static partial class ControlNames
{
    private static readonly Dictionary<string, string> XInputLong = new(StringComparer.Ordinal)
    {
        ["LB"] = "Control_LeftBumper",
        ["RB"] = "Control_RightBumper",
        ["LT"] = "Control_LeftTrigger",
        ["RT"] = "Control_RightTrigger",
        ["LS"] = "Control_LeftStickClick",
        ["RS"] = "Control_RightStickClick",
    };

    private static readonly Dictionary<string, string> Directions = new(StringComparer.Ordinal)
    {
        ["up"] = "Control_Up",
        ["down"] = "Control_Down",
        ["left"] = "Control_Left",
        ["right"] = "Control_Right",
    };

    public static string Name(Localizer localizer, InputControl control)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(control);
        string id = control.Id.Value;
        return id switch
        {
            "A" or "B" or "X" or "Y" or "LB" or "RB" or "LT" or "RT" or "LS" or "RS" => id,
            "START" => "Start",
            "BACK" => "Back",
            "UP" or "DOWN" or "LEFT" or "RIGHT" => localizer.Format(Directions[id.ToLowerInvariant()], localizer.Get("Control_DPad")),
            _ => Hid(localizer, control),
        };
    }

    public static string Description(Localizer localizer, InputControl control)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(control);
        return XInputLong.TryGetValue(control.Id.Value, out string? key) ? localizer.Get(key) : Name(localizer, control);
    }

    public static string Describe(Localizer localizer, InputDeviceInfo device, IEnumerable<InputControlId> ids)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(ids);
        return string.Join(" + ", ids.Select(id => device.Controls.FirstOrDefault(c => c.Id == id) is { } control ? Name(localizer, control) : id.Value));
    }

    public static string DeviceName(Localizer localizer, InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(device);
        return device.ModelKey == "xinput" ? localizer.Format("Pad_XInputController", device.Slot + 1) : device.Name;
    }

    private static string Hid(Localizer localizer, InputControl control)
    {
        string label = control.Label;
        if (ButtonPattern().Match(label) is { Success: true } button)
        {
            return localizer.Format("Control_Button", button.Groups[1].Value);
        }

        if (HatPattern().Match(label) is { Success: true } hat && Directions.TryGetValue(hat.Groups[2].Value, out string? direction))
        {
            string prefix = hat.Groups[1].Value == "D-pad" ? localizer.Get("Control_DPad") : hat.Groups[1].Value;
            return localizer.Format(direction, prefix);
        }

        if (AxisPattern().Match(label) is { Success: true } axis)
        {
            return AxisName(localizer, axis.Groups[1].Value) + axis.Groups[2].Value;
        }

        return label;
    }

    private static string AxisName(Localizer localizer, string name)
    {
        if (name.StartsWith("Left stick", StringComparison.Ordinal))
        {
            return localizer.Get("Control_LeftStick") + name["Left stick".Length..];
        }

        if (name.StartsWith("Right stick", StringComparison.Ordinal))
        {
            return localizer.Get("Control_RightStick") + name["Right stick".Length..];
        }

        if (AnalogPattern().Match(name) is { Success: true } analog)
        {
            return localizer.Format("Control_Analog", analog.Groups[1].Value);
        }

        return name.StartsWith("Axis ", StringComparison.Ordinal) ? localizer.Format("Control_Axis", name["Axis ".Length..]) : name;
    }

    [GeneratedRegex("^Button ([0-9]+)$")]
    private static partial Regex ButtonPattern();

    [GeneratedRegex("^(D-pad|Hat(?: [0-9]+)?) (up|down|left|right)$")]
    private static partial Regex HatPattern();

    [GeneratedRegex("^((?:Left stick|Right stick|Axis) .+?|.+ \\(analog\\))( [+-])?$")]
    private static partial Regex AxisPattern();

    [GeneratedRegex("^(.+) \\(analog\\)$")]
    private static partial Regex AnalogPattern();
}
