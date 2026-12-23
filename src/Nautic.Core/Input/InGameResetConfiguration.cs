using System.Globalization;

namespace Nautic.Core.Input;

public enum DeviceMatchScope
{
    Instance,

    Slot,

    Model,

    Provider,
}

public sealed record DeviceMatch(string Provider, DeviceMatchScope Scope, string? Value = null)
{
    public bool Matches(InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!string.Equals(Provider, device.Provider, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Scope switch
        {
            DeviceMatchScope.Instance => device.InstanceKey is not null && string.Equals(Value, device.InstanceKey, StringComparison.Ordinal),
            DeviceMatchScope.Slot => string.Equals(Value, device.Slot.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            DeviceMatchScope.Model => device.ModelKey is not null && string.Equals(Value, device.ModelKey, StringComparison.OrdinalIgnoreCase),
            DeviceMatchScope.Provider => true,
            _ => false,
        };
    }

    public static DeviceMatch For(InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.InstanceKey is { } key
            ? new DeviceMatch(device.Provider, DeviceMatchScope.Instance, key)
            : new DeviceMatch(device.Provider, DeviceMatchScope.Slot, device.Slot.ToString(CultureInfo.InvariantCulture));
    }

    public override string ToString() => Scope switch
    {
        DeviceMatchScope.Slot when int.TryParse(Value, NumberStyles.None, CultureInfo.InvariantCulture, out int s) => $"{Provider} controller {s + 1}",
        DeviceMatchScope.Provider => $"any {Provider} controller",
        DeviceMatchScope.Model => $"{Provider} model {Value}",
        _ => $"a specific {Provider} device",
    };
}

public enum SessionExitMode
{
    Off,

    SameAsReset,

    Own,
}

public sealed record SessionExitSettings
{
    public SessionExitMode Mode { get; init; }

    public IReadOnlyList<InputControlId>? Combination { get; init; }

    public TimeSpan? Hold { get; init; }
}

public sealed record ControllerProfile
{
    public required DeviceMatch Device { get; init; }

    public string Name { get; init; } = string.Empty;

    public bool Enabled { get; init; } = true;

    public required IReadOnlyList<InputControlId> Combination { get; init; }

    public TimeSpan? Hold { get; init; }

    public AnalogInputSettings? Analog { get; init; }

    public SessionExitSettings? Exit { get; init; }
}

public sealed record InGameResetConfiguration
{
    public static readonly TimeSpan DefaultHold = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan MinimumHold = TimeSpan.FromMilliseconds(300);

    public static readonly TimeSpan MaximumHold = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan DefaultExitHold = TimeSpan.FromSeconds(2);

    public const string SameAsResetWarning = "the menu also receives this combination: if it includes the buttons Dolphin maps to A and START, the menu may open and start the highlighted game before the exit hold completes; a combination without A, B and START (for example the buttons mapped to L + R + Z) avoids it";

    public bool Enabled { get; init; } = true;

    public TimeSpan Hold { get; init; } = DefaultHold;

    public DeviceMatch? OnlyDevice { get; init; }

    public IReadOnlyList<ControllerProfile> Profiles { get; init; } = [];

    public AnalogInputSettings Analog { get; init; } = new();

    public SessionExitMode ExitMode { get; init; }

    public TimeSpan ExitHold { get; init; } = DefaultExitHold;

    public bool ResetPossible => Enabled || Profiles.Any(p => p.Enabled);

    public bool ExitPossible => ExitMode != SessionExitMode.Off || Profiles.Any(p => p.Exit is { Mode: not SessionExitMode.Off });

    public static bool IsValidHold(TimeSpan hold) => hold >= MinimumHold && hold <= MaximumHold;

    public void Validate()
    {
        if (!IsValidHold(Hold))
        {
            throw new ArgumentException($"The in-game reset hold time must be between {MinimumHold.TotalMilliseconds:0} and {MaximumHold.TotalMilliseconds:0} ms.");
        }

        if (Analog.Problem() is { } analogProblem)
        {
            throw new ArgumentException($"In-game reset: {analogProblem}.");
        }

        if (!IsValidHold(ExitHold))
        {
            throw new ArgumentException($"The exit hold time must be between {MinimumHold.TotalMilliseconds:0} and {MaximumHold.TotalMilliseconds:0} ms.");
        }

        if (ExitMode == SessionExitMode.Own)
        {
            throw new ArgumentException("An exit combination of its own is set per controller (profile), not globally.");
        }

        foreach (var profile in Profiles)
        {
            if (profile.Exit is { } exit)
            {
                if (exit.Hold is { } exitHold && !IsValidHold(exitHold))
                {
                    throw new ArgumentException($"The exit hold time of the profile '{profile.Name}' is out of range.");
                }

                if (exit.Mode == SessionExitMode.Own && CombinationEditor.Problem(exit.Combination ?? []) is { } exitProblem)
                {
                    throw new ArgumentException($"Exit combination of the profile '{profile.Name}': {exitProblem}");
                }
            }

            if (profile.Hold is { } hold && !IsValidHold(hold))
            {
                throw new ArgumentException($"The hold time of the in-game reset profile '{profile.Name}' is out of range.");
            }

            if (CombinationEditor.Problem(profile.Combination) is { } problem)
            {
                throw new ArgumentException($"In-game reset profile '{profile.Name}': {problem}");
            }

            if (profile.Analog?.Problem() is { } profileAnalog)
            {
                throw new ArgumentException($"In-game reset profile '{profile.Name}': {profileAnalog}.");
            }
        }
    }

    public InGameResetConfiguration WithProfile(ControllerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return this with { Profiles = [.. Profiles.Where(p => p.Device != profile.Device), profile] };
    }

    public InGameResetConfiguration WithoutProfile(DeviceMatch device) =>
        this with { Profiles = [.. Profiles.Where(p => p.Device != device)] };

    public ControllerProfile? ProfileFor(InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        ControllerProfile? best = null;
        foreach (var profile in Profiles)
        {
            if (profile.Device.Matches(device) && (best is null || profile.Device.Scope < best.Device.Scope))
            {
                best = profile;
            }
        }

        return best;
    }

    public AnalogInputSettings AnalogFor(InputDeviceInfo device) => ProfileFor(device)?.Analog ?? Analog;

    public ResetBinding? Resolve(InputDeviceInfo device, out string reason)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (OnlyDevice is { } only && !only.Matches(device))
        {
            reason = $"only {only} may reset";
            return null;
        }

        var profile = ProfileFor(device);
        if (!(profile?.Enabled ?? Enabled))
        {
            reason = "in-game reset is off for this controller";
            return null;
        }

        if (ResetCombination(device, profile, out string source, out reason) is not { } ids)
        {
            return null;
        }

        return Bind(device, profile, ids, profile?.Hold ?? Hold, source, out reason);
    }

    public ResetBinding? ResolveExit(InputDeviceInfo device, out string reason)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (OnlyDevice is { } only && !only.Matches(device))
        {
            reason = $"only {only} may exit";
            return null;
        }

        var profile = ProfileFor(device);
        var exit = profile?.Exit;
        var mode = exit?.Mode ?? ExitMode;
        var hold = exit?.Hold ?? ExitHold;
        switch (mode)
        {
            case SessionExitMode.SameAsReset:
                if (ResetCombination(device, profile, out string source, out reason) is not { } ids)
                {
                    return null;
                }

                return Bind(device, profile, ids, hold, $"exit, same as the reset {source}", out reason) is { } same
                    ? same with { Note = SameAsResetWarning }
                    : null;

            case SessionExitMode.Own when exit?.Combination is { Count: > 0 } own:
                return Bind(device, profile, own, hold, "exit, profile", out reason);

            case SessionExitMode.Own:
                reason = "no exit combination captured for this controller";
                return null;

            default:
                reason = profile?.Exit is null ? "exit from the controller is off" : "exit from the controller is off for this controller";
                return null;
        }
    }

    private static IReadOnlyList<InputControlId>? ResetCombination(InputDeviceInfo device, ControllerProfile? profile, out string source, out string reason)
    {
        reason = string.Empty;
        if (profile is not null)
        {
            source = "profile";
            return profile.Combination;
        }

        if (device.DefaultCombination is { } defaults)
        {
            source = "default";
            return defaults;
        }

        source = string.Empty;
        reason = "no combination configured; capture one (the layout of this device is not known)";
        return null;
    }

    private ResetBinding? Bind(InputDeviceInfo device, ControllerProfile? profile, IReadOnlyList<InputControlId> ids, TimeSpan hold, string source, out string reason)
    {
        if (CombinationEditor.Problem(ids) is { } problem)
        {
            reason = problem;
            return null;
        }

        if (device.ToSet(ids) is not { } set)
        {
            reason = "the combination uses controls this device does not have";
            return null;
        }

        if (CaptureFilter.UsesAnalog(device, ids) && !(profile?.Analog ?? Analog).Enabled)
        {
            reason = "the combination uses analog inputs, which are off for this controller";
            return null;
        }

        reason = string.Empty;
        return new ResetBinding(set, hold, $"{device.Describe(ids)} ({source})");
    }
}

public sealed record ResetBinding(ControlSet Required, TimeSpan Hold, string Description)
{
    public string? Note { get; init; }
}

public static class CombinationEditor
{
    public const int MinimumControls = 2;

    public const int MaximumControls = 8;

    public static string? Problem(IReadOnlyList<InputControlId> combination)
    {
        ArgumentNullException.ThrowIfNull(combination);
        if (combination.Distinct().Count() != combination.Count)
        {
            return "a control appears twice in the combination";
        }

        if (combination.Count < MinimumControls)
        {
            return $"the combination needs at least {MinimumControls} controls";
        }

        return combination.Count > MaximumControls ? $"the combination can have at most {MaximumControls} controls" : null;
    }
}
