namespace Nautic.Core.Input;

public sealed record ControllerDraft
{
    public IReadOnlyList<InputControlId>? Combination { get; init; }

    public bool ResetEnabled { get; init; } = true;

    public TimeSpan Hold { get; init; } = InGameResetConfiguration.DefaultHold;

    public SessionExitMode ExitMode { get; init; }

    public IReadOnlyList<InputControlId>? ExitCombination { get; init; }

    public TimeSpan ExitHold { get; init; } = InGameResetConfiguration.DefaultExitHold;

    public AnalogInputSettings Analog { get; init; } = new();

    public static DeviceMatch? BackupMatch(InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.ModelProfilePossible && device.KeySource != DeviceKeySource.PhysicalDevice
            ? new DeviceMatch(device.Provider, DeviceMatchScope.Model, device.ModelKey)
            : null;
    }

    public static ControllerDraft From(InGameResetConfiguration configuration, InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(device);
        var profile = configuration.ProfileFor(device);
        return new ControllerDraft
        {
            Combination = profile?.Combination ?? device.DefaultCombination,
            ResetEnabled = profile?.Enabled ?? configuration.Enabled,
            Hold = profile?.Hold ?? configuration.Hold,
            ExitMode = profile?.Exit?.Mode ?? configuration.ExitMode,
            ExitCombination = profile?.Exit?.Combination,
            ExitHold = profile?.Exit?.Hold ?? configuration.ExitHold,
            Analog = configuration.AnalogFor(device),
        };
    }

    public static ControllerDraft Defaults(InGameResetConfiguration configuration, InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(device);
        var plain = Without(configuration, DeviceMatch.For(device));
        return From(BackupMatch(device) is { } backup ? Without(plain, backup) : plain, device);
    }

    public InGameResetConfiguration ApplyTo(InGameResetConfiguration configuration, InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(device);
        if (Equals(From(configuration, device)))
        {
            return configuration;
        }

        var own = DeviceMatch.For(device);
        var others = Without(configuration, own);
        var backup = BackupMatch(device);
        if (backup is null || others.ProfileFor(device)?.Device != backup)
        {
            return Equals(From(others, device)) ? others : Write(others, own, device);
        }

        bool restoring = Equals(Defaults(configuration, device));
        return restoring && Combination is not { Count: > 0 } ? Without(others, backup) : Write(others, own, device);
    }

    public bool CanBeBackupFor(InGameResetConfiguration configuration, InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(device);
        return BackupMatch(device) is not null && Combination is { Count: > 0 } && !Equals(Defaults(configuration, device));
    }

    public InGameResetConfiguration WithBackup(InGameResetConfiguration configuration, InputDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(device);
        return BackupMatch(device) is { } backup ? Write(Without(configuration, backup), backup, device) : configuration;
    }

    public bool Equals(ControllerDraft? other) =>
        other is not null
        && SameIds(Combination, other.Combination)
        && ResetEnabled == other.ResetEnabled
        && Hold == other.Hold
        && ExitMode == other.ExitMode
        && SameIds(ExitCombination, other.ExitCombination)
        && ExitHold == other.ExitHold
        && Analog == other.Analog;

    public override int GetHashCode() => HashCode.Combine(Combination?.Count, ResetEnabled, Hold, ExitMode, ExitCombination?.Count, ExitHold, Analog);

    private static InGameResetConfiguration Without(InGameResetConfiguration configuration, DeviceMatch match) =>
        configuration.Profiles.Any(p => p.Device == match) ? configuration.WithoutProfile(match) : configuration;

    private InGameResetConfiguration Write(InGameResetConfiguration configuration, DeviceMatch match, InputDeviceInfo device)
    {
        if (ExitMode == SessionExitMode.Own && ExitCombination is not { Count: > 0 })
        {
            throw new ArgumentException("Capture the exit combination first.");
        }

        var combination = Combination ?? (ExitMode == SessionExitMode.Own ? ExitCombination : null);
        if (combination is null)
        {
            if (ExitMode == SessionExitMode.SameAsReset)
            {
                throw new ArgumentException("This controller has no reset combination to share: capture one, or give the exit a combination of its own.");
            }

            throw new ArgumentException("Capture a combination first: a controller's options are saved with it.");
        }

        bool exitInherited = ExitMode != SessionExitMode.Own && ExitMode == configuration.ExitMode && ExitHold == configuration.ExitHold;
        var profile = new ControllerProfile
        {
            Device = match,
            Name = device.Name,
            Enabled = ResetEnabled && Combination is not null,
            Combination = combination,
            Hold = Hold == configuration.Hold ? null : Hold,
            Analog = Analog == configuration.Analog ? null : Analog,
            Exit = exitInherited ? null : new SessionExitSettings
            {
                Mode = ExitMode,
                Combination = ExitMode == SessionExitMode.Own ? ExitCombination : null,
                Hold = ExitHold == configuration.ExitHold ? null : ExitHold,
            },
        };
        var result = configuration.WithProfile(profile);
        result.Validate();
        return result;
    }

    private static bool SameIds(IReadOnlyList<InputControlId>? a, IReadOnlyList<InputControlId>? b) =>
        a is null ? b is null : b is not null && a.SequenceEqual(b);
}
