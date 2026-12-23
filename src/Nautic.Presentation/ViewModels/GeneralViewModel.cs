using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nautic.Core.GameCube;
using Nautic.Core.Settings;
using Nautic.Presentation.Localization;
using Nautic.Presentation.Services;

namespace Nautic.Presentation.ViewModels;

public sealed partial class BiosRegionOption : LocalizedObject
{
    public BiosRegionOption(Localizer localizer, GcRegion region)
        : base(localizer)
    {
        Region = region;
    }

    public GcRegion Region { get; }

    public string Label => Region switch
    {
        GcRegion.NtscU => "NTSC-U",
        GcRegion.Pal => "PAL",
        _ => "NTSC-J",
    };

    public override string ToString() => Label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Effective), nameof(EffectivePath), nameof(IsAvailable), nameof(ToolTip))]
    public partial BiosFile Detected { get; set; } = BiosFile.None;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Effective), nameof(EffectivePath), nameof(IsAvailable), nameof(ToolTip), nameof(IsManual))]
    public partial BiosFile? Manual { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public BiosFile Effective => Manual ?? Detected;

    public string? EffectivePath => Effective.Path;

    public bool IsAvailable => Effective.IsUsable;

    public bool IsManual => Manual is not null;

    public string ToolTip => IsAvailable
        ? L.Format("General_RegionFound", Label)
        : Effective.Path is null ? L.Format("General_RegionMissing", Label) : $"{Label}: {GeneralViewModel.BiosProblem(L, Effective.Status)}";
}

public sealed record GeneralState(
    string DolphinPath,
    DolphinProfileMode ProfileMode,
    string ProfileFolder,
    string? BiosPath,
    GcRegion Region,
    AppLanguage Language);

public sealed partial class GeneralViewModel : LocalizedObject, IDisposable
{
    private readonly Notices notices;
    private readonly AppServices services;
    private CancellationTokenSource? probe;
    private string? probedExecutable;
    private string? lastProfile;
    private string profileFolder = string.Empty;
    private bool loading;

    private SharedPreferences? preferences;

    private bool showingPreferences;

    public GeneralViewModel(Localizer localizer, Notices notices, AppServices services)
        : base(localizer)
    {
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(services);
        this.notices = notices;
        this.services = services;
        Regions = [new(localizer, GcRegion.NtscU), new(localizer, GcRegion.Pal), new(localizer, GcRegion.NtscJ)];

        PalLanguages = [.. Enumerable.Range(0, 6).Select(i => LocalizedOption.Keyed(localizer, i, "BiosLanguage_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
        ntscULanguages = [PalLanguages[0]];
        ntscJLanguages = [LocalizedOption.Keyed(localizer, -1, "BiosLanguage_Japanese")];
        foreach (BiosRegionOption region in Regions)
        {
            region.PropertyChanged += (_, e) =>
            {
                if (ReferenceEquals(region, SelectedRegion) && e.PropertyName is nameof(BiosRegionOption.Effective) or "")
                {
                    OnBiosChanged();
                }
            };
        }

        SelectedRegion = Regions[0];
        Languages =
        [
            LocalizedOption.Fixed(localizer, AppLanguage.Spanish, "Español"),
            LocalizedOption.Fixed(localizer, AppLanguage.English, "English"),
        ];
        SelectedLanguage = Languages.First(o => o.Value == localizer.Effective(localizer.Language));
    }

    public event EventHandler? ReadinessChanged;

    public event EventHandler? EnvironmentChanged;

    public DolphinEnvironment Environment { get; private set; } = DolphinEnvironment.NotSet;

    [ObservableProperty]
    public partial string DolphinPath { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DolphinToolTip))]
    public partial bool IsDolphinValid { get; private set; }

    public string DolphinToolTip => IsDolphinValid ? (HasDolphinDetail ? DolphinDetail : L.Get("General_DolphinValid")) : DolphinProblem;

    public string DolphinAttention => Environment.Status switch
    {
        DolphinStatus.NotSet => string.Empty,
        DolphinStatus.Valid when Environment.ProfileOrigin != ProfileOrigin.None && !Environment.ProfileExists => L.Get("General_ProfileNotFound"),
        DolphinStatus.Valid when Version is { Supported: false } || Version is { Version: null } => VersionText,
        DolphinStatus.Valid => string.Empty,
        _ => DolphinProblem,
    };

    public bool HasDolphinAttention => DolphinAttention.Length > 0;

    public string DolphinProblem => Environment.Status switch
    {
        DolphinStatus.Valid => string.Empty,
        DolphinStatus.NotFound => L.Get("General_DolphinNotFound"),
        DolphinStatus.DriveUnavailable => L.Get("General_DriveUnavailable"),
        DolphinStatus.NotDolphin => L.Get("General_NotDolphin"),
        DolphinStatus.DolphinToolMissing => L.Get("General_DolphinToolMissing"),
        _ => L.Get("General_DolphinMissing"),
    };

    public string DolphinDetail => Environment.Status switch
    {
        DolphinStatus.NotSet => string.Empty,
        DolphinStatus.Valid => string.Join(" · ", new[] { VersionText, ProfileText }.Where(t => t.Length > 0)),
        _ => DolphinProblem,
    };

    public bool HasDolphinDetail => DolphinDetail.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DolphinDetail), nameof(HasDolphinDetail), nameof(DolphinToolTip), nameof(DolphinAttention), nameof(HasDolphinAttention))]
    public partial DolphinVersionInfo? Version { get; set; }

    private string VersionText => Version switch
    {
        null => string.Empty,
        { Version: null } => L.Get("General_VersionUnknown"),
        { Supported: false } => L.Format("General_VersionUnsupported", Version.Version),
        { Tested: true } => L.Format("General_Version", Version.Version),
        _ => L.Format("General_VersionUntested", Version.Version),
    };

    public string ProfileSummary => ProfileText;

    private string ProfileText => Environment.ProfileOrigin switch
    {
        ProfileOrigin.None => string.Empty,
        _ when !Environment.ProfileExists => L.Get("General_ProfileNotFound"),
        var origin => L.Get("ProfileOrigin_" + origin),
    };

    public string EffectiveProfile => Environment.ProfileDirectory ?? string.Empty;

    public IReadOnlyList<BiosRegionOption> Regions { get; }

    [ObservableProperty]
    public partial BiosRegionOption SelectedRegion { get; set; }

    public string IplPath
    {
        get => SelectedRegion.EffectivePath ?? string.Empty;
        set
        {
            string path = value?.Trim().Trim('"') ?? string.Empty;
            if (string.Equals(path, IplPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            SelectedRegion.Manual = path.Length == 0 ? null : CheckBios(path, SelectedRegion.Region);
        }
    }

    public bool IsBiosValid => SelectedRegion.IsAvailable;

    public string BiosToolTip => IsBiosValid ? L.Get("General_BiosValid")
        : SelectedRegion.EffectivePath is null ? L.Get("General_BiosMissing")
        : BiosProblem(L, SelectedRegion.Effective.Status);

    public string BiosDetail => !IsBiosValid && SelectedRegion.EffectivePath is not null ? BiosToolTip : string.Empty;

    public bool HasBiosDetail => BiosDetail.Length > 0;

    public IReadOnlyList<LocalizedOption<AppLanguage>> Languages { get; }

    private readonly IReadOnlyList<LocalizedOption<int>> ntscULanguages;
    private readonly IReadOnlyList<LocalizedOption<int>> ntscJLanguages;

    public IReadOnlyList<LocalizedOption<int>> PalLanguages { get; }

    public IReadOnlyList<LocalizedOption<int>> BiosLanguages => SelectedRegion.Region switch
    {
        GcRegion.Pal => PalLanguages,
        GcRegion.NtscJ => ntscJLanguages,
        _ => ntscULanguages,
    };

    [ObservableProperty]
    public partial LocalizedOption<int>? SelectedBiosLanguage { get; set; }

    public bool CanChooseBiosLanguage => SelectedRegion.Region == GcRegion.Pal && HasPreferences;

    public string? BiosLanguageToolTip => SelectedRegion.Region == GcRegion.Pal ? null : L.Get("General_BiosLanguageFixed");

    [ObservableProperty]
    public partial bool Fullscreen { get; set; }

    public bool HasPreferences => preferences is not null;

    [ObservableProperty]
    public partial LocalizedOption<AppLanguage> SelectedLanguage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomProfile))]
    public partial DolphinProfileMode ProfileMode { get; private set; }

    public bool HasCustomProfile => ProfileMode != DolphinProfileMode.Automatic;

    public GeneralState State => new(
        DolphinPath.Trim(),
        ProfileMode,
        ProfileMode == DolphinProfileMode.Custom ? profileFolder.Trim() : string.Empty,
        SelectedRegion.EffectivePath,
        SelectedRegion.Region,
        SelectedLanguage.Value);

    public void Load(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        loading = true;
        try
        {
            DolphinPath = settings.Paths.Dolphin ?? string.Empty;
            ProfileMode = settings.Paths.DolphinProfile;
            profileFolder = settings.Paths.DolphinUserDirectory ?? string.Empty;
            SelectedLanguage = Languages.First(o => o.Value == L.Effective(settings.Interface.Language switch
            {
                InterfaceLanguage.English => AppLanguage.English,
                InterfaceLanguage.Spanish => AppLanguage.Spanish,
                _ => AppLanguage.System,
            }));
        }
        finally
        {
            loading = false;
        }

        Revalidate();
        BiosRegionOption? saved = settings.Boot.BiosRegion is { } region ? Regions.First(r => r.Region == region) : null;
        SelectedRegion = saved ?? Regions.FirstOrDefault(r => r.IsAvailable) ?? Regions[0];
        if (settings.Paths.Ipl is { } ipl && !string.Equals(ipl, SelectedRegion.Detected.Path, StringComparison.OrdinalIgnoreCase))
        {
            SelectedRegion.Manual = CheckBios(ipl, SelectedRegion.Region);
        }

        OnBiosChanged();
    }

    public AppSettings ApplyTo(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var state = State;
        return settings with
        {
            Paths = settings.Paths with
            {
                Dolphin = state.DolphinPath.Length == 0 ? null : state.DolphinPath,
                DolphinProfile = state.ProfileMode,
                DolphinUserDirectory = state.ProfileFolder.Length == 0 ? null : state.ProfileFolder,
                Ipl = state.BiosPath,
            },
            Boot = settings.Boot with { BiosRegion = state.Region },
            Interface = settings.Interface with
            {
                Language = state.Language switch
                {
                    AppLanguage.English => InterfaceLanguage.English,
                    AppLanguage.Spanish => InterfaceLanguage.Spanish,
                    _ => InterfaceLanguage.System,
                },
            },
        };
    }

    public async Task DetectDolphinAsync(bool announce = true, CancellationToken cancellationToken = default)
    {
        if (DolphinPath.Length > 0)
        {
            return;
        }

        IReadOnlyList<string> found = await services.Dolphin.FindInstallationsAsync(cancellationToken).ConfigureAwait(true);
        if (found.Count > 0 && DolphinPath.Length == 0)
        {
            DolphinPath = found[0];
            if (announce)
            {
                notices.Show("Notice_DolphinDetected", found[0]);
            }
        }
    }

    public void SelectAvailableRegion()
    {
        if (!SelectedRegion.IsAvailable && !SelectedRegion.IsManual && Regions.FirstOrDefault(r => r.IsAvailable) is { } available)
        {
            SelectedRegion = available;
        }
    }

    public void Revalidate()
    {
        Environment = services.Dolphin.Inspect(DolphinPath.Length == 0 ? null : DolphinPath, ProfileMode, profileFolder.Length == 0 ? null : profileFolder);
        IsDolphinValid = Environment.Status == DolphinStatus.Valid;
        foreach (BiosRegionOption region in Regions)
        {
            region.Detected = Environment.HasProfile ? services.Dolphin.FindBios(Environment, region.Region) : BiosFile.None;
            if (region.Manual?.Path is { } manual)
            {
                region.Manual = services.Dolphin.CheckBios(manual, region.Region);
            }
        }

        if (!IsDolphinValid)
        {
            probe?.Cancel();
            probedExecutable = null;
            Version = null;
        }
        else if (!string.Equals(probedExecutable, Environment.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            _ = ProbeVersionAsync(Environment.ExecutablePath!);
        }

        OnPropertyChanged(nameof(DolphinToolTip));
        OnPropertyChanged(nameof(DolphinProblem));
        OnPropertyChanged(nameof(DolphinDetail));
        OnPropertyChanged(nameof(HasDolphinDetail));
        OnPropertyChanged(nameof(DolphinAttention));
        OnPropertyChanged(nameof(HasDolphinAttention));
        OnPropertyChanged(nameof(EffectiveProfile));
        OnBiosChanged();
        ReloadPreferences();
        string profileKey = $"{Environment.Status}|{Environment.ExecutablePath}|{Environment.ProfileDirectory}";
        if (profileKey != lastProfile)
        {
            lastProfile = profileKey;
            EnvironmentChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ReloadPreferences()
    {
        SharedPreferences? read = null;
        if (Environment is { HasProfile: true, ProfileExists: true, ProfileDirectory: { } profile })
        {
            try
            {
                read = services.Dolphin.ReadPreferences(profile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notices.Show("Library_ReadFailed", ex.Message);
            }
        }

        ShowPreferences(read);
    }

    public void Dispose()
    {
        probe?.Cancel();
        probe?.Dispose();
        probe = null;
    }

    internal static string BiosProblem(Localizer l, BiosStatus status) => l.Get(status switch
    {
        BiosStatus.WrongSize => "General_BiosWrongSize",
        BiosStatus.Unreadable => "General_BiosUnreadable",
        BiosStatus.WrongRegion => "General_BiosWrongRegion",
        BiosStatus.DriveUnavailable => "General_DriveUnavailable",
        BiosStatus.NotFound => "General_BiosNotFound",
        _ => "General_BiosValid",
    });

    [RelayCommand]
    private void BrowseDolphin()
    {
        if (services.Files.OpenFile(FileKind.DolphinExecutable, DolphinPath) is { } path)
        {
            DolphinPath = path;
        }
    }

    [RelayCommand]
    private void BrowseBios()
    {
        if (services.Files.OpenFile(FileKind.Bios, IplPath) is { } path)
        {
            IplPath = path;
        }
    }

    [RelayCommand]
    private void DetectBios()
    {
        SelectedRegion.Manual = null;
        Revalidate();
        if (!Environment.HasProfile)
        {
            notices.Show("Notice_BiosNeedsDolphin");
        }
        else if (!IsBiosValid)
        {
            notices.Show("Notice_BiosNotDetected", SelectedRegion.Label);
        }
    }

    [RelayCommand]
    private void UseDolphinProfile()
    {
        ProfileMode = DolphinProfileMode.Automatic;
        profileFolder = string.Empty;
        Revalidate();
    }

    partial void OnDolphinPathChanged(string value)
    {
        if (!loading)
        {
            Revalidate();
        }
    }

    partial void OnSelectedRegionChanged(BiosRegionOption oldValue, BiosRegionOption newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
            OnBiosChanged();
        }
    }

    partial void OnSelectedLanguageChanged(LocalizedOption<AppLanguage> value)
    {
        if (value is not null)
        {
            L.Language = value.Value;
        }
    }

    partial void OnIsDolphinValidChanged(bool value) => ReadinessChanged?.Invoke(this, EventArgs.Empty);

    partial void OnFullscreenChanged(bool value)
    {
        if (!showingPreferences && preferences is { } current && value != current.Fullscreen)
        {
            SavePreferences(current with { Fullscreen = value });
        }
    }

    partial void OnSelectedBiosLanguageChanged(LocalizedOption<int>? value)
    {
        if (!showingPreferences && value is { Value: >= 0 } chosen && CanChooseBiosLanguage && preferences is { } current && chosen.Value != current.GcLanguage)
        {
            SavePreferences(current with { GcLanguage = chosen.Value });
        }
    }

    private void SavePreferences(SharedPreferences desired)
    {
        if (Environment.ProfileDirectory is not { } profile || !string.Equals(desired.ProfileDirectory, profile, StringComparison.OrdinalIgnoreCase))
        {
            ReloadPreferences();
            return;
        }

        PreferenceSaveResult result = services.Dolphin.SavePreferences(profile, preferences!, desired);
        switch (result.Status)
        {
            case SharedSaveStatus.Saved or SharedSaveStatus.Unchanged:
                ShowPreferences(result.Current ?? desired);
                return;
            case SharedSaveStatus.DolphinRunning:
                notices.Show("Notice_PreferenceDolphinRunning");
                break;
            case SharedSaveStatus.ChangedOnDisk:
                notices.Show("Notice_PreferenceChangedOnDisk");
                break;
            case SharedSaveStatus.ProfileMissing:
                notices.Show("Library_ProfileMissing");
                break;
            case SharedSaveStatus.UnsupportedFormat:
                notices.Show("Library_UnsupportedFormat");
                break;
            default:
                notices.Show("Library_SaveFailed", result.Error ?? string.Empty);
                break;
        }

        ShowPreferences(result.Current ?? preferences);
    }

    private void ShowPreferences(SharedPreferences? read)
    {
        preferences = read;
        showingPreferences = true;
        try
        {
            Fullscreen = read?.Fullscreen ?? false;
            OnPropertyChanged(nameof(BiosLanguages));
            SelectedBiosLanguage = SelectedRegion.Region == GcRegion.Pal
                ? PalLanguages.FirstOrDefault(o => o.Value == (read?.GcLanguage ?? 0))
                : BiosLanguages[0];
            OnPropertyChanged(nameof(HasPreferences));
            OnPropertyChanged(nameof(CanChooseBiosLanguage));
            OnPropertyChanged(nameof(BiosLanguageToolTip));
        }
        finally
        {
            showingPreferences = false;
        }
    }

    private BiosFile CheckBios(string path, GcRegion region) =>
        services.Dolphin.CheckBios(path, region);

    private async Task ProbeVersionAsync(string executable)
    {
        probe?.Cancel();
        probe?.Dispose();
        probe = new CancellationTokenSource();
        CancellationToken token = probe.Token;
        probedExecutable = executable;
        Version = null;
        try
        {
            DolphinVersionInfo result = await services.Dolphin.ProbeAsync(executable, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested)
            {
                Version = result;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            if (!token.IsCancellationRequested)
            {
                Version = new DolphinVersionInfo(null, false, false);
            }
        }
    }

    private void OnBiosChanged()
    {
        OnPropertyChanged(nameof(IplPath));
        OnPropertyChanged(nameof(IsBiosValid));
        OnPropertyChanged(nameof(BiosToolTip));
        OnPropertyChanged(nameof(BiosDetail));
        OnPropertyChanged(nameof(HasBiosDetail));
        ShowPreferences(preferences);
        ReadinessChanged?.Invoke(this, EventArgs.Empty);
    }
}
