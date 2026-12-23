using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nautic.Core.Library;
using Nautic.Core.Storage;
using Nautic.Presentation.Localization;
using Nautic.Presentation.Services;

namespace Nautic.Presentation.ViewModels;

public sealed class GameFolderItem : LocalizedObject
{
    public GameFolderItem(Localizer localizer, string path, PathState state, bool readError = false)
        : base(localizer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        State = state;
        ReadError = readError;
    }

    public string Path { get; }

    public PathState State { get; }

    public bool ReadError { get; }

    public bool IsAvailable => State == PathState.Available;

    public bool HasProblem => !IsAvailable || ReadError;

    public string StatusText => L.Get(State switch
    {
        PathState.DriveUnavailable => "Library_FolderOffline",
        PathState.Missing => "Library_FolderMissing",
        _ => ReadError ? "Library_FolderUnreadable" : "Library_FolderOk",
    });

    public string StatusTip => L.Get(State switch
    {
        PathState.DriveUnavailable => "Library_FolderOfflineTip",
        PathState.Missing => "Library_FolderMissingTip",
        _ => ReadError ? "Library_FolderUnreadableTip" : "Library_FolderOk",
    });

    public string RemoveLabel => L.Format("Library_RemoveFolder", Path);

    public override string ToString() => Path;
}

public sealed record GameItem(
    string Title,
    string GameId,
    string Region,
    string Format,
    string FolderPath,
    bool InSubfolder = false,
    bool IsDuplicate = false,
    string? FilePath = null,
    int Disc = 0,
    int Revision = 0,
    EntryKind Kind = EntryKind.Game)
{
    public string? BannerPath { get; init; }

    public bool ExceedsCapacity { get; init; }

    public string FolderText { get; init; } = string.Empty;

    public bool HasGameId => GameId.Length > 0 && GameId is not ("?" or "—");

    public string GameIdText => HasGameId ? GameId : "—";

    public string RegionText => Region.Length > 0 ? Region : "—";

    public bool IsProgram => Kind != EntryKind.Game;

    public string? CommercialName { get; init; }

    public string DisplayTitle => Disc > 0 ? $"{CommercialName ?? Title} (#{Disc + 1})" : CommercialName ?? Title;

    public override string ToString() => DisplayTitle;
}

public sealed partial class LibraryViewModel : LocalizedObject, IDisposable
{
    public int MenuCapacity => customLogo
        ? Nautic.Core.Firmware.FirmwareContracts.ProductionMenuCapacityWithLogo
        : Nautic.Core.Firmware.FirmwareContracts.ProductionMenuCapacity;

    private bool customLogo;

    public void UseCustomLogo(bool value)
    {
        customLogo = value;
        OnPropertyChanged(nameof(MenuCapacity));
        Recompute();
    }

    private readonly Notices notices;
    private readonly AppServices services;
    private readonly List<GameItem> allGames = [];

    public IReadOnlyList<GameItem> MenuOrder { get; private set; } = [];
    private IGameNames? names;
    private SharedFolders basis = SharedFolders.None;
    private DolphinEnvironment environment = DolphinEnvironment.NotSet;
    private CancellationTokenSource? scan;
    private FolderEdit? pendingEdit;
    private bool showingFolders;
    private bool updatingFilters;
    private bool settingFolders;
    private bool foldersToggled;
    private string statusKey = string.Empty;
    private object?[] statusArgs = [];

    public LibraryViewModel(Localizer localizer, Notices notices, AppServices services)
        : base(localizer)
    {
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(services);
        this.notices = notices;
        this.services = services;
        Folders.CollectionChanged += (_, _) => Recompute();
    }

    public ObservableCollection<GameFolderItem> Folders { get; } = [];

    public ObservableCollection<GameItem> VisibleGames { get; } = [];

    public ObservableCollection<FilterOption> RegionFilters { get; } = [];

    public ObservableCollection<FilterOption> FormatFilters { get; } = [];

    [ObservableProperty]
    public partial FilterOption? SelectedRegionFilter { get; set; }

    [ObservableProperty]
    public partial FilterOption? SelectedFormatFilter { get; set; }

    [ObservableProperty]
    public partial LibraryColumn SortColumn { get; private set; } = LibraryColumn.Title;

    [ObservableProperty]
    public partial bool SortDescending { get; private set; }

    [ObservableProperty]
    public partial bool FoldersExpanded { get; set; }

    public bool IsFiltered => VisibleGames.Count != DetectedCount;

    public string FilteredCountText => L.Format("Library_CountFiltered", VisibleGames.Count, DetectedCount);

    public int OverCapacityCount { get; private set; }

    public string CapacityWarningText => L.Format("Library_NotSent", OverCapacityCount, MenuCapacity);

    public string FoldersSummary => string.Join(Environment.NewLine, new[]
    {
        L.Format("Library_FoldersSummary", Folders.Count),
        Folders.Count(f => f.HasProblem) is var n and > 0 ? L.Format("Library_FoldersProblem", n) : string.Empty,
        ExcludedText,
    }.Where(t => t.Length > 0));

    public bool HasFolderProblem => Folders.Any(f => f.HasProblem) || HasStatus;

    public bool FoldersOk => !HasFolderProblem;

    [ObservableProperty]
    public partial bool IncludeSubfolders { get; set; } = true;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScanText))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScanText))]
    public partial ScanProgress? Progress { get; set; }

    public string ScanText => !IsScanning ? string.Empty
        : Progress is { Total: > 0 } p ? L.Format("Library_Scanning", p.Done, p.Total)
        : L.Get("Library_ScanningStart");

    public bool CanEditFolders => environment.HasProfile;

    public bool HasFolders => Folders.Count > 0;

    public bool HasVisibleGames => VisibleGames.Count > 0;

    public string FoldersEmptyText => L.Get(services is not null && !environment.HasProfile ? "Library_NeedsDolphin"
        : services is not null && !environment.ProfileExists ? "Library_ProfileMissing"
        : "Library_NoFolders");

    public int DetectedCount { get; private set; }

    public int DuplicateCount { get; private set; }

    public int WiiGames { get; private set; }

    public int OtherFiles { get; private set; }

    public string ExcludedText => (WiiGames, OtherFiles) switch
    {
        (0, 0) => string.Empty,
        (> 0, 0) => L.Format("Library_ExcludedWii", WiiGames),
        (0, > 0) => L.Format("Library_ExcludedOther", OtherFiles),
        _ => L.Format("Library_ExcludedBoth", WiiGames, OtherFiles),
    };

    public bool HasExcluded => ExcludedText.Length > 0;

    public bool ExceedsMenuCapacity => MenuGameCount > MenuCapacity;

    public int MenuGameCount { get; private set; }

    public string StatusText => statusKey.Length == 0 ? string.Empty : L.Format(statusKey, statusArgs);

    public bool HasStatus => statusKey.Length > 0;

    public bool CanRetry => pendingEdit is not null;

    private void SetGames(IEnumerable<GameItem> games)
    {
        ArgumentNullException.ThrowIfNull(games);
        allGames.Clear();
        allGames.AddRange(games);
        Recompute();
        RelinkOrganization();
    }

    public void SetEnvironment(DolphinEnvironment value)
    {
        ArgumentNullException.ThrowIfNull(value);
        environment = value;
        pendingEdit = null;
        SetStatus(string.Empty);
        OnPropertyChanged(nameof(CanEditFolders));
        OnPropertyChanged(nameof(FoldersEmptyText));
        Reload();
    }

    public void Reload()
    {
        StopScan();
        if (!environment.HasProfile || !environment.ProfileExists)
        {
            ClearResults();
            return;
        }

        try
        {
            basis = services.Library.ReadFolders(environment.ProfileDirectory!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ClearResults();
            SetStatus("Library_ReadFailed", ex.Message);
            return;
        }

        ShowFolders(basis, null);
        _ = ScanAsync();
    }

    public void ReloadIfFoldersChanged()
    {
        if (!environment.HasProfile || !environment.ProfileExists)
        {
            return;
        }

        SharedFolders current;
        try
        {
            current = services.Library.ReadFolders(environment.ProfileDirectory!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (current.Recursive == basis.Recursive && current.Paths.SequenceEqual(basis.Paths, StringComparer.OrdinalIgnoreCase))
        {
            basis = current;
            return;
        }

        Reload();
    }

    public void Dispose()
    {
        scan?.Cancel();
        scan?.Dispose();
        scan = null;
    }

    [RelayCommand]
    private void AddFolder()
    {
        if (services.Files.OpenFolder(null) is { } path)
        {
            ApplyEdit(new FolderEdit(FolderEditKind.Add, path));
        }
    }

    [RelayCommand]
    private void RemoveFolder(GameFolderItem? folder)
    {
        if (folder is not null)
        {
            ApplyEdit(new FolderEdit(FolderEditKind.Remove, folder.Path));
        }
    }

    [RelayCommand]
    private void Refresh()
    {
        SetStatus(string.Empty);
        pendingEdit = null;
        Reload();
    }

    [RelayCommand]
    private void Retry()
    {
        if (pendingEdit is { } edit)
        {
            ApplyEdit(edit);
        }
    }

    partial void OnIncludeSubfoldersChanged(bool value)
    {
        if (showingFolders)
        {
            return;
        }

        ApplyEdit(new FolderEdit(FolderEditKind.SetRecursive, Recursive: value));
    }

    partial void OnSearchTextChanged(string value) => Recompute();

    partial void OnFoldersExpandedChanged(bool value) => foldersToggled |= !settingFolders;

    partial void OnSelectedRegionFilterChanged(FilterOption? value)
    {
        if (!updatingFilters)
        {
            Recompute();
        }
    }

    partial void OnSelectedFormatFilterChanged(FilterOption? value)
    {
        if (!updatingFilters)
        {
            Recompute();
        }
    }

    [RelayCommand]
    private void SortBy(LibraryColumn column)
    {
        SortDescending = column == SortColumn && !SortDescending;
        SortColumn = column;
        Recompute();
    }

    private void ApplyEdit(FolderEdit edit)
    {
        if (!environment.HasProfile)
        {
            return;
        }

        FolderSaveResult result = services.Library.Edit(environment.ProfileDirectory!, basis, edit);
        pendingEdit = null;
        switch (result.Status)
        {
            case SharedSaveStatus.Saved or SharedSaveStatus.Unchanged:
                basis = result.Current ?? basis;
                SetStatus(string.Empty);
                ShowFolders(basis, null);
                _ = ScanAsync();
                return;
            case SharedSaveStatus.DolphinRunning:
                pendingEdit = edit;
                SetStatus("Library_DolphinRunning");
                break;
            case SharedSaveStatus.ChangedOnDisk:
                basis = result.Current ?? basis;
                pendingEdit = edit;
                SetStatus("Library_ChangedOnDisk");
                _ = ScanAsync();
                break;
            case SharedSaveStatus.ProfileMissing:
                SetStatus("Library_ProfileMissing");
                break;
            case SharedSaveStatus.UnsupportedFormat:
                SetStatus("Library_UnsupportedFormat");
                break;
            default:
                pendingEdit = edit;
                SetStatus("Library_SaveFailed", result.Error ?? string.Empty);
                break;
        }

        ShowFolders(basis, null);
    }

    private async Task ScanAsync()
    {
        scan?.Cancel();
        scan?.Dispose();
        scan = new CancellationTokenSource();
        CancellationToken token = scan.Token;
        Progress = null;
        IsScanning = true;
        try
        {
            var progress = new Progress<ScanProgress>(p =>
            {
                if (!token.IsCancellationRequested)
                {
                    Progress = p;
                }
            });
            LibraryScan result = await services.Library.ScanAsync(basis, environment.ExecutablePath, progress, token).ConfigureAwait(true);
            if (token.IsCancellationRequested)
            {
                return;
            }

            ShowFolders(basis, result.Folders);
            names = result.Names;
            SetGames(result.Games);
            SetCounts(result.WiiGames, result.OtherFiles + result.UnreadableFiles);
            if (result.CacheWarning is not null)
            {
                notices.Show("Notice_CacheNotSaved");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested)
            {
                SetStatus("Library_ScanFailed", ex.Message);
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsScanning = false;
            }
        }
    }

    private void StopScan()
    {
        scan?.Cancel();
        IsScanning = false;
        Progress = null;
    }

    private void ClearResults()
    {
        basis = SharedFolders.None;
        ShowFolders(basis, null);
        SetGames([]);
        SetCounts(0, 0);
    }

    private void ShowFolders(SharedFolders folders, IReadOnlyList<FolderState>? states)
    {
        showingFolders = true;
        try
        {
            Folders.Clear();
            foreach (string path in folders.Paths)
            {
                FolderState? state = states?.FirstOrDefault(s => s.Path == path);
                Folders.Add(state is null
                    ? new GameFolderItem(L, path, QuickState(path))
                    : new GameFolderItem(L, path, state.State, state.ReadError));
            }

            IncludeSubfolders = folders.Recursive;
        }
        finally
        {
            showingFolders = false;
        }

        OnPropertyChanged(nameof(FoldersEmptyText));
    }

    private static PathState QuickState(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) ? PathState.Available : PathAvailability.OfDirectory(path);

    private void SetCounts(int wii, int other)
    {
        WiiGames = wii;
        OtherFiles = other;
        OnPropertyChanged(nameof(ExcludedText));
        OnPropertyChanged(nameof(HasExcluded));
        OnPropertyChanged(nameof(FoldersSummary));
    }

    private void SetStatus(string key, params object?[] args)
    {
        statusKey = key;
        statusArgs = args;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(HasFolderProblem));
        OnPropertyChanged(nameof(FoldersOk));
        if (key.Length > 0)
        {
            settingFolders = true;
            FoldersExpanded = true;
            settingFolders = false;
        }
    }

    protected override void OnLanguageChanged()
    {
        Recompute();
        base.OnLanguageChanged();
    }

    private void Recompute()
    {
        SeedOrganization();
        var available = Folders.Where(f => f.IsAvailable).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string language = L.Culture.TwoLetterISOLanguageName;
        List<GameItem> inScope = [.. allGames
            .Where(g => available.Contains(g.FolderPath) && (IncludeSubfolders || !g.InSubfolder))
            .Select(g => g with { CommercialName = names?.Find(g.GameId, language) })];
        (IReadOnlyList<GameItem> detected, int over) = LibraryQuery.MarkCapacity(inScope, MenuCapacity);
        UpdateFilters(detected);
        var shown = LibraryQuery.Apply(InViewFolder(detected), SearchText, SelectedRegionFilter?.Value, SelectedFormatFilter?.Value, SortColumn, SortDescending, L.Culture);

        VisibleGames.Clear();
        foreach (GameItem game in shown)
        {
            VisibleGames.Add(game);
        }

        DetectedCount = detected.Count;
        OverCapacityCount = over;
        MenuOrder = detected;
        OnPropertyChanged(nameof(MenuOrder));
        DuplicateCount = detected.Count(g => g.IsDuplicate);
        MenuGameCount = detected.Count(g => !g.IsDuplicate)
            + detected.Where(g => g.IsDuplicate).Select(g => $"{g.GameId.ToUpperInvariant()}|{g.Disc}|{g.Revision}").Distinct(StringComparer.Ordinal).Count();
        if (!foldersToggled)
        {
            settingFolders = true;
            FoldersExpanded = HasFolderProblem || Folders.Count == 0;
            settingFolders = false;
        }

        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(HasVisibleGames));
        OnPropertyChanged(nameof(DetectedCount));
        OnPropertyChanged(nameof(DuplicateCount));
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(FilteredCountText));
        OnPropertyChanged(nameof(OverCapacityCount));
        OnPropertyChanged(nameof(CapacityWarningText));
        OnPropertyChanged(nameof(ExceedsMenuCapacity));
        OnPropertyChanged(nameof(FoldersSummary));
        OnPropertyChanged(nameof(HasFolderProblem));
        OnPropertyChanged(nameof(FoldersOk));
    }

    private void UpdateFilters(IReadOnlyList<GameItem> detected)
    {
        updatingFilters = true;
        try
        {
            SelectedRegionFilter = Refill(RegionFilters, "Library_FilterRegionAll", detected.Where(g => g.Region.Length > 0).Select(g => g.Region), SelectedRegionFilter, StringComparer.Ordinal);
            SelectedFormatFilter = Refill(FormatFilters, "Library_FilterFormatAll", detected.Select(g => g.Format), SelectedFormatFilter, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            updatingFilters = false;
        }
    }

    private FilterOption Refill(ObservableCollection<FilterOption> options, string allKey, IEnumerable<string> values, FilterOption? selected, StringComparer comparer)
    {
        var wanted = new List<FilterOption> { new(null, L.Get(allKey)) };
        wanted.AddRange(values.Where(v => v.Length > 0).Distinct(comparer).Order(comparer).Select(v => new FilterOption(v, v)));
        if (!options.SequenceEqual(wanted))
        {
            options.Clear();
            foreach (var option in wanted)
            {
                options.Add(option);
            }
        }

        return options.FirstOrDefault(o => comparer.Equals(o.Value ?? string.Empty, selected?.Value ?? string.Empty)) ?? options[0];
    }
}
