using Nautic.Core.Text;

namespace Nautic.Core.Library;

public static class MenuTree
{
    public const int MaxDepth = 12;

    public static IReadOnlyList<GameEntry> Arrange(IReadOnlyList<GameEntry> entries, Func<GameEntry, IReadOnlyList<string>> folderOf)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(folderOf);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var entryKeys = new string[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            string key = string.Empty;
            foreach (string part in folderOf(entries[i]).Take(MaxDepth))
            {
                key = key.Length == 0 ? UnicodeText.Lower(part) : key + "/" + UnicodeText.Lower(part);
                names.TryAdd(key, part);
            }

            entryKeys[i] = key;
        }

        var folders = names.Keys.OrderBy(k => k, UnicodeText.CodePointComparer).ToList();
        var index = folders.Select((k, i) => (k, i)).ToDictionary(p => p.k, p => p.i, StringComparer.Ordinal);
        int ParentOf(string key) => key.Length == 0 ? -1 : index[key];
        string ParentKey(string key) => key.LastIndexOf('/') is var slash and >= 0 ? key[..slash] : string.Empty;

        var result = new List<GameEntry>(folders.Count + entries.Count);
        foreach (string key in folders)
        {
            string name = names[key];
            string shown = string.Join('/', key.Split('/').Select((_, d) => names[string.Join('/', key.Split('/').Take(d + 1))]));
            result.Add(new GameEntry(string.Empty, 0, 0, GameCube.BannerType.Bnr1, name, string.Empty, name, string.Empty, shown, null, shown,
                Kind: EntryKind.Folder, Parent: ParentOf(ParentKey(key)))
            {
                Format = MenuFormat.Dir,
            });
        }

        for (int i = 0; i < entries.Count; i++)
        {
            result.Add(entries[i] with { Parent = ParentOf(entryKeys[i]) });
        }

        return result;
    }

    public static int FolderCount(IEnumerable<IReadOnlyList<string>> folderPaths)
    {
        ArgumentNullException.ThrowIfNull(folderPaths);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parts in folderPaths)
        {
            string key = string.Empty;
            foreach (string part in parts.Take(MaxDepth))
            {
                key = key.Length == 0 ? UnicodeText.Lower(part) : key + "/" + UnicodeText.Lower(part);
                keys.Add(key);
            }
        }

        return keys.Count;
    }
}
