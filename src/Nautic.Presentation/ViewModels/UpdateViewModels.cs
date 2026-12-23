using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nautic.Core.Updates;
using Nautic.Presentation.Localization;

namespace Nautic.Presentation.ViewModels;

public sealed class UpdateAvailableDialogViewModel : DialogViewModel
{
    private readonly Action<Uri>? openReleaseNotes;

    public UpdateAvailableDialogViewModel(
        Localizer localizer,
        string currentVersion,
        ReleaseInfo release,
        Action<Uri>? openReleaseNotes = null)
        : base(localizer, "Window_Title")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentVersion);
        ArgumentNullException.ThrowIfNull(release);
        CurrentVersion = currentVersion;
        Release = release;
        this.openReleaseNotes = openReleaseNotes;

        UpdateCommand = new RelayCommand(() =>
        {
            Accepted = true;
            Close.Execute(null);
        });
        OpenReleaseNotesCommand = new RelayCommand(
            () =>
            {
                if (Release.ReleaseNotesUrl is { } url)
                {
                    this.openReleaseNotes?.Invoke(url);
                }
            },
            () => Release.ReleaseNotesUrl is not null && this.openReleaseNotes is not null);
    }

    public string CurrentVersion { get; }

    public ReleaseInfo Release { get; }

    public string NewVersion => Release.Version.ToString();

    public bool HasReleaseNotes => Release.ReleaseNotesUrl is not null && openReleaseNotes is not null;

    public bool Accepted { get; private set; }

    public IRelayCommand UpdateCommand { get; }

    public IRelayCommand OpenReleaseNotesCommand { get; }
}

public enum UpdaterUiState
{
    Preparing,
    Downloading,
    Verifying,
    WaitingForClose,
    Installing,
    Recovering,
    Finished,
    Error,
}

public sealed partial class UpdaterWindowViewModel : LocalizedObject
{
    private readonly Action? cancelAction;
    private readonly Action? openLogAction;

    public UpdaterWindowViewModel(
        Localizer localizer,
        string currentVersion,
        string targetVersion,
        Action? cancelAction = null,
        Action? openLogAction = null)
        : base(localizer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetVersion);
        CurrentVersion = currentVersion;
        TargetVersion = targetVersion;
        this.cancelAction = cancelAction;
        this.openLogAction = openLogAction;

        CancelCommand = new RelayCommand(RequestCancel, () => CanCancel);
        OpenLogCommand = new RelayCommand(() => this.openLogAction?.Invoke(), () => this.openLogAction is not null);
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty), () => !IsCriticalSection);
    }

    public event EventHandler? CloseRequested;

    public string CurrentVersion { get; }

    public string TargetVersion { get; }

    public IRelayCommand CancelCommand { get; }

    public IRelayCommand OpenLogCommand { get; }

    public IRelayCommand CloseCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsProgressVisible),
        nameof(IsFinished),
        nameof(IsError),
        nameof(CanCancel),
        nameof(IsCriticalSection),
        nameof(StatusText),
        nameof(HintText),
        nameof(HasHint),
        nameof(HasDetailRight))]
    public partial UpdaterUiState State { get; private set; } = UpdaterUiState.Preparing;

    [ObservableProperty]
    public partial double ProgressValue { get; private set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailRight))]
    public partial string DetailRightText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string FinishedTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string FinishedMessage { get; private set; } = string.Empty;

    public bool HasOpenLog => openLogAction is not null;

    public string WindowTitle => L.Get("Update_WindowTitle");

    public string Heading => State == UpdaterUiState.Recovering
        ? L.Get("Update_RecoveringHeading")
        : L.Get("Update_Heading");

    public string VersionLine => L.Format("About_Version", TargetVersion);

    public bool IsProgressVisible => State is not (UpdaterUiState.Finished or UpdaterUiState.Error);

    public bool IsFinished => State == UpdaterUiState.Finished;

    public bool IsError => State == UpdaterUiState.Error;

    public bool IsCriticalSection => State is UpdaterUiState.Installing or UpdaterUiState.Recovering;

    public bool CanCancel => State is UpdaterUiState.Preparing
        or UpdaterUiState.Downloading
        or UpdaterUiState.Verifying
        or UpdaterUiState.WaitingForClose;

    public bool HasDetailRight => State == UpdaterUiState.Downloading && !string.IsNullOrEmpty(DetailRightText);

    public string StatusText => State switch
    {
        UpdaterUiState.Preparing => L.Get("Update_StatePreparing"),
        UpdaterUiState.Downloading => L.Get("Update_StateDownloading"),
        UpdaterUiState.Verifying => L.Get("Update_StateVerifying"),
        UpdaterUiState.WaitingForClose => L.Get("Update_StateWaiting"),
        UpdaterUiState.Installing => L.Get("Update_StateInstalling"),
        UpdaterUiState.Recovering => L.Get("Update_StateRecovering"),
        _ => string.Empty,
    };

    public string HintText => State switch
    {
        UpdaterUiState.WaitingForClose => L.Get("Update_HintWaiting"),
        UpdaterUiState.Installing => L.Get("Update_HintInstalling"),
        UpdaterUiState.Recovering => L.Get("Update_HintRecovering"),
        _ => string.Empty,
    };

    public bool HasHint => !string.IsNullOrEmpty(HintText);

    public void SetPreparing()
    {
        DetailRightText = string.Empty;
        ProgressValue = 0;
        IsIndeterminate = true;
        SetState(UpdaterUiState.Preparing);
    }

    public void SetDownloading(DownloadProgress progress)
    {
        if (progress.TotalBytes is > 0 and var total)
        {
            IsIndeterminate = false;
            ProgressValue = progress.Fraction ?? 0;
            DetailRightText = L.Format("Update_DownloadBytesOf", FormatMegabytes(progress.BytesRead), FormatMegabytes(total));
        }
        else
        {
            IsIndeterminate = true;
            ProgressValue = 0;
            DetailRightText = progress.BytesRead > 0 ? FormatMegabytes(progress.BytesRead) : string.Empty;
        }

        SetState(UpdaterUiState.Downloading);
    }

    public void SetVerifying()
    {
        DetailRightText = string.Empty;
        ProgressValue = 0;
        IsIndeterminate = true;
        SetState(UpdaterUiState.Verifying);
    }

    public void SetWaitingForClose()
    {
        DetailRightText = string.Empty;
        ProgressValue = 0;
        IsIndeterminate = true;
        SetState(UpdaterUiState.WaitingForClose);
    }

    public void SetInstalling(double? progress = null)
    {
        DetailRightText = string.Empty;
        if (progress is { } value)
        {
            IsIndeterminate = false;
            ProgressValue = Math.Clamp(value, 0, 1);
        }
        else
        {
            IsIndeterminate = true;
            ProgressValue = 0;
        }

        SetState(UpdaterUiState.Installing);
    }

    public void SetRecovering()
    {
        DetailRightText = string.Empty;
        ProgressValue = 0;
        IsIndeterminate = true;
        SetState(UpdaterUiState.Recovering);
        OnPropertyChanged(nameof(Heading));
    }

    public void SetFinished(bool reopeningSettings = true)
    {
        DetailRightText = string.Empty;
        ProgressValue = 1;
        IsIndeterminate = false;
        FinishedTitle = L.Format("Update_Finished", TargetVersion);
        FinishedMessage = reopeningSettings ? L.Get("Update_Reopening") : string.Empty;
        SetState(UpdaterUiState.Finished);
    }

    public void SetRecoveredCleanly()
    {
        DetailRightText = string.Empty;
        ProgressValue = 1;
        IsIndeterminate = false;
        FinishedTitle = L.Format("Update_RecoveredTitle", CurrentVersion);
        FinishedMessage = L.Get("Update_Reopening");
        SetState(UpdaterUiState.Finished);
    }

    public void SetError(UpdateInstallOutcome outcome, string? specificMessage = null)
    {
        DetailRightText = string.Empty;
        ProgressValue = 0;
        IsIndeterminate = false;
        ErrorTitle = L.Get("Update_ErrorTitle");
        ErrorMessage = outcome switch
        {
            UpdateInstallOutcome.FailedBeforeModification or UpdateInstallOutcome.RolledBackCleanly =>
                !string.IsNullOrWhiteSpace(specificMessage)
                    ? specificMessage
                    : L.Format("Update_ErrorKept", CurrentVersion),
            UpdateInstallOutcome.RecoveryIncomplete =>
                L.Get("Update_ErrorRecoveryIncomplete"),
            UpdateInstallOutcome.CompletedButJournalPersistFailed =>
                L.Get("Update_ErrorJournalPersistFailed"),
            _ => L.Format("Update_ErrorKept", CurrentVersion),
        };
        SetState(UpdaterUiState.Error);
    }

    private void SetState(UpdaterUiState next)
    {
        State = next;
        CancelCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Heading));
    }

    private void RequestCancel()
    {
        if (!CanCancel)
        {
            return;
        }

        cancelAction?.Invoke();
    }

    private static string FormatMegabytes(long bytes)
    {
        double mb = bytes / (1024.0 * 1024.0);
        return string.Format(CultureInfo.CurrentCulture, "{0:0.0} MB", mb);
    }
}
