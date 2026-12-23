using System.Globalization;
using System.Text;
using Nautic.Core.GameCube;
using Nautic.Core.Text;

namespace Nautic.Core.Library;

public sealed record GameFileSelection(IReadOnlyList<string> Selected, IReadOnlyList<SkippedGame> Skipped);

public sealed record GameLibrary(IReadOnlyList<GameEntry> Entries, IReadOnlyList<SkippedGame> Skipped);

public static class GameLibraryBuilder
{
    public const int MaxGames = 128;

    public static IReadOnlySet<string> DiscExtensions { get; } =
        new HashSet<string>([".rvz", ".iso", ".gcm", ".gcz", ".ciso", ".wia", ".bin"], StringComparer.Ordinal);

    public static IReadOnlySet<string> ProgramExtensions { get; } =
        new HashSet<string>([".dol", ".elf"], StringComparer.Ordinal);

    public static IReadOnlySet<string> SupportedExtensions { get; } =
        new HashSet<string>(DiscExtensions.Concat(ProgramExtensions), StringComparer.Ordinal);

    public static string ExtensionOf(string path) => UnicodeText.Lower(Suffix(FileName(path)));

    public static GameFileSelection SelectFiles(IEnumerable<string> filePaths, int maxGames = MaxGames)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentOutOfRangeException.ThrowIfNegative(maxGames);

        var skipped = new List<SkippedGame>();
        var supported = new List<string>();
        foreach (string path in filePaths)
        {
            if (SupportedExtensions.Contains(ExtensionOf(path)))
            {
                supported.Add(path);
            }
            else
            {
                skipped.Add(new SkippedGame(path, SkipReason.UnsupportedExtension));
            }
        }

        var sorted = supported.OrderBy(PathSortKey, PathPartsComparer.Instance).ToList();
        skipped.AddRange(sorted.Skip(maxGames).Select(p => new SkippedGame(p, SkipReason.ExceedsLimit)));
        return new GameFileSelection(sorted.Take(maxGames).ToList(), skipped);
    }

    public static GameLibrary Build(IEnumerable<GameSource> sources, BannerLanguage preferredLanguage)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var entries = new List<GameEntry>();
        var skipped = new List<SkippedGame>();

        foreach (var source in sources)
        {
            if (source.Header is null)
            {
                skipped.Add(new SkippedGame(source.Path, SkipReason.UnreadableHeader));
                continue;
            }

            if (source.Header.Revision is < 0 or > byte.MaxValue)
            {
                skipped.Add(new SkippedGame(source.Path, SkipReason.InvalidRevision));
                continue;
            }

            entries.Add(CreateEntry(source, source.Header, preferredLanguage));
        }

        var sorted = entries
            .OrderBy(e => UnicodeText.Lower(e.GameName), UnicodeText.CodePointComparer)
            .ToList();
        return new GameLibrary(sorted, skipped);
    }

    public static bool IsValidGameId(string gameId) =>
        gameId.Length == 6 && gameId.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9'));

    private static GameEntry CreateEntry(GameSource source, DiscHeader header, BannerLanguage language)
    {
        bool game = source.Kind == EntryKind.Game;
        string gameId = game ? TakeCodePoints(header.GameId ?? "UNKN00", 6) : string.Empty;
        string internalName = string.IsNullOrEmpty(header.InternalName) ? Stem(FileName(source.Path)) : header.InternalName;
        var banner = source.OpeningBnr is { } bnr ? OpeningBanner.Parse(bnr, language, game && GcText.UsesShiftJis(gameId)) : null;

        var issues = GameIssues.None;
        if (game && !IsValidGameId(gameId))
        {
            issues |= GameIssues.InvalidGameId;
        }

        if (banner is null && source.Kind != EntryKind.Program)
        {
            issues |= GameIssues.NoBanner;
        }

        return new GameEntry(
            GameId: gameId,
            DiscNumber: 0,
            DiscVersion: (byte)header.Revision,
            BannerType: banner?.Type ?? BannerType.Bnr1,
            GameName: banner?.GameName ?? internalName,
            Company: banner?.Company ?? string.Empty,
            FullGameName: banner?.FullGameName ?? internalName,
            FullCompany: banner?.FullCompany ?? string.Empty,
            Description: banner?.Description ?? string.Create(CultureInfo.InvariantCulture, $"{internalName} ({header.Region ?? "GC"})"),
            BannerPixels: banner?.Pixels,
            Path: source.Path,
            Issues: issues,
            ShiftJisText: banner?.ShiftJisText,
            Kind: source.Kind)
        {
            Format = source.Format,
        };
    }

    private static string FileName(string path)
    {
        int separator = path.LastIndexOfAny(['/', '\\']);
        return separator < 0 ? path : path[(separator + 1)..];
    }

    private static string Suffix(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[dot..] : string.Empty;
    }

    private static string Stem(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    private static string TakeCodePoints(string value, int count)
    {
        var builder = new StringBuilder();
        foreach (var rune in value.EnumerateRunes().Take(count))
        {
            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private static string[] PathSortKey(string path) =>
        UnicodeText.Lower(path).Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

    private sealed class PathPartsComparer : IComparer<string[]>
    {
        public static readonly PathPartsComparer Instance = new();

        public int Compare(string[]? x, string[]? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
            {
                int diff = UnicodeText.CompareCodePoints(x[i], y[i]);
                if (diff != 0)
                {
                    return diff;
                }
            }

            return x.Length.CompareTo(y.Length);
        }
    }
}
