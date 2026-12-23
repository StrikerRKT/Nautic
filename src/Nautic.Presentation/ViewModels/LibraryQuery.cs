using System.Globalization;

namespace Nautic.Presentation.ViewModels;

public sealed record FilterOption(string? Value, string Label)
{
    public override string ToString() => Label;
}

public enum LibraryColumn
{
    Title,
    GameId,
    Region,
    Format,
}

public static class LibraryQuery
{
    public static IReadOnlyList<GameItem> Apply(
        IEnumerable<GameItem> games,
        string search,
        string? region,
        string? format,
        LibraryColumn column,
        bool descending,
        CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(games);
        ArgumentNullException.ThrowIfNull(culture);
        string text = (search ?? string.Empty).Trim();
        IEnumerable<GameItem> shown = games.Where(g =>
            (text.Length == 0 || Matches(g, text))
            && (region is null || string.Equals(g.Region, region, StringComparison.Ordinal))
            && (format is null || string.Equals(g.Format, format, StringComparison.OrdinalIgnoreCase)));

        var titles = StringComparer.Create(culture, CompareOptions.IgnoreCase);
        IOrderedEnumerable<GameItem> sorted = column switch
        {
            LibraryColumn.GameId => Then(shown.OrderBy(g => !g.HasGameId), g => g.GameId, StringComparer.Ordinal, descending),
            LibraryColumn.Region => Then(shown.OrderBy(g => g.Region.Length == 0), g => g.Region, StringComparer.Ordinal, descending),
            LibraryColumn.Format => Order(shown, g => g.Format, StringComparer.OrdinalIgnoreCase, descending),
            _ => Order(shown, g => g.DisplayTitle, titles, descending),
        };
        if (column != LibraryColumn.Title)
        {
            sorted = sorted.ThenBy(g => g.DisplayTitle, titles);
        }

        return [.. sorted
            .ThenBy(g => g.Title, StringComparer.Ordinal)
            .ThenBy(g => g.GameId, StringComparer.Ordinal)
            .ThenBy(g => g.Disc)
            .ThenBy(g => g.Revision)
            .ThenBy(g => g.FilePath, StringComparer.OrdinalIgnoreCase)];
    }

    public static bool Matches(GameItem game, string search)
    {
        ArgumentNullException.ThrowIfNull(game);
        return game.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
            || (game.CommercialName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false)
            || (game.HasGameId && game.GameId.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    public static (IReadOnlyList<GameItem> Games, int OverCapacity) MarkCapacity(IReadOnlyList<GameItem> scanOrder, int capacity)
    {
        ArgumentNullException.ThrowIfNull(scanOrder);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int taken = 0;
        int over = 0;
        var result = new List<GameItem>(scanOrder.Count);
        foreach (GameItem game in scanOrder)
        {
            bool laterCopy = game.HasGameId && !seen.Add($"{game.GameId.ToUpperInvariant()}|{game.Disc}|{game.Revision}");
            bool exceeds = !laterCopy && taken >= capacity;
            if (exceeds)
            {
                over++;
            }
            else if (!laterCopy)
            {
                taken++;
            }

            result.Add(game.ExceedsCapacity == exceeds ? game : game with { ExceedsCapacity = exceeds });
        }

        return (result, over);
    }

    private static IOrderedEnumerable<GameItem> Then(IOrderedEnumerable<GameItem> games, Func<GameItem, string> key, IComparer<string> comparer, bool descending) =>
        descending ? games.ThenByDescending(key, comparer) : games.ThenBy(key, comparer);

    private static IOrderedEnumerable<GameItem> Order(IEnumerable<GameItem> games, Func<GameItem, string> key, IComparer<string> comparer, bool descending) =>
        descending ? games.OrderByDescending(key, comparer) : games.OrderBy(key, comparer);
}
