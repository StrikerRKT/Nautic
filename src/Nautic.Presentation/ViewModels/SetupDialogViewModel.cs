using System.ComponentModel;
using Nautic.Core.Settings;
using Nautic.Presentation.Localization;

namespace Nautic.Presentation.ViewModels;

public enum SetupRowState
{
    Ok,
    Warn,
    Wait,
}

public sealed record SetupRowLine(SetupRowState State, string Title, string Description, string Tail, bool IsFolder = false)
{
    public bool NeedsAttention => State == SetupRowState.Warn;
}

public sealed partial class SetupDialogViewModel : DialogViewModel
{
    private readonly Func<bool> save;
    private readonly string startDolphin;
    private string feedbackKey = string.Empty;

    public SetupDialogViewModel(Localizer localizer, GeneralViewModel general, LibraryViewModel library, Func<bool> save)
        : base(localizer, "Setup_Title")
    {
        ArgumentNullException.ThrowIfNull(general);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(save);
        General = general;
        Library = library;
        this.save = save;
        startDolphin = general.DolphinPath.Trim();
        SaveCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(Save, () => CanSave);
        AddFolderCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(AddFolder);
        General.ReadinessChanged += OnReadinessChanged;
        General.EnvironmentChanged += OnEnvironmentChanged;
        General.PropertyChanged += OnGeneralChanged;
        Library.PropertyChanged += OnLibraryChanged;
        Library.Folders.CollectionChanged += OnFoldersChanged;
        General.SelectAvailableRegion();
    }

    public GeneralViewModel General { get; }

    public LibraryViewModel Library { get; }

    public bool IsDolphinReady => General.IsDolphinValid && General.Environment.ProfileExists;

    public bool CanSave => IsDolphinReady && General.IsBiosValid;

    public bool Completed { get; private set; }

    public string IntroText => L.Get(CanSave ? "Setup_Review" : "Setup_Complete");

    public SetupRowState DolphinState => IsDolphinReady ? SetupRowState.Ok : SetupRowState.Warn;

    public string DolphinDescription => IsDolphinReady
        ? string.Join(" · ", new[] { General.Version?.Version ?? string.Empty, General.ProfileSummary }.Where(t => t.Length > 0))
        : General.IsDolphinValid ? L.Get("Setup_ProfileNotFound")
        : General.Environment.Status == Services.DolphinStatus.DolphinToolMissing ? L.Get("Setup_ToolMissing")
        : General.DolphinPath.Trim().Length == 0 ? L.Get("Setup_DolphinNotFound")
        : General.DolphinProblem;

    public string DolphinTail => L.Get(
        IsDolphinReady ? (string.Equals(General.DolphinPath.Trim(), startDolphin, StringComparison.OrdinalIgnoreCase) && startDolphin.Length > 0 ? "Setup_DolphinDetected" : "Setup_DolphinVerified")
        : General.IsDolphinValid ? "Setup_Resolve"
        : "Setup_Browse");

    public bool NeedsExecutable => !General.IsDolphinValid;

    public bool NeedsProfile => General.IsDolphinValid && !General.Environment.ProfileExists;

    public string DolphinHint => L.Get(
        NeedsProfile ? "Setup_ProfileHint"
        : General.Environment.Status == Services.DolphinStatus.DolphinToolMissing ? "Setup_ToolHint"
        : "Setup_DolphinHint");

    public SetupRowState BiosState => !IsDolphinReady ? SetupRowState.Wait : General.IsBiosValid ? SetupRowState.Ok : SetupRowState.Warn;

    public string BiosDescription => BiosState switch
    {
        SetupRowState.Wait => L.Get("Setup_WaitDolphin"),
        SetupRowState.Ok => $"{General.SelectedRegion.Label} · {Path.GetFileName(General.IplPath)}",
        _ => General.SelectedRegion.EffectivePath is null ? L.Get("Setup_BiosNotFound") : General.BiosToolTip,
    };

    public string BiosTail => L.Get(BiosState switch
    {
        SetupRowState.Wait => "Setup_Pending",
        SetupRowState.Ok => General.SelectedRegion.IsManual ? "Setup_BiosVerified" : "Setup_BiosDetected",
        _ => "Setup_Browse",
    });

    public string AvailableRegions => string.Join(" · ", General.Regions.Where(r => r.IsAvailable).Select(r => r.Label));

    public string GamesDescription => !IsDolphinReady ? L.Get("Setup_WaitDolphin")
        : Library.Folders.Count == 0 ? L.Get("Setup_NoFolders")
        : L.Format(Library.Folders.Count == 1 ? "Setup_FolderOne" : "Setup_FolderMany", Library.Folders.Count);

    public string GamesTail => !IsDolphinReady ? "—"
        : Library.IsScanning ? "…"
        : L.Format(Library.DetectedCount == 1 ? "Setup_GameOne" : "Setup_GameMany", Library.DetectedCount);

    public string FolderFeedback => Library.HasStatus ? Library.StatusText : feedbackKey.Length == 0 ? string.Empty : L.Get(feedbackKey);

    public bool HasFolderFeedback => FolderFeedback.Length > 0;

    public string FolderHint => L.Get(IsDolphinReady ? "Setup_FolderHint" : "Setup_WaitDolphinLine");

    public SetupRowLine DolphinLine => new(DolphinState, "Dolphin", DolphinDescription, DolphinTail);

    public SetupRowLine BiosLine => new(BiosState, "BIOS / IPL", BiosDescription, BiosTail);

    public SetupRowLine GamesLine => new(SetupRowState.Ok, L.Get("Setup_Games"), GamesDescription, GamesTail, IsFolder: true);

    public string StatusText => L.Get(
        !General.IsDolphinValid ? (General.Environment.Status == Services.DolphinStatus.DolphinToolMissing ? "Setup_ToolMissing" : "Setup_NeedsDolphin")
        : NeedsProfile ? "Setup_NeedsProfile"
        : !General.IsBiosValid ? "Setup_NeedsBios"
        : "Setup_Ready");

    public CommunityToolkit.Mvvm.Input.IRelayCommand SaveCommand { get; }

    public CommunityToolkit.Mvvm.Input.IRelayCommand AddFolderCommand { get; }

    public void Detach()
    {
        General.ReadinessChanged -= OnReadinessChanged;
        General.EnvironmentChanged -= OnEnvironmentChanged;
        General.PropertyChanged -= OnGeneralChanged;
        Library.PropertyChanged -= OnLibraryChanged;
        Library.Folders.CollectionChanged -= OnFoldersChanged;
    }

    private void Save()
    {
        if (CanSave && save())
        {
            Completed = true;
            Close.Execute(null);
        }
    }

    private void AddFolder()
    {
        int before = Library.Folders.Count;
        feedbackKey = string.Empty;
        Library.AddFolderCommand.Execute(null);
        if (Library.Folders.Count > before)
        {
            feedbackKey = "Setup_FolderAdded";
        }

        OnPropertyChanged(nameof(FolderFeedback));
        OnPropertyChanged(nameof(HasFolderFeedback));
    }

    private void Refresh()
    {
        foreach (string name in new[]
        {
            nameof(IsDolphinReady), nameof(CanSave), nameof(IntroText), nameof(DolphinState), nameof(DolphinDescription), nameof(DolphinTail),
            nameof(NeedsExecutable), nameof(NeedsProfile), nameof(DolphinHint), nameof(BiosState),
            nameof(BiosDescription), nameof(BiosTail), nameof(AvailableRegions), nameof(GamesDescription), nameof(GamesTail), nameof(StatusText),
            nameof(FolderHint), nameof(DolphinLine), nameof(BiosLine), nameof(GamesLine),
        })
        {
            OnPropertyChanged(name);
        }

        SaveCommand.NotifyCanExecuteChanged();
    }

    private void OnReadinessChanged(object? sender, EventArgs e) => Refresh();

    private void OnEnvironmentChanged(object? sender, EventArgs e)
    {
        General.SelectAvailableRegion();
        Refresh();
    }

    private void OnGeneralChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void OnLibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LibraryViewModel.IsScanning) or nameof(LibraryViewModel.DetectedCount) or nameof(LibraryViewModel.StatusText) or nameof(LibraryViewModel.HasStatus) or "")
        {
            OnPropertyChanged(nameof(GamesTail));
            OnPropertyChanged(nameof(GamesLine));
            OnPropertyChanged(nameof(FolderFeedback));
            OnPropertyChanged(nameof(HasFolderFeedback));
        }
    }

    private void OnFoldersChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(GamesDescription));
        OnPropertyChanged(nameof(GamesTail));
        OnPropertyChanged(nameof(GamesLine));
    }
}
