using Nautic.Core.GameCube;
using Nautic.Core.Library;
using Nautic.Core.Storage;
using Nautic.Core.Text;
using Nautic.Dolphin.Configuration;
using Nautic.Dolphin.Installation;
using Nautic.Dolphin.Tools;

namespace Nautic.Dolphin.Library;

public sealed record LibraryGame(
    string Path,
    string Folder,
    bool InSubfolder,
    string Format,
    string? GameId,
    string Title,
    string Region,
    int DiscNumber,
    int Revision,
    EntryKind Kind = EntryKind.Game)
{
    public string? BannerPath { get; init; }

    public bool IsDuplicate { get; init; }

    public DiscHeader ToHeader() => new(GameId, Title, Revision, Region);
}

public sealed record MenuLibrary(IReadOnlyList<LibraryGame> Games, IReadOnlyList<SkippedGame> LeftOut);

public enum ExcludedReason
{
    WiiGame,

    NotADisc,

    Unreadable,
}

public sealed record ExcludedFile(string Path, ExcludedReason Reason);

public sealed record LibraryFolderState(string Path, PathState State, bool ReadError);

public sealed record LibraryScanProgress(int Done, int Total);

public sealed record LibraryScanResult(IReadOnlyList<LibraryGame> Games, IReadOnlyList<LibraryFolderState> Folders, IReadOnlyList<ExcludedFile> Excluded)
{
    public string? CacheWarning { get; init; }

    internal static string DuplicateKey(LibraryGame game) =>
        $"{game.GameId?.ToUpperInvariant()}|{game.DiscNumber}|{game.Revision}";

    public MenuLibrary ForMenu(int maxGames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxGames);
        var leftOut = Excluded.Select(e => new SkippedGame(e.Path, e.Reason switch
        {
            ExcludedReason.WiiGame => SkipReason.WiiGame,
            ExcludedReason.NotADisc => SkipReason.NotADisc,
            _ => SkipReason.Unreadable,
        })).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var games = new List<LibraryGame>();
        foreach (var game in Games)
        {
            if (game.GameId is not null && !seen.Add(DuplicateKey(game)))
            {
                leftOut.Add(new SkippedGame(game.Path, SkipReason.Duplicate));
            }
            else if (games.Count >= maxGames)
            {
                leftOut.Add(new SkippedGame(game.Path, SkipReason.ExceedsLimit));
            }
            else
            {
                games.Add(game);
            }
        }

        return new MenuLibrary(games, leftOut);
    }
}

public sealed class GameLibraryScanner(DolphinToolClient? tool, HeaderCache? headers)
{
    public async Task<LibraryScanResult> ScanAsync(GameFolderList folders, IProgress<LibraryScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var states = new List<LibraryFolderState>();
        var owner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in folders.Paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = PathAvailability.OfDirectory(folder);
            bool readError = false;
            if (state == PathState.Available)
            {
                try
                {
                    foreach (string file in EnumerateFiles(folder, folders.Recursive))
                    {
                        owner.TryAdd(System.IO.Path.GetFullPath(file), folder);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    readError = true;
                }
            }

            states.Add(new LibraryFolderState(folder, state, readError));
        }

        var selected = GameLibraryBuilder.SelectFiles(owner.Keys, int.MaxValue).Selected;
        var programs = selected.Where(f => GameLibraryBuilder.ProgramExtensions.Contains(GameLibraryBuilder.ExtensionOf(f))).ToList();
        var files = selected.Except(programs, StringComparer.Ordinal).ToList();
        var probes = new Probe?[files.Count];
        var reasons = new ExcludedReason?[files.Count];
        var pending = new List<int>();
        int done = 0;
        void Done()
        {
            lock (probes)
            {
                progress?.Report(new LibraryScanProgress(++done, files.Count));
            }
        }

        for (int i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (probes[i], reasons[i], bool needsTool) = ProbeFile(files[i]);
            if (needsTool)
            {
                pending.Add(i);
            }
            else
            {
                Done();
            }
        }

        if (tool is not null && pending.Count > 0)
        {
            var answers = new HeaderResult?[files.Count];
            var options = new ParallelOptions { MaxDegreeOfParallelism = DolphinToolClient.MaxParallel, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(pending, options, async (i, token) =>
            {
                answers[i] = await tool.ReadHeaderAsync(files[i], token).ConfigureAwait(false);
                Done();
            }).ConfigureAwait(false);
            foreach (int i in pending)
            {
                (probes[i], reasons[i]) = Apply(files[i], probes[i]!, answers[i]!);
            }
        }

        headers?.RemoveVanished(
            states.Where(s => s.State == PathState.Available && !s.ReadError).Select(s => s.Path),
            folders.Recursive,
            new HashSet<string>(owner.Keys, StringComparer.OrdinalIgnoreCase));

        string? cacheWarning = null;
        try
        {
            headers?.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cacheWarning = $"Header cache not saved ({ex.Message}); the next scan reads these headers again.";
        }

        var games = new List<(LibraryGame Game, int Index)>();
        var excluded = new List<ExcludedFile>();
        var appFolders = new HashSet<string>(
            programs.Where(f => System.IO.Path.GetFileName(f).Equals("default.dol", StringComparison.OrdinalIgnoreCase)
                && !GameFolders.SamePath(System.IO.Path.GetDirectoryName(f) ?? owner[f], owner[f]))
                .Select(f => System.IO.Path.GetDirectoryName(f)!),
            StringComparer.OrdinalIgnoreCase);
        for (int p = 0; p < programs.Count; p++)
        {
            if (appFolders.Contains(System.IO.Path.GetDirectoryName(programs[p]) ?? string.Empty)
                && !System.IO.Path.GetFileName(programs[p]).Equals("default.dol", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var (program, reason) = ProbeProgram(programs[p], owner[programs[p]]);
            if (program is not null)
            {
                games.Add((program, files.Count + p));
            }
            else
            {
                excluded.Add(new ExcludedFile(programs[p], reason!.Value));
            }
        }

        for (int i = 0; i < files.Count; i++)
        {
            if (reasons[i] is { } reason)
            {
                excluded.Add(new ExcludedFile(files[i], reason));
            }
            else
            {
                games.Add((ToGame(files[i], owner[files[i]], probes[i]!), i));
            }
        }

        var ordered = games
            .OrderBy(g => UnicodeText.Lower(g.Game.Title), UnicodeText.CodePointComparer)
            .ThenBy(g => g.Game.GameId, StringComparer.Ordinal)
            .ThenBy(g => g.Game.DiscNumber)
            .ThenBy(g => g.Game.Revision)
            .ThenBy(g => g.Index)
            .Select(g => g.Game)
            .ToList();
        return new LibraryScanResult(MarkDuplicates(ordered), states, excluded) { CacheWarning = cacheWarning };
    }

    public static IEnumerable<string> EnumerateFiles(string folder, bool recursive)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true };
        return new System.IO.Enumeration.FileSystemEnumerable<string>(folder, (ref System.IO.Enumeration.FileSystemEntry e) => e.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => !e.IsDirectory,
            ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0,
        };
    }

    internal static (LibraryGame? Game, ExcludedReason? Reason) ProbeProgram(string file, string folder)
    {
        ExecutableIdentity identity;
        try
        {
            identity = ExecutableProbe.Read(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ExcludedReason.Unreadable);
        }

        if (identity.Kind == ExecutableKind.None)
        {
            return (null, ExcludedReason.NotADisc);
        }

        if (identity.IsWii)
        {
            return (null, ExcludedReason.WiiGame);
        }

        string directory = System.IO.Path.GetDirectoryName(file) ?? folder;
        string name = System.IO.Path.GetFileName(file);
        if (IsExtractedDiscPart(file))
        {
            return (null, ExcludedReason.NotADisc);
        }

        bool inSubfolder = !GameFolders.SamePath(directory, folder);
        bool app = inSubfolder && name.Equals("default.dol", StringComparison.OrdinalIgnoreCase);
        string? banner = app ? System.IO.Path.Combine(directory, "opening.bnr") : null;
        banner = banner is not null && File.Exists(banner) ? banner : null;
        string title = app ? BannerName(banner) ?? System.IO.Path.GetFileName(directory) : System.IO.Path.GetFileNameWithoutExtension(file);
        string format = app ? "APP" : identity.Kind == ExecutableKind.Elf ? "ELF" : "DOL";
        return (new LibraryGame(file, folder, inSubfolder, format, null, title, "—", 0, 0, app ? EntryKind.App : EntryKind.Program) { BannerPath = banner }, null);
    }

    internal static bool IsExtractedDiscPart(string file)
    {
        string? directory = System.IO.Path.GetDirectoryName(file);
        if (directory is null || !System.IO.Path.GetFileName(directory).Equals("sys", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string name = System.IO.Path.GetFileName(file);
        return name.Equals("boot.bin", StringComparison.OrdinalIgnoreCase)
            || name.Equals("bi2.bin", StringComparison.OrdinalIgnoreCase)
            || (name.Equals("main.dol", StringComparison.OrdinalIgnoreCase) && File.Exists(System.IO.Path.Combine(directory, "boot.bin")));
    }

    private static string? BannerName(string? bannerPath)
    {
        try
        {
            return bannerPath is not null && new FileInfo(bannerPath).Length <= MaxBannerBytes
                && OpeningBanner.Parse(File.ReadAllBytes(bannerPath), BannerLanguage.English) is { } info
                && !string.IsNullOrWhiteSpace(info.GameName)
                ? info.GameName.Trim()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal const int MaxBannerBytes = 0x10000;

    private sealed record Probe(DiscIdentity Identity, FileStamp Stamp, DiscHeader? Header);

    private (Probe? Probe, ExcludedReason? Reason, bool NeedsTool) ProbeFile(string file)
    {
        if (IsExtractedDiscPart(file))
        {
            return (null, ExcludedReason.NotADisc, false);
        }

        DiscIdentity identity;
        FileStamp? stamp;
        try
        {
            identity = DiscProbe.Read(file);
            stamp = FileStamp.Of(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ExcludedReason.Unreadable, false);
        }

        if (stamp is null)
        {
            return (null, ExcludedReason.Unreadable, false);
        }

        if (identity.Platform == DiscPlatform.Wii)
        {
            return (null, ExcludedReason.WiiGame, false);
        }

        if (identity.Platform == DiscPlatform.Unknown
            || (identity.Platform == DiscPlatform.Unrecognised && (tool is null || headers?.IsKnownNotADisc(file, stamp.Value, tool.Identity) == true)))
        {
            return (null, ExcludedReason.NotADisc, false);
        }

        var probe = new Probe(identity, stamp.Value, null);
        if (identity.Platform == DiscPlatform.GameCube && identity.Region is not null)
        {
            var header = new DiscHeader(identity.GameId, identity.InternalName, identity.Revision, identity.Region);
            headers?.Set(file, stamp.Value, header);
            return (probe with { Header = header }, null, false);
        }

        if (headers?.TryGet(file, stamp.Value) is { } cached)
        {
            return (probe with { Header = cached }, null, false);
        }

        return (probe, null, tool is not null);
    }

    private (Probe? Probe, ExcludedReason? Reason) Apply(string file, Probe probe, HeaderResult answer)
    {
        if (answer.Header is not null)
        {
            headers?.Set(file, probe.Stamp, answer.Header);
            return (probe with { Header = answer.Header }, null);
        }

        if (probe.Identity.Platform == DiscPlatform.Unrecognised)
        {
            if (answer.NotADisc)
            {
                headers?.SetNotADisc(file, probe.Stamp, tool!.Identity);
                return (null, ExcludedReason.NotADisc);
            }

            return (null, ExcludedReason.Unreadable);
        }

        return headers?.TryGetStale(file) is { } stale && stale.GameId == probe.Identity.GameId
            ? (probe with { Header = stale }, null)
            : (probe, null);
    }

    private static LibraryGame ToGame(string file, string folder, Probe probe)
    {
        var (identity, header) = (probe.Identity, probe.Header);
        string? id = header?.GameId ?? identity.GameId;
        string title = header?.InternalName ?? identity.InternalName ?? System.IO.Path.GetFileNameWithoutExtension(file);
        string relativeFolder = System.IO.Path.GetDirectoryName(file) ?? folder;
        string? region = header?.Region ?? identity.Region;
        return new LibraryGame(
            file,
            folder,
            !GameFolders.SamePath(relativeFolder, folder),
            FormatName(file, identity.Container),
            id,
            title,
            region is null or "Unknown" ? RegionFromGameId(id) : region,
            identity.DiscNumber,
            header?.Revision ?? identity.Revision);
    }

    internal static string FormatName(string file, DiscContainer container) => container switch
    {
        DiscContainer.Ciso => "CISO",
        DiscContainer.Gcz => "GCZ",
        DiscContainer.Wia => "WIA",
        DiscContainer.Rvz => "RVZ",
        _ => System.IO.Path.GetExtension(file).TrimStart('.').ToUpperInvariant(),
    };

    private static List<LibraryGame> MarkDuplicates(List<LibraryGame> games)
    {
        var counts = games.Where(g => g.GameId is not null)
            .GroupBy(LibraryScanResult.DuplicateKey)
            .ToDictionary(g => g.Key, g => g.Count());
        return [.. games.Select(g => g.GameId is not null && counts[LibraryScanResult.DuplicateKey(g)] > 1 ? g with { IsDuplicate = true } : g)];
    }

    internal static string RegionFromGameId(string? id) => id is { Length: >= 4 } ? id[3] switch
    {
        'E' => "NTSC-U",
        'J' => "NTSC-J",
        'K' => "NTSC-K",
        _ => "PAL",
    } : "?";
}
