using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nautic.Core.Input;
using Nautic.Presentation.Localization;
using Nautic.Presentation.Services;

namespace Nautic.Presentation.ViewModels;

public sealed partial class ControllerItemViewModel : LocalizedObject
{
    public ControllerItemViewModel(Localizer localizer, int slot, InputDeviceInfo device, ControllerDraft saved, ControllerDraft? defaults = null)
        : base(localizer)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(saved);
        Slot = slot;
        Device = device;
        Saved = saved;
        Defaults = defaults ?? saved;
        Draft = saved;
    }

    public static int MinimumHoldMs => (int)InGameResetConfiguration.MinimumHold.TotalMilliseconds;

    public static int MaximumHoldMs => (int)InGameResetConfiguration.MaximumHold.TotalMilliseconds;

    public int Slot { get; internal set; }

    public InputDeviceInfo Device
    {
        get;
        internal set
        {
            bool renamed = field is not null && field.Name != value.Name;
            field = value;
            if (renamed)
            {
                OnPropertyChanged(nameof(Name));
            }
        }
    }

    public DeviceMatch Key => DeviceMatch.For(Device);

    public string Name => Identity.Visual switch
    {
        PadVisual.Generic or PadVisual.XboxGeneric or PadVisual.DualShock3 or PadVisual.GameCube => ControlNames.DeviceName(L, Device),
        var known => L.Get("Pad_" + known),
    };

    public PadIdentity Identity
    {
        get;
        internal set
        {
            if (value != field)
            {
                field = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Name));
                OnPropertyChanged(nameof(ConnectionText));
            }
        }
    } = PadIdentity.Generic;

    public string ConnectionText
    {
        get
        {
            string where = Device.ModelKey == "xinput" ? L.Format("Pad_XInputSlot", Device.Slot + 1) : "HID";
            string usb = Identity.VendorId is { } v && Identity.ProductId is { } p
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $" · {v:X4}:{p:X4}")
                : string.Empty;
            return where + usb + (Identity.MayBeCompatible ? " · " + L.Get("Pad_MayBeCompatible") : string.Empty);
        }
    }

    public override string ToString() => Name;

    public ControllerDraft Saved { get; private set; }

    public ControllerDraft Defaults { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IgrEnabled), nameof(IgrHoldMs), nameof(IgrCombination), nameof(HasIgrCombination), nameof(ExitMode),
        nameof(ExitHoldMs), nameof(ExitCombination), nameof(ShowExitFields), nameof(CanCaptureExit), nameof(ShowConflict),
        nameof(AllowAnalog), nameof(ThresholdPercent), nameof(DeadzonePercent), nameof(HysteresisPercent), nameof(IsChanged), nameof(Problem),
        nameof(HasProblem), nameof(ExitIds))]
    public partial ControllerDraft Draft { get; set; }

    public bool IsChanged => !Draft.Equals(Saved);

    public bool IgrEnabled
    {
        get => Draft.ResetEnabled;
        set => Draft = Draft with { ResetEnabled = value };
    }

    public int IgrHoldMs
    {
        get => (int)Draft.Hold.TotalMilliseconds;
        set => Draft = Draft with { Hold = ClampHold(value) };
    }

    public bool HasIgrCombination => Draft.Combination is { Count: > 0 };

    public string IgrCombination => Draft.Combination is { Count: > 0 } ids ? ControlNames.Describe(L, Device, ids) : L.Get("Controllers_NoCombination");

    public SessionExitMode ExitMode
    {
        get => Draft.ExitMode;
        set => Draft = Draft with { ExitMode = value };
    }

    public int ExitHoldMs
    {
        get => (int)Draft.ExitHold.TotalMilliseconds;
        set => Draft = Draft with { ExitHold = ClampHold(value) };
    }

    public bool ShowExitFields => ExitMode != SessionExitMode.Off;

    public bool CanCaptureExit => ExitMode == SessionExitMode.Own;

    public bool ShowConflict => ExitMode == SessionExitMode.SameAsReset;

    public IReadOnlyList<InputControlId>? ExitIds => ExitMode switch
    {
        SessionExitMode.SameAsReset => Draft.Combination,
        SessionExitMode.Own => Draft.ExitCombination,
        _ => null,
    };

    public string ExitCombination => ExitMode switch
    {
        SessionExitMode.SameAsReset => IgrCombination,
        _ when Draft.ExitCombination is { Count: > 0 } own => ControlNames.Describe(L, Device, own),
        _ => L.Get("Controllers_NoCombination"),
    };

    public bool AllowAnalog
    {
        get => Draft.Analog.Enabled;
        set => Draft = Draft with { Analog = Draft.Analog with { Enabled = value } };
    }

    public int ThresholdPercent
    {
        get => Percent(Draft.Analog.Threshold);
        set => SetAnalog(Draft.Analog with { Threshold = Math.Clamp(value / 100.0, AnalogInputSettings.MinimumThreshold, AnalogInputSettings.MaximumThreshold) });
    }

    public int DeadzonePercent
    {
        get => Percent(Draft.Analog.Deadzone);
        set => SetAnalog(Draft.Analog with { Deadzone = Math.Clamp(value / 100.0, 0, AnalogInputSettings.MaximumDeadzone) });
    }

    public int HysteresisPercent
    {
        get => Percent(Draft.Analog.Hysteresis);
        set => SetAnalog(Draft.Analog with { Hysteresis = Math.Clamp(value / 100.0, 0, AnalogInputSettings.MaximumHysteresis) });
    }

    public string Problem
    {
        get
        {
            if (ExitMode == SessionExitMode.Own && Draft.ExitCombination is not { Count: > 0 })
            {
                return L.Get("Controllers_NeedsExitCombination");
            }

            if (ExitMode == SessionExitMode.SameAsReset && !HasIgrCombination)
            {
                return L.Get("Controllers_NeedsIgrCombination");
            }

            if (!HasIgrCombination && ExitMode != SessionExitMode.Own && !Draft.Equals(Defaults))
            {
                return L.Get("Controllers_NeedsCombination");
            }

            bool analogUsed = (Draft.Combination is { } c && CaptureFilter.UsesAnalog(Device, c))
                || (ExitMode == SessionExitMode.Own && Draft.ExitCombination is { } e && CaptureFilter.UsesAnalog(Device, e));
            return analogUsed && !AllowAnalog ? L.Get("Controllers_NeedsAnalog") : string.Empty;
        }
    }

    public bool HasProblem => Problem.Length > 0;

    internal void Reset(ControllerDraft saved, ControllerDraft defaults)
    {
        Saved = saved;
        Defaults = defaults;
        Draft = saved;
        OnPropertyChanged(nameof(IsChanged));
    }

    private static int Percent(double value) => (int)Math.Round(value * 100, MidpointRounding.AwayFromZero);

    private static TimeSpan ClampHold(int ms) => TimeSpan.FromMilliseconds(Math.Clamp(ms, MinimumHoldMs, MaximumHoldMs));

    private void SetAnalog(AnalogInputSettings analog)
    {
        if (analog.Problem() is null)
        {
            Draft = Draft with { Analog = analog };
        }
        else
        {
            OnPropertyChanged(string.Empty);
        }
    }
}

public enum CaptureTarget
{
    ReturnToMenu,
    Exit,
}

public sealed partial class ControllersViewModel : LocalizedObject, IDisposable
{
    public static readonly TimeSpan ReadInterval = TimeSpan.FromMilliseconds(40);

    public const int ScanEveryTicks = 25;

    private readonly Notices notices;
    private readonly IControllerInput input;
    private readonly Dictionary<DeviceMatch, (InputDeviceInfo Device, ControllerDraft Draft)> pending = [];
    private InGameResetConfiguration saved = new();
    private IGamepadSource? providers;
    private AnalogGamepadSource? source;
    private IDisposable? ticker;
    private int ticksToScan;
    private CaptureViewModel? capture;
    private ControllerItemViewModel? captureItem;
    private CombinationTest? test;
    private bool active;

    public ControllersViewModel(Localizer localizer, Notices notices, IControllerInput input)
        : base(localizer)
    {
        ArgumentNullException.ThrowIfNull(notices);
        this.notices = notices;
        this.input = input;
        ExitModes =
        [
            LocalizedOption.Keyed(localizer, SessionExitMode.Off, "ExitMode_Off"),
            LocalizedOption.Keyed(localizer, SessionExitMode.Own, "ExitMode_Own"),
            LocalizedOption.Keyed(localizer, SessionExitMode.SameAsReset, "ExitMode_Same"),
        ];
        Devices.CollectionChanged += (_, _) =>
        {
            if (SelectedDevice is null || !Devices.Contains(SelectedDevice))
            {
                SelectedDevice = Devices.FirstOrDefault();
            }

            OnPropertyChanged(nameof(HasDevices));
        };
    }

    public event EventHandler? ChangesChanged;

    public ObservableCollection<ControllerItemViewModel> Devices { get; } = [];

    public bool HasDevices => Devices.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedExitMode))]
    public partial ControllerItemViewModel? SelectedDevice { get; set; }

    public IReadOnlyList<LocalizedOption<SessionExitMode>> ExitModes { get; }

    public LocalizedOption<SessionExitMode>? SelectedExitMode
    {
        get => SelectedDevice is null ? null : ExitModes.First(o => o.Value == SelectedDevice.ExitMode);
        set
        {
            if (SelectedDevice is not null && value is not null && SelectedDevice.ExitMode != value.Value)
            {
                StopTest();
                SelectedDevice.ExitMode = value.Value;
                OnPropertyChanged();
            }
        }
    }

    [ObservableProperty]
    public partial bool IsAdvancedExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeldText))]
    public partial string HeldText { get; private set; } = string.Empty;

    public bool HasHeldText => HeldText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTestingReturn), nameof(IsTestingExit))]
    public partial CaptureTarget? TestTarget { get; private set; }

    public bool IsTestingReturn => TestTarget == CaptureTarget.ReturnToMenu;

    public bool IsTestingExit => TestTarget == CaptureTarget.Exit;

    [ObservableProperty]
    public partial double TestProgress { get; private set; }

    [ObservableProperty]
    public partial string TestText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool TestPassed { get; private set; }

    public bool HasChanges => pending.Count > 0 || Devices.Any(d => d.IsChanged);

    [ObservableProperty]
    public partial PadLive? Live { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCapturingReturn), nameof(IsCapturingExit), nameof(IsCapturing))]
    public partial CaptureViewModel? ActiveCapture { get; private set; }

    public bool IsCapturing => ActiveCapture is not null;

    public bool IsCapturingReturn => ActiveCapture?.Target == CaptureTarget.ReturnToMenu;

    public bool IsCapturingExit => ActiveCapture?.Target == CaptureTarget.Exit;

    public string HoldToolTip => L.Format("Controllers_HoldTip", ControllerItemViewModel.MinimumHoldMs, ControllerItemViewModel.MaximumHoldMs);

    public void Load(InGameResetConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        saved = configuration;
        pending.Clear();
        foreach (var item in Devices)
        {
            item.Reset(ControllerDraft.From(saved, item.Device), ControllerDraft.Defaults(saved, item.Device));
        }

        source?.Reconfigure();
        RaiseChanges();
    }

    internal static string? DraftProblemKey(ControllerDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.ExitMode == SessionExitMode.Own && draft.ExitCombination is not { Count: > 0 })
        {
            return "Controllers_NeedsExitCombination";
        }

        if ((draft.Combination ?? (draft.ExitMode == SessionExitMode.Own ? draft.ExitCombination : null)) is not null)
        {
            return null;
        }

        return draft.ExitMode == SessionExitMode.SameAsReset ? "Controllers_NeedsIgrCombination" : "Controllers_NeedsCombination";
    }

    public InGameResetConfiguration ApplyTo(InGameResetConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connected = Devices.Where(d => d.IsChanged).OrderBy(d => ReferenceEquals(d, SelectedDevice) ? 0 : 1).Select(d => (d.Device, d.Draft));
        var edits = connected.Concat(pending.Values).ToList();
        var result = configuration;
        foreach (var (device, draft) in edits)
        {
            var item = Devices.FirstOrDefault(d => d.Device == device);
            if (item is { HasProblem: true })
            {
                throw new ArgumentException($"{item.Name}: {item.Problem}");
            }

            try
            {
                result = draft.ApplyTo(result, device);
            }
            catch (ArgumentException ex)
            {
                string name = item?.Name ?? ControlNames.DeviceName(L, device);
                throw new ArgumentException($"{name}: {(DraftProblemKey(draft) is { } key ? L.Get(key) : ex.Message)}", ex);
            }
        }

        var backups = edits
            .Where(e => e.Draft.CanBeBackupFor(configuration, e.Device))
            .GroupBy(e => ControllerDraft.BackupMatch(e.Device))
            .Select(g => g.First());
        foreach (var (device, draft) in backups)
        {
            result = draft.WithBackup(result, device);
        }

        return result;
    }

    public void MarkSaved(InGameResetConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        saved = configuration;
        pending.Clear();
        foreach (var item in Devices)
        {
            item.Reset(ControllerDraft.From(saved, item.Device), ControllerDraft.Defaults(saved, item.Device));
        }

        source?.Reconfigure();
        RaiseChanges();
    }

    public void SetActive(bool value)
    {
        if (value == active)
        {
            return;
        }

        active = value;
        if (value)
        {
            if (providers is null)
            {
                providers = input.Open();
                source = new AnalogGamepadSource(providers, AnalogFor, () => input.Now);
            }

            ScanDevices();
            ticker = input.Every(ReadInterval, Tick);
        }
        else
        {
            ticker?.Dispose();
            ticker = null;
            StopTest();
            EndCapture();
            HeldText = string.Empty;
            Live = null;
        }
    }

    public void Dispose()
    {
        ticker?.Dispose();
        ticker = null;
        active = false;
        source?.Dispose();
        source = null;
        providers = null;
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        if (source is not null)
        {
            ScanDevices();
        }
    }

    [RelayCommand]
    private void Capture(CaptureTarget target)
    {
        if (SelectedDevice is not { } item)
        {
            return;
        }

        if (source is null)
        {
            return;
        }

        StopTest();
        EndCapture();
        var running = new CaptureViewModel(L, item.Device, item.AllowAnalog, input.Now, target);
        running.CloseRequested += (_, _) =>
        {
            if (!ReferenceEquals(running, capture))
            {
                return;
            }

            if (running.Confirmed && running.Result is { } ids && Devices.Contains(item))
            {
                item.Draft = target == CaptureTarget.ReturnToMenu
                    ? item.Draft with { Combination = ids }
                    : item.Draft with { ExitCombination = ids };
                RaiseChanges();
            }

            EndCapture();
        };
        capture = running;
        captureItem = item;
        ActiveCapture = running;
    }

    private void EndCapture()
    {
        capture = null;
        captureItem = null;
        ActiveCapture = null;
    }

    [RelayCommand]
    private void Test(CaptureTarget target)
    {
        if (SelectedDevice is not { } item)
        {
            return;
        }

        if (source is null)
        {
            return;
        }

        if (test is not null && TestTarget == target)
        {
            StopTest();
            return;
        }

        StopTest();
        TestTarget = target;
        TestProgress = 0;
        TestPassed = false;
        if (item.HasProblem)
        {
            TestText = item.Problem;
            return;
        }

        ResetBinding? binding;
        try
        {
            var edited = item.Draft.ApplyTo(saved, item.Device) with { OnlyDevice = null };
            binding = target == CaptureTarget.ReturnToMenu
                ? edited.Resolve(item.Device, out _)
                : edited.ResolveExit(item.Device, out _);
        }
        catch (ArgumentException)
        {
            binding = null;
        }

        if (binding is null)
        {
            TestText = L.Get(target == CaptureTarget.ReturnToMenu && !item.IgrEnabled ? "Controllers_TestIgrOff" : "Controllers_TestNoCombination");
            return;
        }

        test = new CombinationTest(binding);
        TestText = L.Get("Capture_Release");
    }

    [RelayCommand]
    private void RestoreDefaults()
    {
        if (SelectedDevice is not { } item)
        {
            return;
        }

        StopTest();
        item.Draft = ControllerDraft.Defaults(saved, item.Device);
        OnPropertyChanged(nameof(SelectedExitMode));
        if (!item.HasIgrCombination)
        {
            notices.Show("Notice_NoDefaultCombination");
        }

        RaiseChanges();
    }

    partial void OnSelectedDeviceChanged(ControllerItemViewModel? value)
    {
        StopTest();
        EndCapture();
        HeldText = string.Empty;
        Live = null;
    }

    private AnalogInputSettings AnalogFor(InputDeviceInfo device) =>
        Devices.FirstOrDefault(d => d.Key == DeviceMatch.For(device))?.Draft.Analog ?? saved.AnalogFor(device);

    private void Tick()
    {
        if (--ticksToScan <= 0)
        {
            ScanDevices();
        }

        if (source is null)
        {
            return;
        }

        if (capture is { } capturing && captureItem is { } captured)
        {
            var read = Devices.Contains(captured) ? source.Read(captured.Slot) : GamepadReading.Disconnected;
            capturing.Feed(read, input.Now);
            ShowLive(captured, read);
            return;
        }

        if (SelectedDevice is not { } item)
        {
            return;
        }

        var reading = source.Read(item.Slot);
        ShowLive(item, reading);
        HeldText = !reading.Connected ? string.Empty
            : reading.Pressed.IsEmpty ? "-"
            : string.Join(", ", reading.Pressed.Indices().Where(i => i < item.Device.Controls.Count).Select(i => ControlNames.Name(L, item.Device.Controls[i])));
        if (test is { } running)
        {
            UpdateTest(running, reading, item);
        }
    }

    private void UpdateTest(CombinationTest running, GamepadReading reading, ControllerItemViewModel item)
    {
        if (!reading.Connected)
        {
            StopTest();
            TestText = L.Get("Controllers_TestDisconnected");
            return;
        }

        TestProgress = running.Update(input.Now, reading);
        if (running.Completed)
        {
            test = null;
            TestPassed = true;
            TestText = L.Get("Controllers_TestPassed");
            return;
        }

        var combination = TestTarget == CaptureTarget.Exit && item.ExitMode == SessionExitMode.Own ? item.Draft.ExitCombination : item.Draft.Combination;
        int total = combination?.Count ?? 0;
        int held = combination?.Count(id => item.Device.IndexOf(id) is var i and >= 0 && reading.Pressed.Contains(i)) ?? 0;
        TestText = running.Phase switch
        {
            ResetHoldPhase.WaitingForRelease => L.Get("Capture_Release"),
            ResetHoldPhase.Holding => L.Format("Controllers_TestHolding", (int)Math.Round(TestProgress * 100)),
            _ => L.Format("Controllers_TestPress", held, total),
        };
    }

    private void ShowLive(ControllerItemViewModel item, GamepadReading reading)
    {
        var live = reading.Connected ? new PadLive(reading.Pressed, ControllerVisuals.Positions(item.Device, item.Identity.Visual, reading)) : null;
        if (live != Live)
        {
            Live = live;
        }
    }

    private void StopTest()
    {
        test = null;
        TestTarget = null;
        TestProgress = 0;
        TestPassed = false;
        TestText = string.Empty;
    }

    private void ScanDevices()
    {
        ticksToScan = ScanEveryTicks;
        if (providers is null)
        {
            return;
        }

        var connected = GamepadDevices.ConnectedSlots(providers);
        var keys = connected.Select(c => DeviceMatch.For(c.Device)).ToList();
        foreach (var gone in Devices.Where(d => !keys.Contains(d.Key)).ToList())
        {
            if (gone.IsChanged)
            {
                pending[gone.Key] = (gone.Device, gone.Draft);
            }

            if (ReferenceEquals(gone, SelectedDevice) || ReferenceEquals(gone, captureItem))
            {
                StopTest();
                notices.Show("Notice_ControllerDisconnected", gone.Name);
            }

            Devices.Remove(gone);
        }

        int xinputSlots = connected.Count(c => c.Device.ModelKey == "xinput");
        var xinputHid = input.XInputHidModels;
        foreach (var (slot, device) in connected)
        {
            var key = DeviceMatch.For(device);
            var identity = ControllerVisuals.Identify(device, xinputSlots, xinputHid);
            if (Devices.FirstOrDefault(d => d.Key == key) is { } existing)
            {
                existing.Slot = slot;
                existing.Device = device;
                existing.Identity = identity;
                continue;
            }

            var item = new ControllerItemViewModel(L, slot, device, ControllerDraft.From(saved, device), ControllerDraft.Defaults(saved, device)) { Identity = identity };
            if (pending.Remove(key, out var kept))
            {
                item.Draft = kept.Draft;
            }

            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ControllerItemViewModel.Draft))
                {
                    source?.Reconfigure();
                    RaiseChanges();
                }
            };
            Devices.Add(item);
        }

        RaiseChanges();
    }

    private void RaiseChanges()
    {
        OnPropertyChanged(nameof(HasChanges));
        ChangesChanged?.Invoke(this, EventArgs.Empty);
    }
}

public sealed record PadLive(ControlSet Pressed, PadPositions Positions);

public sealed partial class CaptureViewModel : DialogViewModel
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly InputDeviceInfo? device;
    private readonly bool analog;
    private ButtonCapture? capture;
    private TimeSpan started;
    private TimeSpan lastNow;
    private string statusKey = "Capture_Release";
    private object?[] statusArgs = [];

    public CaptureViewModel(Localizer localizer, InputDeviceInfo device, bool analogEnabled, TimeSpan now, CaptureTarget target = CaptureTarget.ReturnToMenu)
        : base(localizer, target == CaptureTarget.Exit ? "Capture_TitleExit" : "Capture_Title")
    {
        ArgumentNullException.ThrowIfNull(device);
        this.device = device;
        analog = analogEnabled;
        Target = target;
        DeviceName = ControlNames.DeviceName(localizer, device);
        Retry = new RelayCommand(() => Restart(lastNow), () => !IsCapturing);
        Save = new RelayCommand(
            () =>
            {
                Confirmed = true;
                Close.Execute(null);
            },
            () => CanSave);
        Restart(now);
    }

    public string DeviceName { get; }

    public CaptureTarget Target { get; }

    [ObservableProperty]
    public partial int RemainingSeconds { get; private set; }

    public string AnalogText => L.Get(analog ? "Capture_AnalogOn" : "Capture_DigitalOnly");

    public IRelayCommand Retry { get; }

    public IRelayCommand Save { get; }

    public bool Confirmed { get; private set; }

    public IReadOnlyList<InputControlId>? Result { get; private set; }

    public string StatusText => statusArgs.Length == 0 ? L.Get(statusKey) : L.Format(statusKey, statusArgs);

    [ObservableProperty]
    public partial string CapturedText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(Retry))]
    public partial bool IsCapturing { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(Save))]
    public partial bool CanSave { get; private set; }

    [ObservableProperty]
    public partial bool HasError { get; private set; }

    public void Feed(GamepadReading reading, TimeSpan now)
    {
        lastNow = now;
        if (capture is not { } running || device is null)
        {
            return;
        }

        var status = running.Feed(reading);
        CapturedText = running.Controls.Count == 0 ? string.Empty
            : string.Join(" + ", running.Controls.Where(i => i < device.Controls.Count).Select(i => ControlNames.Name(L, device.Controls[i])));
        switch (status)
        {
            case CaptureStatus.WaitingForRelease:
                SetStatus("Capture_Release");
                break;
            case CaptureStatus.Listening:
                SetStatus("Capture_Waiting");
                break;
            case CaptureStatus.Pressing:
                SetStatus("Capture_Pressing");
                break;
            case CaptureStatus.Completed:
                Finish(running.Result(device));
                return;
            case CaptureStatus.Disconnected:
                Fail("Capture_Disconnected");
                return;
            case CaptureStatus.TooManyControls:
                Fail("Capture_TooMany", CombinationEditor.MaximumControls);
                return;
        }

        if (now - started > Timeout && status != CaptureStatus.Pressing)
        {
            Fail("Capture_Timeout");
            return;
        }

        RemainingSeconds = Math.Max(0, (int)Math.Ceiling((Timeout - (now - started)).TotalSeconds));
    }

    private void Restart(TimeSpan now)
    {
        if (device is null)
        {
            return;
        }

        capture = ButtonCapture.For(device, analog);
        started = now;
        lastNow = now;
        Result = null;
        CanSave = false;
        HasError = false;
        IsCapturing = true;
        RemainingSeconds = (int)Timeout.TotalSeconds;
        CapturedText = string.Empty;
        SetStatus("Capture_Release");
    }

    private void Finish(IReadOnlyList<InputControlId> ids)
    {
        capture = null;
        IsCapturing = false;
        CapturedText = ControlNames.Describe(L, device!, ids);
        if (ids.Count < CombinationEditor.MinimumControls)
        {
            Fail("Capture_TooFew", CombinationEditor.MinimumControls);
            return;
        }

        if (CombinationEditor.Problem(ids) is not null)
        {
            Fail("Capture_Invalid");
            return;
        }

        Result = ids;
        CanSave = true;
        SetStatus("Capture_Done");
    }

    private void Fail(string key, params object?[] args)
    {
        capture = null;
        IsCapturing = false;
        CanSave = false;
        HasError = true;
        SetStatus(key, args);
    }

    private void SetStatus(string key, params object?[] args)
    {
        if (key == statusKey && args.Length == 0 && statusArgs.Length == 0)
        {
            return;
        }

        statusKey = key;
        statusArgs = args;
        OnPropertyChanged(nameof(StatusText));
    }
}
