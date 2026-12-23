using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nautic.Core.Updates;
using Nautic.Presentation.Localization;
using Nautic.Presentation.Services;

namespace Nautic.Presentation.ViewModels;

public sealed partial class AboutDialogViewModel : DialogViewModel, IDisposable
{
    private readonly IUpdateService? updates;
    private readonly Action<ReleaseInfo>? onUpdateAvailable;
    private CancellationTokenSource? checkCts;

    public AboutDialogViewModel(
        Localizer localizer,
        AppInfo info,
        IUpdateService? updates = null,
        Action<ReleaseInfo>? onUpdateAvailable = null)
        : base(localizer, "About_Title")
    {
        ArgumentNullException.ThrowIfNull(info);
        Version = info.Version;
        this.updates = updates;
        this.onUpdateAvailable = onUpdateAvailable;
        OpenLicenses = new RelayCommand(() => info.OpenLicenses?.Invoke(), () => info.OpenLicenses is not null);
        CheckForUpdatesCommand = new AsyncRelayCommand(CheckForUpdatesAsync, () => CanCheckForUpdates);
        CloseRequested += (_, _) => Dispose();
    }

    public void Dispose()
    {
        if (checkCts is { } cts)
        {
            checkCts = null;
            cts.Cancel();
            cts.Dispose();
        }
    }

    public string Version { get; }

    public IRelayCommand OpenLicenses { get; }

    public IAsyncRelayCommand CheckForUpdatesCommand { get; }

    public string VersionText => L.Format("About_Version", Version);

    public bool HasUpdateCheck => updates is not null;

    private bool CanCheckForUpdates => updates is not null && !IsCheckingUpdates;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    public partial bool IsCheckingUpdates { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateStatus))]
    public partial string UpdateStatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsUpdateStatusOk { get; private set; }

    [ObservableProperty]
    public partial bool IsUpdateStatusError { get; private set; }

    public bool HasUpdateStatus => !string.IsNullOrEmpty(UpdateStatusText);

    private async Task CheckForUpdatesAsync()
    {
        if (updates is null)
        {
            return;
        }

        if (!updates.IsConfigured)
        {
            IsUpdateStatusOk = false;
            IsUpdateStatusError = false;
            UpdateStatusText = L.Get("Update_NotConfigured");
            return;
        }

        checkCts?.Cancel();
        checkCts?.Dispose();
        checkCts = new CancellationTokenSource();

        IsCheckingUpdates = true;
        IsUpdateStatusOk = false;
        IsUpdateStatusError = false;
        UpdateStatusText = L.Get("Update_Checking");

        try
        {
            UpdateCheckResult result = await updates.CheckForUpdatesAsync(forceCheck: true, checkCts.Token).ConfigureAwait(true);
            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when result.Release is not null:
                    UpdateStatusText = string.Empty;
                    Close.Execute(null);
                    onUpdateAvailable?.Invoke(result.Release);
                    break;
                case UpdateCheckStatus.UpToDate:
                    IsUpdateStatusOk = true;
                    IsUpdateStatusError = false;
                    UpdateStatusText = L.Get("Update_UpToDate");
                    break;
                case UpdateCheckStatus.NotConfigured:
                    IsUpdateStatusOk = false;
                    IsUpdateStatusError = false;
                    UpdateStatusText = L.Get("Update_NotConfigured");
                    break;
                default:
                    IsUpdateStatusOk = false;
                    IsUpdateStatusError = true;
                    UpdateStatusText = L.Get("Update_CheckFailed");
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            UpdateStatusText = string.Empty;
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }
}

public enum MessageKind
{
    Error,
    Warning,
    Question,
}

public sealed class MessageDialogViewModel : DialogViewModel
{
    private readonly string yesKey;
    private readonly string noKey;

    public MessageDialogViewModel(Localizer localizer, MessageKind kind, string message, string yesKey = "Dialog_Yes", string noKey = "Dialog_No", bool defaultYes = true, bool choice = false)
        : base(localizer, "Message_Title")
    {
        ArgumentException.ThrowIfNullOrEmpty(message);
        Kind = kind;
        Message = message;
        this.yesKey = yesKey;
        this.noKey = noKey;
        DefaultYes = defaultYes;
        IsChoice = choice || kind == MessageKind.Question;
        Yes = new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
        {
            Confirmed = true;
            Close.Execute(null);
        });
    }

    public MessageKind Kind { get; }

    public string Message { get; }

    public bool IsChoice { get; }

    public bool IsError => Kind == MessageKind.Error;

    public bool DefaultYes { get; }

    public string YesText => L.Get(yesKey);

    public string NoText => L.Get(noKey);

    public string KindName => L.Get(Kind switch
    {
        MessageKind.Error => "Message_Error",
        MessageKind.Warning => "Message_Warning",
        _ => "Message_Question",
    });

    public bool Confirmed { get; private set; }

    public CommunityToolkit.Mvvm.Input.IRelayCommand Yes { get; }
}
