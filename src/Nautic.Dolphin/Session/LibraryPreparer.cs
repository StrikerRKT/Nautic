using Nautic.Core.Settings;
using Nautic.Core.Firmware;
using Nautic.Core.GameCube;
using Nautic.Core.Library;
using Nautic.Core.Session;
using Nautic.Core.Storage;
using Nautic.Dolphin.Configuration;
using Nautic.Dolphin.Installation;
using Nautic.Dolphin.Library;
using Nautic.Dolphin.Processes;
using Nautic.Dolphin.Tools;

namespace Nautic.Dolphin.Session;

public sealed record LibraryPreparerSettings(
    DolphinInstallation Installation,
    string IplPath,
    GameFolderList GameFolders,
    string ContractDirectory,
    string? ConfigIniPath,
    BannerLanguage BannerLanguage,
    BuildPurpose Purpose,
    DataDirectories Data,
    string? IsolatedUserDirectory,
    bool Rebuild = false,
    byte[]? ConfigIni = null)
{
    public LibraryOrganization Folders { get; init; } = LibraryOrganization.FromDirectories;

    public byte[]? CubeLogo { get; init; }

    public string? CommercialNamesLanguage { get; init; }
}

public sealed class LibraryPreparer(LibraryPreparerSettings settings, IProcessRunner runner) : ISessionPreparer
{
    public const string ContractFileName = "contract.json";

    public DolphinCapabilities? Capabilities { get; private set; }

    public GameLibrary? Library { get; private set; }

    private FirmwareContract? preparedContract;
    private int? initialEntry;

    public Action<string>? Log { get; init; }

    public Action<string>? Diagnostic { get; init; }

    public async Task<IReadOnlyList<SessionProblem>> ValidateAsync(CancellationToken cancellationToken)
    {
        var problems = new List<SessionProblem>();
        void Block(string message) => problems.Add(new SessionProblem(message, true));

        if (settings.Installation.CheckForChanges() == InstallationChange.Missing)
        {
            Block($"Dolphin is no longer at '{settings.Installation.Directory}'.");
        }
        else
        {
            var validation = await DolphinValidationCache.For(settings.Data.DolphinValidationCache)
                .GetAsync(settings.Installation, runner, cancellationToken).ConfigureAwait(false);
            Capabilities = validation.Capabilities;
            Log?.Invoke(validation.Describe());
            Diagnostic?.Invoke($"Dolphin {Capabilities.Version?.ToString() ?? "(version unknown)"}: {Capabilities.Compatibility}; DolphinTool header -j {(Capabilities.ToolHeaderJson ? "yes" : "no")}, extract -s {(Capabilities.ToolExtractSingle ? "yes" : "no")}.");
            bool unsupported = Capabilities.Compatibility == DolphinCompatibility.Unsupported;
            problems.AddRange(Capabilities.Problems.Select(p => new SessionProblem(p, unsupported)));
        }

        var ipl = IplLocator.Inspect(settings.IplPath);
        if (!ipl.IsValid)
        {
            Block($"IPL '{settings.IplPath}': {ipl.Problem}.");
        }

        if (settings.GameFolders.Paths.Count == 0)
        {
            Block("No game folders are set in Dolphin (Library).");
        }

        if (settings.ConfigIniPath is { } ini && !File.Exists(ini))
        {
            Block($"config.ini '{ini}' does not exist.");
        }

        try
        {
            var (contract, baseDol) = LoadContract();
            if (!contract.MatchesBaseDol(baseDol))
            {
                Block($"Base DOL does not match contract '{contract.Id}'.");
            }

            if (settings.Purpose == BuildPurpose.Production && !contract.IsProductionEligible)
            {
                Block($"Firmware contract '{contract.Id}' is not allowed for production builds.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FirmwareContractException)
        {
            Block($"Firmware contract: {ex.Message}");
        }

        return problems;
    }

    public async Task<PreparedSession> PrepareAsync(CancellationToken cancellationToken)
    {
        var data = settings.Data;
        data.EnsureCreated();
        var (contract, baseDol) = LoadContract();
        int swept = CacheFiles.SweepTemporaries(data);
        if (swept > 0)
        {
            Diagnostic?.Invoke($"Cache: {swept} leftover temporary file(s) or folder(s) removed.");
        }

        var tool = new DolphinToolClient(settings.Installation, runner);
        var headers = settings.Rebuild ? HeaderCache.Empty(data.HeaderCache) : HeaderCache.Load(data.HeaderCache);
        Diagnostic?.Invoke(settings.Rebuild
            ? $"Rebuild: header and banner caches not used; both are rewritten ({data.Cache})."
            : $"Header cache: {headers.Count} entr{(headers.Count == 1 ? "y" : "ies")} ({data.HeaderCache}); banner cache: {data.BannerCache}.");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var scan = await new GameLibraryScanner(tool, headers)
            .ScanAsync(settings.GameFolders, cancellationToken: cancellationToken).ConfigureAwait(false);
        byte[]? logo = contract.GameBlob.Format >= GameBlobV3.Version ? settings.CubeLogo : null;
        int maxGames = contract.MaxGamesFor(logo is not null);
        var menu = scan.ForMenu(maxGames);

        Diagnostic?.Invoke($"Scan: {scan.Games.Count} game(s) in {clock.ElapsedMilliseconds} ms; header cache now {headers.Count} entr{(headers.Count == 1 ? "y" : "ies")}.");
        clock.Restart();
        var reader = new GameSourceReader(tool, new BannerCache(data.BannerCache) { Refresh = settings.Rebuild }, data.Scratch);
        bool folders = contract.GameBlob.Format >= GameBlobV3.Version;
        var folderOf = FolderSource(settings.Folders, scan.Games);
        if (folders)
        {
            menu = FitWithFolders(menu, contract, logo is not null, folderOf);
        }

        var discs = await reader.ReadAsync(menu.Games.Where(g => g.Kind == EntryKind.Game).Select(g => (g.Path, g.ToHeader())), cancellationToken).ConfigureAwait(false);
        var formats = menu.Games.ToDictionary(g => g.Path, g => MenuFormats.FromName(g.Format), StringComparer.Ordinal);
        var sources = discs.Concat(menu.Games.Where(g => g.Kind != EntryKind.Game).Select(ProgramSource))
            .Select(s => s with { Format = formats.GetValueOrDefault(s.Path) })
            .ToList();
        Diagnostic?.Invoke($"Banners: {menu.Games.Count} game(s) read in {clock.ElapsedMilliseconds} ms.");
        PruneBanners(data, headers, scan, reader);
        var built = GameLibraryBuilder.Build(sources, settings.BannerLanguage);
        if (folders)
        {
            var parts = menu.Games.ToDictionary(g => g.Path, folderOf, StringComparer.Ordinal);
            built = built with { Entries = MenuTree.Arrange(built.Entries, e => parts[e.Path]) };
        }

        Library = built with { Skipped = [.. menu.LeftOut, .. built.Skipped] };
        var report = Report(scan, settings.GameFolders, Library, maxGames);
        if (settings.CubeLogo is not null)
        {
            report.Add(logo is not null
                ? $"Boot logo: custom ({maxGames} games fit with it)."
                : $"Boot logo: original; contract {contract.Id} cannot carry a custom one.");
        }

        report.AddRange(new[] { scan.CacheWarning }.OfType<string>().Concat(reader.CacheWarnings).Select(w => "Warning: " + w));
        if (built.Entries.Count == 0)
        {
            throw new SessionFailureException("No usable GameCube games in the game folders. " + string.Join(" ", report.Take(2)), SessionFailureKind.NoGames);
        }

        byte[]? config = settings.ConfigIniPath is { } ini ? await File.ReadAllBytesAsync(ini, cancellationToken).ConfigureAwait(false) : settings.ConfigIni;
        Diagnostic?.Invoke(config is { Length: > 0 }
            ? $"Menu config.ini: {config.Length} bytes ({(settings.ConfigIniPath is null ? "appearance" : settings.ConfigIniPath)})."
            : "Menu config.ini: none (firmware defaults).");
        byte[] ipl = await File.ReadAllBytesAsync(settings.IplPath, cancellationToken).ConfigureAwait(false);
        var manifest = GameManifest.FromLibrary(built, contract.Id);
        bool remembers = contract.GameBlob.Format >= GameBlobV3.Version;
        initialEntry = remembers ? LastSelection.Load(data.LastSelection)?.FindIn(manifest.Games) : null;
        if (remembers)
        {
            report.Add(initialEntry is { } at ? $"Menu opens on entry {at} (last selection)." : "Menu opens on the first entry (no last selection in this library).");
        }

        var menuEntries = built.Entries;
        if (settings.CommercialNamesLanguage is { } namesLanguage)
        {
            var titles = GameTitleDatabase.For(settings.Installation);
            (menuEntries, int renamed) = MenuNames.Apply(built.Entries, id => (IEnumerable<string?>)[titles.Find(id, namesLanguage), titles.Find(id, "en")]);
            report.Add($"Menu names: commercial for {renamed} of {built.Entries.Count(e => e.Kind == EntryKind.Game)} game(s) (Dolphin's GameTDB lists, '{namesLanguage}' then English); the others keep the disc's name.");
        }

        var dol = PatchedDolBuilder.Build(contract, new PatchInputs(baseDol, config, ipl, menuEntries, logo, initialEntry), settings.Purpose);
        preparedContract = contract;

        await AtomicFile.WriteAllBytesAsync(data.PatchedDol, dol.Bytes, cancellationToken).ConfigureAwait(false);
        await AtomicFile.WriteAllBytesAsync(data.Manifest, System.Text.Encoding.UTF8.GetBytes(manifest.ToJson()), cancellationToken).ConfigureAwait(false);
        Diagnostic?.Invoke($"Patched DOL: {dol.Bytes.Length} bytes, {built.Entries.Count} game(s), contract {contract.Id} ({data.PatchedDol}).");
        return new PreparedSession(data.PatchedDol, manifest, report);
    }

    private void PruneBanners(DataDirectories data, HeaderCache headers, LibraryScanResult scan, GameSourceReader reader)
    {
        if (settings.Rebuild || !headers.LoadedFromFile || scan.CacheWarning is not null || headers.HasChanges)
        {
            Diagnostic?.Invoke("Banner cleanup: skipped (the header index is new, rebuilt or not saved).");
            return;
        }

        int removed = new BannerCache(data.BannerCache).Prune(headers.BannerKeys().Concat(reader.Keys), CacheFiles.BannerMinimumAge);
        Diagnostic?.Invoke($"Banner cleanup: {removed} unused banner file(s) removed.");
    }

    internal static List<string> Report(LibraryScanResult scan, GameFolderList folders, GameLibrary library, int maxGames)
    {
        int Count(SkipReason reason) => library.Skipped.Count(s => s.Reason == reason);
        var lines = new List<string>
        {
            $"Library: {scan.Games.Count} GameCube game(s) in {folders.Paths.Count} folder(s){(folders.Recursive ? " with subfolders" : string.Empty)}; {library.Entries.Count(e => e.Kind != EntryKind.Folder)} sent to the menu (limit {maxGames}){(library.Entries.Any(e => e.Kind == EntryKind.Folder) ? $", in {library.Entries.Count(e => e.Kind == EntryKind.Folder)} menu folder(s)" : string.Empty)}.",
        };
        if (library.Skipped.Count > 0)
        {
            lines.Add($"Left out: {Count(SkipReason.ExceedsLimit)} over the limit, {Count(SkipReason.Duplicate)} duplicate copies, {Count(SkipReason.WiiGame)} Wii, "
                + $"{Count(SkipReason.NotADisc)} not a disc image, {Count(SkipReason.Unreadable)} unreadable, "
                + $"{Count(SkipReason.UnreadableHeader) + Count(SkipReason.InvalidRevision)} invalid header.");
        }

        lines.AddRange(scan.Folders.Where(f => f.State != PathState.Available || f.ReadError)
            .Select(f => $"Folder skipped ({(f.ReadError ? "read error" : f.State.ToString())}): {f.Path}"));
        lines.AddRange(library.Skipped.Select(s => $"Left out ({s.Reason}): {s.Path}"));
        return lines;
    }

    public static Func<LibraryGame, IReadOnlyList<string>> FolderSource(LibraryOrganization organization, IEnumerable<LibraryGame> games)
    {
        ArgumentNullException.ThrowIfNull(organization);
        ArgumentNullException.ThrowIfNull(games);
        var list = games.ToList();
        var seeded = organization.WithDirectories(list.Select(FolderParts));
        var listed = list.Select(g => g.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return g => seeded.FolderNamesOf(new EntryIdentity(g.Path, g.GameId ?? string.Empty, g.DiscNumber, g.Revision), FolderParts(g), listed);
    }

    public static IReadOnlyList<string> FolderParts(LibraryGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return LibraryOrganization.DirectoryOf(game.Path, game.Folder, game.Kind == EntryKind.App);
    }

    private static MenuLibrary FitWithFolders(MenuLibrary menu, FirmwareContract contract, bool customLogo, Func<LibraryGame, IReadOnlyList<string>> folderOf)
    {
        var games = menu.Games.ToList();
        var cut = new List<SkippedGame>();
        bool catalog = contract.GameBlob.Format >= GameBlobV4.Version && contract.Catalog is not null;
        int maxBanners = catalog ? GameBlobV4.MaxBanners(contract.Catalog!) : contract.GameBlob.MaxBanners;
        while (games.Count > 0)
        {
            int folderCount = MenuTree.FolderCount(games.Select(folderOf));
            int banners = games.Count(g => g.Kind == EntryKind.Game || g.BannerPath is not null);
            long bytes = catalog
                ? GameBlobV4.Bytes(games.Count + folderCount, banners, customLogo)
                : GameBlobV3.Bytes(games.Count + folderCount, banners, customLogo);
            if (games.Count + folderCount <= contract.GameBlob.MaxEntries && banners <= maxBanners
                && bytes <= contract.GameBlob.MaxPayloadBytes)
            {
                break;
            }

            cut.Insert(0, new SkippedGame(games[^1].Path, SkipReason.ExceedsLimit));
            games.RemoveAt(games.Count - 1);
        }

        return cut.Count == 0 ? menu : new MenuLibrary(games, [.. menu.LeftOut, .. cut]);
    }

    private static GameSource ProgramSource(LibraryGame program)
    {
        byte[]? banner = null;
        try
        {
            if (program.BannerPath is { } path && new FileInfo(path).Length <= GameLibraryScanner.MaxBannerBytes)
            {
                banner = File.ReadAllBytes(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return new GameSource(program.Path, new DiscHeader(null, program.Title, 0, program.Format), banner, program.Kind);
    }

    private (FirmwareContract Contract, byte[] BaseDol) LoadContract()
    {
        var contract = FirmwareContract.Load(Path.Combine(settings.ContractDirectory, ContractFileName));
        byte[] baseDol = File.ReadAllBytes(Path.Combine(settings.ContractDirectory, contract.BaseDolFile));
        return (contract, baseDol);
    }

    public async Task RememberAsync(ManifestEntry launched, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(launched);
        if (preparedContract is not { GameBlob.Format: >= GameBlobV3.Version } contract)
        {
            return;
        }

        var data = settings.Data;
        try
        {
            bool stored = LastSelection.Of(launched).Save(data.LastSelection);
            bool moved = initialEntry != launched.Index;
            if (moved)
            {
                byte[] dol = await File.ReadAllBytesAsync(data.PatchedDol, cancellationToken).ConfigureAwait(false);
                if (GameBlobV3.SetInitialEntry(dol, contract.GameBlob, launched.Index))
                {
                    await AtomicFile.WriteAllBytesAsync(data.PatchedDol, dol, cancellationToken).ConfigureAwait(false);
                    initialEntry = launched.Index;
                }
            }

            Log?.Invoke($"Last selection: entry {launched.Index}{(stored ? ", saved" : ", unchanged")}{(moved ? "; the menu opens on it" : string.Empty)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log?.Invoke($"Last selection not remembered: {ex.Message}");
        }
    }
}
