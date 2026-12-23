using Nautic.Core.GameCube;

namespace Nautic.Core.Library;

public static class MenuNames
{
    public static (IReadOnlyList<GameEntry> Entries, int Replaced) Apply(IReadOnlyList<GameEntry> entries, Func<string, string?> find)
    {
        ArgumentNullException.ThrowIfNull(find);
        return Apply(entries, id => [find(id)]);
    }

    public static (IReadOnlyList<GameEntry> Entries, int Replaced) Apply(IReadOnlyList<GameEntry> entries, Func<string, IEnumerable<string?>> candidates)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(candidates);
        int replaced = 0;
        var result = new List<GameEntry>(entries.Count);
        foreach (var entry in entries)
        {
            var named = entry.Kind == EntryKind.Game && GameLibraryBuilder.IsValidGameId(entry.GameId)
                ? candidates(entry.GameId).Select(c => c?.Trim()).OfType<string>().Where(c => c.Length > 0).Select(c => Rename(entry, c)).FirstOrDefault(r => r is not null)
                : null;
            replaced += named is null ? 0 : 1;
            result.Add(named ?? entry);
        }

        return (result, replaced);
    }

    private static GameEntry? Rename(GameEntry entry, string name)
    {
        if (name.Any(char.IsControl))
        {
            return null;
        }

        if (!GcText.UsesShiftJis(entry.GameId))
        {
            return GcText.FitsCp1252(name) ? entry with { GameName = name, FullGameName = name } : null;
        }

        if (GcText.TryEncodeShiftJis(name) is not { } bytes)
        {
            return null;
        }

        return entry with
        {
            GameName = name,
            FullGameName = name,
            ShiftJisText = entry.ShiftJisText is { } original ? original with { GameName = bytes, FullGameName = bytes } : null,
        };
    }
}
