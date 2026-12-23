using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nautic.Core.Session;
using Nautic.Core.Settings;
using Nautic.Core.Updates;
using Nautic.Presentation.Localization;
using Nautic.Presentation.Services;

namespace Nautic.Presentation.ViewModels;

public enum SettingsTab
{
    General,
    Library,
    Controllers,
    Appearance,
}

public sealed partial class MainViewModel : LocalizedObject, IDisposable
{
    private readonly IDialogService dialogs;
    private readonly AppInfo info;
    private readonly AppServices services;
    private AppSettings savedSettings = AppSettings.Defaults;
    private GeneralState? savedState;
    private bool readOnly;

    private bool autoSave;

    private bool userChanged;

    private bool saveFailed;
    private bool saving;
    private GeneralState? observedState;
    private CancellationTokenSource? pendingSave;

    private bool settingsUnavailable;
    private CancellationTokenSource? sessionStop;
    private bool closeAfterSession;

    private bool dolphinOpened;

    public MainViewModel(Localizer localizer, IDialogService dialogs, AppInfo info, AppServices services)
        : base(localizer)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(services);
        this.dialogs = dialogs;
        this.info = info;
        this.services = services;
        Notices = new Notices(localizer);
        General = new GeneralViewModel(localizer, Notices, services);
        Library = new LibraryViewModel(localizer, Notices, services);
        Controllers = new ControllersViewModel(localizer, Notices, services.Controllers);
        Appearance = new AppearanceViewModel(localizer, services.Files, services.Logos);
        General.ReadinessChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DolphinExecutable));
            OpenDolphinCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(IsConfigured));
            OnPropertyChanged(nameof(IsFooterOk));
            OnPropertyChanged(nameof(CanLaunch));
            OnPropertyChanged(nameof(LaunchStatus));
            LaunchCommand.NotifyCanExecuteChanged();
            OnEdited();
        };
        General.EnvironmentChanged += (_, _) => Library.SetEnvironment(General.Environment);
        General.PropertyChanged += (_, e) =>
        {
            if (General.State != observedState)
            {
                observedState = General.State;
                userChanged |= autoSave;
            }

            UpdateUnsavedChanges();
            OnEdited();
            if (e.PropertyName is nameof(GeneralViewModel.HasPreferences) or "")
            {
                OnPropertyChanged(nameof(CanChangeFullscreen));
            }
        };
        Controllers.ChangesChanged += (_, _) => OnPartChanged(Controllers.HasChanges);
        Appearance.ChangesChanged += (_, _) => OnPartChanged(Appearance.HasChanges);
        Appearance.MenuFolderOf = Library.MenuTopFolder;
        Library.Confirm = Confirm;
        Appearance.Confirm = Confirm;
        Library.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LibraryViewModel.MenuOrder))
            {
                Appearance.SampleGames = Library.MenuOrder;
            }
        };
    }

    public Localizer Strings => L;

    public Notices Notices { get; }

    public GeneralViewModel General { get; }

    public LibraryViewModel Library { get; }

    public ControllersViewModel Controllers { get; }

    public AppearanceViewModel Appearance { get; }

    public string Version => info.Version;

    [ObservableProperty]
    public partial SettingsTab SelectedTab { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchStatus), nameof(HasSaveProblem))]
    public partial bool HasUnsavedChanges { get; private set; }

    public TimeSpan AutoSaveDelay { get; set; } = TimeSpan.FromMilliseconds(600);

    public bool IsFooterOk => IsConfigured && !HasSaveProblem;

    public bool HasSaveProblem => userChanged && HasUnsavedChanges && pendingSave is null && !saving;

    public bool IsConfigured => General.IsDolphinValid && General.IsBiosValid;

    public bool CanLaunch => IsConfigured && !IsSessionRunning;

    public string? DolphinExecutable => General.IsDolphinValid ? General.Environment.ExecutablePath : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLaunch), nameof(IsIdle), nameof(CanChangeFullscreen), nameof(LaunchStatus), nameof(MinimizeForSession))]
    [NotifyCanExecuteChangedFor(nameof(LaunchCommand), nameof(StopSessionCommand), nameof(OpenDolphinCommand))]
    public partial bool IsSessionRunning { get; private set; }

    public bool IsIdle => !IsSessionRunning;

    public bool CanChangeFullscreen => IsIdle && General.HasPreferences;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchStatus), nameof(MinimizeForSession))]
    [NotifyCanExecuteChangedFor(nameof(StopSessionCommand))]
    public partial SessionState SessionState { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchStatus))]
    public partial string? CurrentGame { get; private set; }

    public bool MinimizeForSession => IsSessionRunning && SessionState is not (SessionState.Idle or SessionState.Validating or SessionState.Preparing);

    public event EventHandler? CloseRequested;

    public string LaunchStatus => IsSessionRunning ? SessionStatus()
        : L.Get(
            HasSaveProblem && saveFailed ? "Footer_SaveFailed"
            : !General.IsDolphinValid ? "Footer_DolphinRequired"
            : !General.IsBiosValid ? "Footer_BiosRequired"
            : HasSaveProblem ? "Footer_InvalidChanges"
            : "Footer_Ready");

    public async Task InitializeAsync()
    {
        SettingsLoadResult loaded = services.Settings.Load();
        savedSettings = loaded.Settings;
        readOnly = loaded.ReadOnly;
        settingsUnavailable = loaded.Origin == SettingsOrigin.Unavailable;
        General.Load(loaded.Settings);
        Controllers.Load(loaded.Settings.InGameReset);
        Appearance.Load(loaded.Settings.Appearance);
        Appearance.LoadMenu(loaded.Settings.Menu);
        Library.LoadOrganization(loaded.Settings.Menu.FollowsDirectories);
        Library.UseCustomLogo(loaded.Settings.Menu.CubeLogo is not null);
        savedState = General.State;
        SetupPending = loaded.NeedsSetup && !readOnly;
        UpdateUnsavedChanges();
        if (loaded.Origin == SettingsOrigin.Recovered)
        {
            Notices.Show("Notice_SettingsRecovered");
        }
        else if (loaded.Origin == SettingsOrigin.Unavailable)
        {
            Notices.Show("Notice_SettingsUnavailable");
            return;
        }
        else if (readOnly)
        {
            Notices.Show("Notice_SettingsReadOnly");
        }

        await General.DetectDolphinAsync(announce: !SetupPending).ConfigureAwait(true);
        ArmAutoSave();
    }

    private void ArmAutoSave()
    {
        observedState = General.State;
        autoSave = true;
    }

    public bool SetupPending { get; private set; }

    public bool RunSetup()
    {
        if (readOnly)
        {
            return false;
        }

        autoSave = false;
        var setup = new SetupDialogViewModel(L, General, Library, SaveNow);
        try
        {
            dialogs.Show(setup);
        }
        finally
        {
            setup.Detach();
            ArmAutoSave();
        }

        SetupPending = !setup.Completed;
        if (!setup.Completed)
        {
            SelectedTab = SettingsTab.General;
        }

        return setup.Completed;
    }

    public void OnActivated()
    {
        if (IsIdle)
        {
            General.ReloadPreferences();
            if (dolphinOpened)
            {
                Library.ReloadIfFoldersChanged();
            }
        }
    }

    private async Task ReadAgainWhenDolphinExitsAsync(Task exited)
    {
        try
        {
            await exited.ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return;
        }

        OnActivated();
    }

    public bool ConfirmClose()
    {
        if (IsSessionRunning)
        {
            if (CanStopSession() && !ConfirmStop())
            {
                return false;
            }

            if (IsSessionRunning)
            {
                closeAfterSession = true;
                RequestStop();
                return false;
            }
        }

        if (!Flush())
        {
            return true;
        }

        var question = new MessageDialogViewModel(L, MessageKind.Warning, L.Get("Close_NotSavedQuestion"), "Dialog_Close", "Dialog_Cancel", defaultYes: false, choice: true);
        dialogs.Show(question);
        return question.Confirmed;
    }

    public void Dispose()
    {
        pendingSave?.Cancel();
        sessionStop?.Cancel();
        General.Dispose();
        Library.Dispose();
        Controllers.Dispose();
    }

    private bool Confirm(string message, string confirmKey)
    {
        var question = new MessageDialogViewModel(L, MessageKind.Warning, message, confirmKey, "Dialog_Cancel", defaultYes: false, choice: true);
        dialogs.Show(question);
        return question.Confirmed;
    }

    [RelayCommand]
    private void OpenAbout() =>
        dialogs.Show(new AboutDialogViewModel(L, info, services.Updates, ShowUpdateAvailable));

    public async Task CheckUpdatesAutomaticallyAsync(CancellationToken cancellationToken = default)
    {
        if (services.Updates is not { IsConfigured: true } updates)
        {
            return;
        }

        UpdateCheckResult result;
        try
        {
            result = await updates.CheckForUpdatesAsync(forceCheck: false, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (result.Status == UpdateCheckStatus.UpdateAvailable
            && result.Release is { } release
            && !IsSessionRunning
            && !SetupPending)
        {
            ShowUpdateAvailable(release);
        }
    }

    public void ShowUpdateAvailable(Nautic.Core.Updates.ReleaseInfo release)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (services.Updates is not { } updates)
        {
            return;
        }

        var prompt = new UpdateAvailableDialogViewModel(L, info.Version, release, updates.OpenReleaseNotes);
        dialogs.Show(prompt);
        if (!prompt.Accepted)
        {
            updates.DismissVersion(release.Version);
            return;
        }

        if (IsSessionRunning)
        {
            dialogs.Show(new MessageDialogViewModel(L, MessageKind.Warning, L.Get("Update_CloseSessionFirst")));
            return;
        }

        Flush();
        if (!updates.StartUpdate(release, out UpdateStartFailure failure))
        {
            dialogs.Show(new MessageDialogViewModel(
                L,
                MessageKind.Error,
                L.Get(failure switch
                {
                    UpdateStartFailure.InProgress => "Update_InProgressNotice",
                    UpdateStartFailure.LocationNotSupported => "Update_LocationNotSupported",
                    _ => "Update_StartFailed",
                })));
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenDolphin))]
    private void OpenDolphin()
    {
        DolphinOpenResult result = services.Dolphin.Open(General.Environment);
        FollowExit(result);
        switch (result.Status)
        {
            case DolphinOpenStatus.Started or DolphinOpenStatus.BroughtForward:
                dolphinOpened = true;
                break;
            case DolphinOpenStatus.AlreadyOpen:
                dolphinOpened = true;
                Notices.Show("Notice_DolphinAlreadyOpen");
                break;
            case DolphinOpenStatus.OtherDolphinOpen:
                Notices.Show("Notice_OtherDolphinOpen");
                break;
            case DolphinOpenStatus.NotAvailable:
                Notices.Show("Footer_DolphinRequired");
                break;
            default:
                Notices.Show("Notice_DolphinOpenFailed", result.Error ?? string.Empty);
                break;
        }
    }

    private bool CanOpenDolphin() => IsIdle && General.IsDolphinValid;

    private void FollowExit(DolphinOpenResult result)
    {
        if (result.Exited is { } exited)
        {
            _ = ReadAgainWhenDolphinExitsAsync(exited);
        }
    }

    [RelayCommand(CanExecute = nameof(CanLaunch))]
    private async Task LaunchAsync()
    {
        CancelPendingSave();
        if (HasUnsavedChanges)
        {
            userChanged = true;
            SaveNow();
        }

        if (HasUnsavedChanges || savedSettings.Paths.Dolphin is null || savedSettings.Paths.Ipl is null)
        {
            Notices.Show("Notice_LaunchNotSaved");
            return;
        }

        General.ReloadPreferences();
        using var stop = new CancellationTokenSource();
        sessionStop = stop;
        SessionState = SessionState.Validating;
        IsSessionRunning = true;
        try
        {
            SessionResult result = await services.Session.RunAsync(savedSettings, new CurrentContextProgress<SessionStateChange>(OnSessionChanged), stop.Token).ConfigureAwait(true);
            if (result.FinalState == SessionState.Error)
            {
                Notices.Show("Notice_SessionFailed", L.Get(SessionMessages.ReasonKey(result.Failure)));
            }
        }
        catch (DolphinAlreadyOpenException)
        {
            Notices.Show("Notice_CloseDolphin");
        }
        catch (InvalidOperationException)
        {
            if (!services.Session.ShowRunning())
            {
                Notices.Show("Notice_SessionAlreadyRunning");
            }
        }
        finally
        {
            sessionStop = null;
            CurrentGame = null;
            SessionState = SessionState.Idle;
            IsSessionRunning = false;
        }

        if (closeAfterSession)
        {
            closeAfterSession = false;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand(CanExecute = nameof(CanStopSession))]
    private void StopSession()
    {
        if (ConfirmStop())
        {
            RequestStop();
        }
    }

    private bool ConfirmStop() =>
        SessionState is not (SessionState.StartingGame or SessionState.Playing) || Confirm(L.Get("Session_StopGameQuestion"), "Footer_StopSession");

    private void RequestStop()
    {
        sessionStop?.Cancel();
        OnPropertyChanged(nameof(LaunchStatus));
        StopSessionCommand.NotifyCanExecuteChanged();
    }

    private bool CanStopSession() => IsSessionRunning && sessionStop is { IsCancellationRequested: false };

    private void OnSessionChanged(SessionStateChange change)
    {
        if (!IsSessionRunning)
        {
            return;
        }

        CurrentGame = change.To == SessionState.Playing ? change.Reason : null;
        SessionState = change.To;
    }

    private string SessionStatus()
    {
        if (sessionStop is { IsCancellationRequested: true } || SessionState == SessionState.Stopping)
        {
            return L.Get("Session_Stopping");
        }

        return SessionState switch
        {
            SessionState.Validating => L.Get("Session_Validating"),
            SessionState.Preparing => L.Get("Session_Preparing"),
            SessionState.StartingMenu or SessionState.WaitingForGecko => L.Get("Session_StartingMenu"),
            SessionState.MenuReady => L.Get("Session_MenuReady"),
            SessionState.Playing when CurrentGame is { Length: > 0 } game => L.Format("Session_PlayingGame", game),
            SessionState.GameSelected or SessionState.Transitioning or SessionState.StartingGame or SessionState.Playing => L.Get("Session_StartingGame"),
            SessionState.ReturningToMenu => L.Get("Session_ReturningToMenu"),
            _ => L.Get("Session_Stopping"),
        };
    }

    partial void OnSelectedTabChanged(SettingsTab value) => Controllers.SetActive(value == SettingsTab.Controllers);

    private void OnPartChanged(bool changed)
    {
        userChanged |= autoSave && changed;
        UpdateUnsavedChanges();
        OnEdited();
    }

    private void OnEdited()
    {
        if (!autoSave || saving || !userChanged || !HasUnsavedChanges || IsSessionRunning)
        {
            return;
        }

        if (AutoSaveDelay <= TimeSpan.Zero)
        {
            SaveNow();
            return;
        }

        CancelPendingSave();
        var wait = new CancellationTokenSource();
        pendingSave = wait;
        OnPropertyChanged(nameof(HasSaveProblem));
        _ = SaveLaterAsync(wait);
    }

    private async Task SaveLaterAsync(CancellationTokenSource wait)
    {
        try
        {
            await Task.Delay(AutoSaveDelay, wait.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(pendingSave, wait) && wait.IsCancellationRequested)
            {
                pendingSave = null;
            }
        }

        if (ReferenceEquals(pendingSave, wait))
        {
            pendingSave = null;
            wait.Dispose();
            SaveNow();
        }
    }

    private void CancelPendingSave()
    {
        if (pendingSave is { } wait)
        {
            pendingSave = null;
            wait.Cancel();
        }
    }

    private bool Flush()
    {
        CancelPendingSave();
        if (userChanged && HasUnsavedChanges)
        {
            SaveNow();
        }

        return userChanged && HasUnsavedChanges;
    }

    private bool SaveNow()
    {
        if (saving)
        {
            return false;
        }

        if (readOnly)
        {
            saveFailed = true;
            Notices.Show(settingsUnavailable ? "Notice_SettingsUnavailable" : "Notice_SettingsReadOnly");
            UpdateUnsavedChanges();
            return false;
        }

        saving = true;
        try
        {
            AppSettings updated = General.ApplyTo(savedSettings);
            if (!General.IsDolphinValid)
            {
                updated = updated with
                {
                    Paths = updated.Paths with
                    {
                        Dolphin = savedSettings.Paths.Dolphin,
                        DolphinProfile = savedSettings.Paths.DolphinProfile,
                        DolphinUserDirectory = savedSettings.Paths.DolphinUserDirectory,
                    },
                };
            }

            if (!General.IsBiosValid)
            {
                updated = updated with { Paths = updated.Paths with { Ipl = savedSettings.Paths.Ipl }, Boot = updated.Boot with { BiosRegion = savedSettings.Boot.BiosRegion } };
            }

            var appearance = Appearance.State;
            if (Appearance.TitleProblem is not null)
            {
                appearance = appearance with { Title = savedSettings.Appearance.Title };
            }

            var menu = Appearance.MenuState;
            bool logoValid = Appearance.LogoTextProblem is null;
            if (!logoValid)
            {
                menu = menu with { CubeLogo = savedSettings.Menu.CubeLogo, CubeLogoText = savedSettings.Menu.CubeLogoText, CubeLogoColor = savedSettings.Menu.CubeLogoColor };
            }
            else if (Appearance.HasChanges)
            {
                try
                {
                    Appearance.CommitLogo();
                    menu = Appearance.MenuState;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Notices.Show("Notice_SaveFailed", ex.Message);
                    menu = menu with { CubeLogo = savedSettings.Menu.CubeLogo, CubeLogoText = savedSettings.Menu.CubeLogoText, CubeLogoColor = savedSettings.Menu.CubeLogoColor };
                }
            }

            updated = updated with { Appearance = appearance, Menu = menu };
            bool controllersSaved = false;
            if (Controllers.HasChanges)
            {
                try
                {
                    updated = updated with { InGameReset = Controllers.ApplyTo(updated.InGameReset) };
                    controllersSaved = true;
                }
                catch (ArgumentException)
                {
                }
            }

            if (!Equals(updated, savedSettings))
            {
                try
                {
                    services.Settings.Save(updated);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    saveFailed = true;
                    Notices.Show("Notice_SaveFailed", ex.Message);
                    return false;
                }
            }

            saveFailed = false;
            savedSettings = updated;
            if (controllersSaved)
            {
                Controllers.MarkSaved(updated.InGameReset);
            }

            Appearance.MarkSaved(updated.Appearance);
            Appearance.MarkMenuSaved(updated.Menu);
            Library.UseCustomLogo(updated.Menu.CubeLogo is not null);
            savedState = SavedGeneralState();
            return true;
        }
        finally
        {
            saving = false;
            UpdateUnsavedChanges();
            if (!HasUnsavedChanges)
            {
                userChanged = false;
            }
        }
    }

    private GeneralState SavedGeneralState()
    {
        var shown = General.State;
        return shown with
        {
            DolphinPath = General.IsDolphinValid ? shown.DolphinPath : savedSettings.Paths.Dolphin ?? string.Empty,
            ProfileMode = General.IsDolphinValid ? shown.ProfileMode : savedSettings.Paths.DolphinProfile,
            ProfileFolder = General.IsDolphinValid ? shown.ProfileFolder : savedSettings.Paths.DolphinUserDirectory ?? string.Empty,
            BiosPath = General.IsBiosValid ? shown.BiosPath : savedSettings.Paths.Ipl,
            Region = General.IsBiosValid ? shown.Region : savedSettings.Boot.BiosRegion ?? shown.Region,
        };
    }

    private void UpdateUnsavedChanges()
    {
        if (savedState is not { } saved)
        {
            return;
        }

        HasUnsavedChanges = saved != General.State || Controllers.HasChanges || Appearance.HasChanges;
        OnPropertyChanged(nameof(HasSaveProblem));
        OnPropertyChanged(nameof(IsFooterOk));
        OnPropertyChanged(nameof(LaunchStatus));
    }
}

internal sealed class CurrentContextProgress<T>(Action<T> handler) : IProgress<T>
{
    private readonly SynchronizationContext? context = SynchronizationContext.Current;

    public void Report(T value)
    {
        if (context is null)
        {
            handler(value);
            return;
        }

        context.Post(v => handler((T)v!), value);
    }
}
