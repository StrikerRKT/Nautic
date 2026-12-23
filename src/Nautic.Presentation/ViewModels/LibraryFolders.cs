using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nautic.Core.Library;
using Nautic.Presentation.Localization;

namespace Nautic.Presentation.ViewModels;

public enum FolderPickerMode
{
    View,

    MoveGames,

    MoveFolder,
}

public enum FolderNodeKind
{
    All,

    None,

    Folder,
}

public sealed partial class FolderNode : ObservableObject
{
    public FolderNode(FolderNodeKind kind, string key, string name, int depth, bool hasChildren, bool isExpanded)
    {
        Kind = kind;
        Key = key;
        Name = name;
        Depth = depth;
        HasChildren = hasChildren;
        IsExpanded = isExpanded;
    }

    public FolderNodeKind Kind { get; }

    public string Key { get; }

    public string Name { get; }

    public int Depth { get; }

    public double Indent => Depth * 16;

    public bool HasChildren { get; }

    public bool IsExpanded { get; }

    public bool IsEditable => Kind == FolderNodeKind.Folder;

    public bool IsFolder => Kind == FolderNodeKind.Folder;

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial string EditText { get; set; } = string.Empty;

    public override string ToString() => Name;
}

public sealed partial class LibraryViewModel
{
    private const string NoneKey = "\0none";

    private LibraryOrganization storedOrganization = LibraryOrganization.FromDirectories;

    private LibraryOrganization organization = LibraryOrganization.FromDirectories;
    private bool organizationReadable = true;
    private readonly HashSet<string> expanded = new(StringComparer.Ordinal);

    private string? viewFolder;

    private string? movingFolder;

    public ObservableCollection<FolderNode> FolderNodes { get; } = [];

    public IReadOnlyList<GameItem> SelectedGames { get; set; } = [];

    [ObservableProperty]
    public partial bool IsFolderPickerOpen { get; set; }

    [ObservableProperty]
    public partial FolderPickerMode PickerMode { get; private set; }

    [ObservableProperty]
    public partial string FolderSearch { get; set; } = string.Empty;

    [ObservableProperty]
    public partial FolderNode? HighlightedFolder { get; set; }

    [ObservableProperty]
    public partial bool ShowFolderColumn { get; set; }

    public bool CanOpenFolderPicker => !IsFolderPickerOpen;

    public bool CanOrganize => organizationReadable;

    public bool IsViewPicker => PickerMode == FolderPickerMode.View;

    public Func<string, string, bool>? Confirm { get; set; }

    public bool CanCreateFolderHere => CanOrganize;

    public string CurrentFolderLabel => viewFolder switch
    {
        null => L.Get("Library_AllFolders"),
        NoneKey => L.Get("Library_NoFolder"),
        _ => organization.Find(viewFolder)?.Name ?? L.Get("Library_AllFolders"),
    };

    public bool IsFolderView => viewFolder is not null;

    public string FolderSearchHint => L.Get(PickerMode == FolderPickerMode.View ? "Library_FolderSearch" : "Library_MoveFolder");

    public LibraryOrganization Organization => organization;

    public void LoadOrganization(bool followDirectories = true)
    {
        var read = services.Organization is { } store ? store.Load() : LibraryOrganization.Empty;
        organizationReadable = read is not null;
        storedOrganization = (read ?? LibraryOrganization.Empty).Decide(followDirectories);
        if (!organizationReadable)
        {
            notices.Show("Library_OrganizationUnreadable");
        }

        OnPropertyChanged(nameof(CanOrganize));
        OnPropertyChanged(nameof(CanCreateFolderHere));
        Recompute();
    }

    [RelayCommand]
    private void ResetOrganization()
    {
        if (!CanOrganize || Confirm is not { } confirm || !confirm(L.Get("Library_ResetOrganizationQuestion"), "Library_ResetOrganizationConfirm"))
        {
            return;
        }

        viewFolder = null;
        expanded.Clear();
        OnPropertyChanged(nameof(CurrentFolderLabel));
        OnPropertyChanged(nameof(IsFolderView));
        if (Save(LibraryOrganization.FromDirectories))
        {
            IsFolderPickerOpen = false;
            notices.Show("Library_OrganizationReset");
        }
    }

    [RelayCommand]
    private void OpenFolderPicker()
    {
        PickerMode = FolderPickerMode.View;
        movingFolder = null;
        OpenPicker();
    }

    [RelayCommand]
    private void OpenMoveGames()
    {
        if (!CanOrganize || SelectedGames.Count == 0)
        {
            return;
        }

        PickerMode = FolderPickerMode.MoveGames;
        movingFolder = null;
        OpenPicker();
    }

    [RelayCommand]
    private void NewFolderFromSelection()
    {
        if (!CanOrganize || SelectedGames.Count == 0)
        {
            return;
        }

        PickerMode = FolderPickerMode.MoveGames;
        movingFolder = null;
        OpenPicker();
        CreateFolder(parent: null, moveSelection: true);
    }

    [RelayCommand]
    private void RemoveFromFolder()
    {
        if (!CanOrganize || SelectedGames.Count == 0)
        {
            return;
        }

        int count = SelectedGames.Count;
        if (Save(organization.Assign(SelectedGames.Select(IdentityOf), null)))
        {
            notices.Show("Library_RemovedFromFolder", count);
        }
    }

    [RelayCommand]
    private void OpenMoveFolder(FolderNode? node)
    {
        if (!CanOrganize || node is not { IsEditable: true })
        {
            return;
        }

        PickerMode = FolderPickerMode.MoveFolder;
        movingFolder = node.Key;
        OpenPicker();
    }

    [RelayCommand]
    private void CloseFolderPicker() => IsFolderPickerOpen = false;

    [RelayCommand]
    private void ChooseFolder(FolderNode? node)
    {
        if (node is null || node.IsEditing)
        {
            return;
        }

        string? target = node.Kind switch
        {
            FolderNodeKind.All => null,
            FolderNodeKind.None => NoneKey,
            _ => node.Key,
        };
        switch (PickerMode)
        {
            case FolderPickerMode.View:
                viewFolder = target;
                IsFolderPickerOpen = false;
                OnPropertyChanged(nameof(CurrentFolderLabel));
                OnPropertyChanged(nameof(IsFolderView));
                Recompute();
                break;
            case FolderPickerMode.MoveGames:
                string? folder = target == NoneKey ? null : target;
                int count = SelectedGames.Count;
                if (Save(organization.Assign(SelectedGames.Select(IdentityOf), folder)))
                {
                    IsFolderPickerOpen = false;
                    if (folder is null)
                    {
                        notices.Show("Library_RemovedFromFolder", count);
                    }
                    else
                    {
                        notices.Show("Library_MovedToFolder", count, organization.Find(folder)?.Name);
                    }
                }

                break;
            case FolderPickerMode.MoveFolder when movingFolder is not null:
                var (moved, problem) = organization.MoveFolder(movingFolder, target == NoneKey ? null : target);
                if (Report(problem) && Save(moved))
                {
                    IsFolderPickerOpen = false;
                }

                break;
        }
    }

    [RelayCommand]
    private void ToggleFolder(FolderNode? node)
    {
        if (node is not { HasChildren: true } || FolderSearch.Trim().Length > 0)
        {
            return;
        }

        if (!expanded.Remove(node.Key))
        {
            expanded.Add(node.Key);
        }

        RebuildNodes(node.Key);
    }

    public void ExpandHighlighted(bool open)
    {
        if (HighlightedFolder is not { IsFolder: true } node || FolderSearch.Trim().Length > 0)
        {
            return;
        }

        if (open && node.HasChildren && expanded.Add(node.Key))
        {
            RebuildNodes(node.Key);
        }
        else if (!open && !expanded.Remove(node.Key))
        {
            string? parent = organization.Find(node.Key)?.Parent;
            HighlightedFolder = FolderNodes.FirstOrDefault(n => n.Key == parent && n.IsFolder) ?? node;
        }
        else if (!open)
        {
            RebuildNodes(node.Key);
        }
    }

    public void MoveHighlight(int step)
    {
        if (FolderNodes.Count == 0)
        {
            return;
        }

        int index = HighlightedFolder is null ? (step > 0 ? -1 : FolderNodes.Count) : FolderNodes.IndexOf(HighlightedFolder);
        HighlightedFolder = FolderNodes[Math.Clamp(index + step, 0, FolderNodes.Count - 1)];
    }

    [RelayCommand]
    private void NewFolder(FolderNode? parent)
    {
        if (!CanCreateFolderHere)
        {
            return;
        }

        var inside = parent ?? HighlightedFolder;
        CreateFolder(inside is { Kind: FolderNodeKind.Folder } ? inside.Key : null, moveSelection: false);
    }

    [RelayCommand]
    private void RenameFolder(FolderNode? node)
    {
        if (!CanOrganize || node is not { IsEditable: true })
        {
            return;
        }

        foreach (var other in FolderNodes.Where(n => n.IsEditing))
        {
            other.IsEditing = false;
        }

        node.EditText = node.Name;
        node.IsEditing = true;
        HighlightedFolder = node;
    }

    public void CommitRename(FolderNode node, bool accept)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.IsEditing)
        {
            return;
        }

        node.IsEditing = false;
        if (accept && !string.Equals(node.EditText.Trim(), node.Name, StringComparison.Ordinal))
        {
            var (renamed, problem) = organization.Rename(node.Key, node.EditText);
            if (Report(problem))
            {
                Save(renamed, node.Key);
                return;
            }
        }

        RebuildNodes(node.Key);
    }

    [RelayCommand]
    private void DeleteFolder(FolderNode? node)
    {
        if (!CanOrganize || node is not { IsEditable: true })
        {
            return;
        }

        string? parent = organization.Find(node.Key)?.Parent;
        if (viewFolder == node.Key)
        {
            viewFolder = parent;
            OnPropertyChanged(nameof(CurrentFolderLabel));
            OnPropertyChanged(nameof(IsFolderView));
        }

        if (Save(organization.Delete(node.Key), parent))
        {
            notices.Show("Library_FolderDeleted", node.Name);
        }
    }

    partial void OnFolderSearchChanged(string value) => RebuildNodes(null);

    partial void OnIsFolderPickerOpenChanged(bool value) => OnPropertyChanged(nameof(CanOpenFolderPicker));

    partial void OnPickerModeChanged(FolderPickerMode value)
    {
        OnPropertyChanged(nameof(IsViewPicker));
        OnPropertyChanged(nameof(CanCreateFolderHere));
        OnPropertyChanged(nameof(FolderSearchHint));
    }

    partial void OnShowFolderColumnChanged(bool value) => Recompute();

    private void OpenPicker()
    {
        FolderSearch = string.Empty;
        if (PickerMode == FolderPickerMode.View && viewFolder is { } shown && shown != NoneKey)
        {
            foreach (string key in organization.PathTo(shown).Select(f => f.Id).SkipLast(1))
            {
                expanded.Add(key);
            }
        }

        RebuildNodes(PickerMode == FolderPickerMode.View ? viewFolder : null);
        IsFolderPickerOpen = true;
    }

    private void CreateFolder(string? parent, bool moveSelection)
    {
        var (created, id, problem) = organization.Create(organization.FreeName(L.Get("Library_NewFolder"), parent), parent);
        if (!Report(problem) || id is null)
        {
            return;
        }

        if (moveSelection)
        {
            created = created.Assign(SelectedGames.Select(IdentityOf), id);
        }

        if (parent is not null)
        {
            expanded.Add(parent);
        }

        if (Save(created, id) && FolderNodes.FirstOrDefault(n => n.Key == id) is { } node)
        {
            RenameFolder(node);
        }
    }

    private bool Save(LibraryOrganization changed, string? highlight = null)
    {
        try
        {
            services.Organization?.Save(changed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notices.Show("Library_OrganizationNotSaved", ex.Message);
            return false;
        }

        storedOrganization = changed;
        SeedOrganization();
        RebuildNodes(highlight ?? HighlightedFolder?.Key);
        Recompute();
        return true;
    }

    private bool Report(FolderEditProblem problem)
    {
        if (problem != FolderEditProblem.None)
        {
            notices.Show("Library_Folder" + problem, LibraryOrganization.MaxNameLength);
        }

        return problem == FolderEditProblem.None;
    }

    private void RebuildNodes(string? highlight)
    {
        string search = FolderSearch.Trim();
        List<(string Id, string Name, string? Parent)> all = [.. organization.Folders.Select(f => (f.Id, f.Name, f.Parent))];
        if (PickerMode == FolderPickerMode.MoveFolder && movingFolder is not null)
        {
            all = [.. all.Where(f => !organization.IsWithin(f.Id, movingFolder))];
        }

        var byParent = all.ToLookup(f => f.Parent);
        HashSet<string>? keep = null;
        if (search.Length > 0)
        {
            var byId = all.ToDictionary(f => f.Id, StringComparer.Ordinal);
            keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in all.Where(f => f.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            {
                for (string? id = f.Id; id is not null && byId.TryGetValue(id, out var cur) && keep.Add(id); id = cur.Parent)
                {
                }
            }
        }

        var rows = new List<FolderNode>();
        if (search.Length == 0)
        {
            rows.Add(new FolderNode(FolderNodeKind.All, string.Empty, L.Get(PickerMode == FolderPickerMode.View ? "Library_AllFolders" : "Library_TopLevel"), 0, false, false));
            if (PickerMode == FolderPickerMode.MoveGames)
            {
                rows.Clear();
                rows.Add(new FolderNode(FolderNodeKind.None, string.Empty, L.Get("Library_NoFolder"), 0, false, false));
            }
        }

        void Walk(string? parent, int depth)
        {
            foreach (var f in byParent[parent].OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (keep is not null && !keep.Contains(f.Id))
                {
                    continue;
                }

                bool hasChildren = byParent[f.Id].Any(c => keep is null || keep.Contains(c.Id));
                bool open = keep is not null || expanded.Contains(f.Id);
                rows.Add(new FolderNode(FolderNodeKind.Folder, f.Id, f.Name, depth, hasChildren, open));
                if (open)
                {
                    Walk(f.Id, depth + 1);
                }
            }
        }

        Walk(null, 0);
        if (search.Length == 0 && PickerMode == FolderPickerMode.View)
        {
            rows.Add(new FolderNode(FolderNodeKind.None, string.Empty, L.Get("Library_NoFolder"), 0, false, false));
        }

        FolderNodes.Clear();
        foreach (var row in rows)
        {
            row.IsCurrent = PickerMode == FolderPickerMode.View && row.Kind switch
            {
                FolderNodeKind.All => viewFolder is null,
                FolderNodeKind.None => viewFolder == NoneKey,
                _ => viewFolder == row.Key,
            };
            FolderNodes.Add(row);
        }

        HighlightedFolder = (highlight is null ? null : FolderNodes.FirstOrDefault(n => n.IsFolder && n.Key == highlight))
            ?? FolderNodes.FirstOrDefault(n => n.IsCurrent)
            ?? (search.Length > 0 ? FolderNodes.FirstOrDefault() : null);
    }

    public string? MenuTopFolder(GameItem game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return organization.PathTo(organization.FolderOf(IdentityOf(game), DirectoryOf(game), ListedPaths(allGames))) is [var first, ..] ? first.Name : null;
    }

    private static EntryIdentity IdentityOf(GameItem game) =>
        new(game.FilePath ?? string.Empty, game.HasGameId ? game.GameId : string.Empty, game.Disc, game.Revision);

    internal static IReadOnlyList<string> DirectoryOf(GameItem game) =>
        game.FilePath is { } file ? LibraryOrganization.DirectoryOf(file, game.FolderPath, game.Kind == EntryKind.App) : [];

    private static HashSet<string> ListedPaths(IEnumerable<GameItem> games) =>
        games.Where(g => g.FilePath is not null).Select(g => g.FilePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void SeedOrganization() => organization = storedOrganization.WithDirectories(allGames.Select(DirectoryOf));

    private IEnumerable<GameItem> InViewFolder(IReadOnlyList<GameItem> detected)
    {
        if (viewFolder is null && !ShowFolderColumn)
        {
            return detected;
        }

        var listed = ListedPaths(detected);
        return detected.Select(g => (Game: g, Folder: organization.FolderOf(IdentityOf(g), DirectoryOf(g), listed)))
            .Where(p => viewFolder switch
            {
                null => true,
                NoneKey => p.Folder is null,
                _ => p.Folder is not null && organization.IsWithin(p.Folder, viewFolder),
            })
            .Select(p => ShowFolderColumn ? p.Game with { FolderText = string.Join(" › ", organization.PathTo(p.Folder).Select(f => f.Name)) } : p.Game);
    }

    private void RelinkOrganization()
    {
        if (!organizationReadable || organization.Items.Count == 0)
        {
            return;
        }

        var relinked = organization.Relink([.. allGames.Where(g => g.FilePath is not null).Select(IdentityOf)]);
        if (!ReferenceEquals(relinked, organization))
        {
            Save(relinked);
        }
    }
}
