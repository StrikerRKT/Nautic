using System.Text.Json;
using System.Text.Json.Serialization;
using Nautic.Core.Storage;

namespace Nautic.Core.Library;

public sealed record VirtualFolder(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("parent")] string? Parent);

public sealed record FolderAssignment(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("folder")] string? Folder,
    [property: JsonPropertyName("gameId")] string GameId,
    [property: JsonPropertyName("disc")] int Disc,
    [property: JsonPropertyName("revision")] int Revision);

public sealed record DirectoryLink(
    [property: JsonPropertyName("directory")] string Directory,
    [property: JsonPropertyName("folder")] string? Folder);

public readonly record struct EntryIdentity(string Path, string GameId, int Disc, int Revision)
{
    public string? DiscKey => GameId.Length == 0 ? null : $"{GameId.ToUpperInvariant()}|{Disc}|{Revision}";
}

public enum FolderEditProblem
{
    None,
    EmptyName,
    NameTooLong,
    InvalidCharacter,
    DuplicateName,
    TooDeep,
    IntoItself,
    UnknownFolder,
}

public sealed record LibraryOrganization
{
    public const int MaxNameLength = 32;

    public const int MaxDepth = MenuTree.MaxDepth;

    public const int FileVersion = 2;

    public static readonly LibraryOrganization Empty = new();

    public static readonly LibraryOrganization FromDirectories = new() { FollowDirectories = true };

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    [JsonPropertyName("version")]
    public int Version { get; init; } = FileVersion;

    [JsonPropertyName("followDirectories")]
    public bool? FollowDirectories { get; init; }

    [JsonPropertyName("folders")]
    public IReadOnlyList<VirtualFolder> Folders { get; init; } = [];

    [JsonPropertyName("items")]
    public IReadOnlyList<FolderAssignment> Items { get; init; } = [];

    [JsonPropertyName("directories")]
    public IReadOnlyList<DirectoryLink> Directories { get; init; } = [];

    public VirtualFolder? Find(string? id) => id is null ? null : Folders.FirstOrDefault(f => f.Id == id);

    public IReadOnlyList<VirtualFolder> PathTo(string? id)
    {
        var path = new List<VirtualFolder>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var f = Find(id); f is not null && seen.Add(f.Id); f = Find(f.Parent))
        {
            path.Insert(0, f);
        }

        return path;
    }

    public bool IsWithin(string? id, string ancestor) => PathTo(id).Any(f => f.Id == ancestor);

    public LibraryOrganization Decide(bool followDirectories) => FollowDirectories is null ? this with { FollowDirectories = followDirectories } : this;

    public static IReadOnlyList<string> DirectoryOf(string path, string gameDirectory, bool isApp)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(gameDirectory);
        string? directory = System.IO.Path.GetDirectoryName(path);
        if (isApp)
        {
            directory = System.IO.Path.GetDirectoryName(directory);
        }

        string relative = directory is null ? string.Empty : System.IO.Path.GetRelativePath(gameDirectory, directory);
        return relative is "." or "" || relative.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(relative)
            ? []
            : relative.Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
    }

    public static string DirectoryKey(IEnumerable<string> parts) => string.Join('/', parts.Take(MaxDepth).Select(p => p.ToLowerInvariant()));

    public LibraryOrganization WithDirectories(IEnumerable<IReadOnlyList<string>> directories)
    {
        ArgumentNullException.ThrowIfNull(directories);
        if (FollowDirectories != true)
        {
            return this;
        }

        var names = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var parts in directories)
        {
            var levels = parts.Take(MaxDepth).ToList();
            for (int depth = 1; depth <= levels.Count; depth++)
            {
                string key = DirectoryKey(levels.Take(depth));
                string name = levels[depth - 1];
                if (!names.TryGetValue(key, out string? known) || string.CompareOrdinal(name, known) < 0)
                {
                    names[key] = name;
                }
            }
        }

        var links = Directories.ToDictionary(l => l.Directory, l => l.Folder, StringComparer.Ordinal);
        var folders = Folders.ToList();
        bool changed = false;
        foreach (var (key, name) in names)
        {
            if (links.ContainsKey(key))
            {
                continue;
            }

            int slash = key.LastIndexOf('/');
            string? parent = slash < 0 ? null : links.GetValueOrDefault(key[..slash]);
            links[key] = Seed(folders, key, name, parent);
            changed = true;
        }

        return changed
            ? this with { Folders = folders, Directories = [.. links.OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => new DirectoryLink(l.Key, l.Value))] }
            : this;
    }

    private static string? Seed(List<VirtualFolder> folders, string key, string name, string? parent)
    {
        if (new LibraryOrganization { Folders = folders }.PathTo(parent).Count >= MaxDepth)
        {
            return parent;
        }

        string text = new string([.. name.Trim().Select(c => c is '/' or '\\' || char.IsControl(c) ? ' ' : c)]).Trim();
        if (text.Length > MaxNameLength)
        {
            text = text[..MaxNameLength].TrimEnd();
        }

        if (text.Length == 0)
        {
            return parent;
        }

        if (folders.FirstOrDefault(f => f.Parent == parent && string.Equals(f.Name, text, StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            return same.Id;
        }

        string id = "dir:" + key;
        if (folders.Any(f => f.Id == id))
        {
            return id;
        }

        folders.Add(new VirtualFolder(id, text, parent));
        return id;
    }

    public string? FolderOf(EntryIdentity entry, IReadOnlyList<string> directory, ISet<string>? listedPaths = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        if (Placed(entry, listedPaths) is { } item)
        {
            return item.Folder;
        }

        if (FollowDirectories != true || directory.Count == 0)
        {
            return null;
        }

        string key = DirectoryKey(directory);
        var link = Directories.FirstOrDefault(l => l.Directory == key);
        return link?.Folder is { } folder && Find(folder) is not null ? folder : null;
    }

    private FolderAssignment? Placed(EntryIdentity entry, ISet<string>? listedPaths)
    {
        bool Valid(FolderAssignment i) => i.Folder is null || Find(i.Folder) is not null;
        var byPath = Items.FirstOrDefault(i => string.Equals(i.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
        if (byPath is not null)
        {
            return Valid(byPath) ? byPath : null;
        }

        if (entry.DiscKey is not { } key)
        {
            return null;
        }

        var matches = Items.Where(i => i.GameId.Length > 0 && $"{i.GameId.ToUpperInvariant()}|{i.Disc}|{i.Revision}" == key).Take(2).ToList();
        return matches.Count == 1 && (listedPaths is null || !listedPaths.Contains(matches[0].Path)) && Valid(matches[0]) ? matches[0] : null;
    }

    public IReadOnlyList<string> FolderNamesOf(EntryIdentity entry, IReadOnlyList<string> directory, ISet<string>? listedPaths = null) =>
        [.. PathTo(FolderOf(entry, directory, listedPaths)).Select(f => f.Name)];

    public FolderEditProblem CheckName(string? name, string? parent, string? self = null)
    {
        string text = (name ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return FolderEditProblem.EmptyName;
        }

        if (text.Length > MaxNameLength)
        {
            return FolderEditProblem.NameTooLong;
        }

        if (text.IndexOfAny(['/', '\\']) >= 0 || text.Any(char.IsControl))
        {
            return FolderEditProblem.InvalidCharacter;
        }

        return Folders.Any(f => f.Parent == parent && f.Id != self && string.Equals(f.Name, text, StringComparison.OrdinalIgnoreCase))
            ? FolderEditProblem.DuplicateName
            : FolderEditProblem.None;
    }

    public (LibraryOrganization Organization, string? Id, FolderEditProblem Problem) Create(string name, string? parent)
    {
        if (parent is not null && Find(parent) is null)
        {
            return (this, null, FolderEditProblem.UnknownFolder);
        }

        if (PathTo(parent).Count >= MaxDepth)
        {
            return (this, null, FolderEditProblem.TooDeep);
        }

        var problem = CheckName(name, parent);
        if (problem != FolderEditProblem.None)
        {
            return (this, null, problem);
        }

        string id = Guid.NewGuid().ToString("N");
        return (this with { Folders = [.. Folders, new VirtualFolder(id, name.Trim(), parent)] }, id, FolderEditProblem.None);
    }

    public string FreeName(string name, string? parent)
    {
        string candidate = name;
        for (int n = 2; CheckName(candidate, parent) == FolderEditProblem.DuplicateName; n++)
        {
            candidate = $"{name} {n}";
        }

        return candidate;
    }

    public (LibraryOrganization Organization, FolderEditProblem Problem) Rename(string id, string name)
    {
        if (Find(id) is not { } folder)
        {
            return (this, FolderEditProblem.UnknownFolder);
        }

        var problem = CheckName(name, folder.Parent, id);
        return problem != FolderEditProblem.None
            ? (this, problem)
            : (this with { Folders = [.. Folders.Select(f => f.Id == id ? f with { Name = name.Trim() } : f)] }, FolderEditProblem.None);
    }

    public (LibraryOrganization Organization, FolderEditProblem Problem) MoveFolder(string id, string? parent)
    {
        if (Find(id) is not { } folder || (parent is not null && Find(parent) is null))
        {
            return (this, FolderEditProblem.UnknownFolder);
        }

        if (parent is not null && IsWithin(parent, id))
        {
            return (this, FolderEditProblem.IntoItself);
        }

        if (PathTo(parent).Count + Height(id) > MaxDepth)
        {
            return (this, FolderEditProblem.TooDeep);
        }

        if (CheckName(folder.Name, parent, id) == FolderEditProblem.DuplicateName)
        {
            return (this, FolderEditProblem.DuplicateName);
        }

        return (this with { Folders = [.. Folders.Select(f => f.Id == id ? f with { Parent = parent } : f)] }, FolderEditProblem.None);
    }

    public LibraryOrganization Delete(string id)
    {
        if (Find(id) is not { } folder)
        {
            return this;
        }

        var result = this with
        {
            Folders = [.. Folders.Where(f => f.Id != id)],
            Items = [.. Items.Select(i => i.Folder == id ? i with { Folder = folder.Parent } : i)],
            Directories = [.. Directories.Select(l => l.Folder == id ? l with { Folder = folder.Parent } : l)],
        };
        foreach (var child in Folders.Where(f => f.Parent == id))
        {
            string name = result.FreeName(child.Name, folder.Parent);
            result = result with { Folders = [.. result.Folders.Select(f => f.Id == child.Id ? f with { Parent = folder.Parent, Name = name } : f)] };
        }

        return result;
    }

    public LibraryOrganization Assign(IEnumerable<EntryIdentity> entries, string? folder)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (folder is not null && Find(folder) is null)
        {
            return this;
        }

        var list = entries.ToList();
        var paths = list.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return this with
        {
            Items = [.. Items.Where(i => !paths.Contains(i.Path)), .. list.Select(e => new FolderAssignment(e.Path, folder, e.GameId, e.Disc, e.Revision))],
        };
    }

    public LibraryOrganization Relink(IReadOnlyCollection<EntryIdentity> listed)
    {
        ArgumentNullException.ThrowIfNull(listed);
        var paths = listed.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var items = Items.Where(i => i.Folder is null || Find(i.Folder) is not null).ToList();
        bool changed = items.Count != Items.Count;
        foreach (var entry in listed)
        {
            if (items.Any(i => string.Equals(i.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) || entry.DiscKey is not { } key)
            {
                continue;
            }

            var matches = items.Where(i => i.GameId.Length > 0 && $"{i.GameId.ToUpperInvariant()}|{i.Disc}|{i.Revision}" == key).Take(2).ToList();
            var candidates = listed.Count(e => e.DiscKey == key && !items.Any(i => string.Equals(i.Path, e.Path, StringComparison.OrdinalIgnoreCase)));
            if (matches.Count == 1 && candidates == 1 && !paths.Contains(matches[0].Path))
            {
                items[items.IndexOf(matches[0])] = matches[0] with { Path = entry.Path };
                changed = true;
            }
        }

        return changed ? this with { Items = items } : this;
    }

    private int Height(string id) => 1 + Folders.Where(f => f.Parent == id).Select(f => Height(f.Id)).DefaultIfEmpty(0).Max();

    public static LibraryOrganization? Load(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                return Empty;
            }

            var read = JsonSerializer.Deserialize<LibraryOrganization>(File.ReadAllText(file));
            if (read is null || read.Version > FileVersion)
            {
                return null;
            }

            return (read.Version < 2 ? read with { FollowDirectories = null, Directories = [], Items = [.. (read.Items ?? []).Where(i => i?.Folder is not null)] } : read).Normalized();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public void Save(string file)
    {
        AtomicFile.WriteAllText(file, JsonSerializer.Serialize(this with { Version = FileVersion }, Indented));
    }

    private LibraryOrganization Normalized()
    {
        var folders = (Folders ?? []).Where(f => f is { Id.Length: > 0, Name.Length: > 0 }).GroupBy(f => f.Id).Select(g => g.First()).ToList();
        var ids = folders.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        folders = [.. folders.Select(f => f.Parent is not null && !ids.Contains(f.Parent) ? f with { Parent = null } : f)];
        var clean = this with { Folders = folders };
        clean = clean with { Folders = [.. clean.Folders.Select(f => f.Parent is not null && clean.IsWithin(f.Parent, f.Id) ? f with { Parent = null } : f)] };
        bool Known(string? folder) => folder is null || ids.Contains(folder);
        return clean with
        {
            Items = [.. (Items ?? []).Where(i => i is { Path.Length: > 0 } && Known(i.Folder)).Select(i => i with { GameId = i.GameId ?? string.Empty })],
            Directories = [.. (Directories ?? []).Where(l => l is { Directory: not null } && Known(l.Folder)).GroupBy(l => l.Directory, StringComparer.Ordinal).Select(g => g.First())],
        };
    }
}
