using Nautic.Core.Library;
using Nautic.Core.Storage;
using Nautic.Dolphin.Configuration;
using Nautic.Dolphin.Installation;
using Nautic.Dolphin.Library;
using Nautic.Dolphin.Processes;
using Nautic.Dolphin.Tools;
using Nautic.Presentation.Services;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Services;

internal sealed class GameLibraryService(DataDirectories data, IDolphinActivity activity, IProcessRunner runner) : IGameLibraryService
{
    public SharedFolders ReadFolders(string profileDirectory) => ToShared(Store(profileDirectory).Read());

    public FolderSaveResult Edit(string profileDirectory, SharedFolders basis, FolderEdit edit)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(edit);
        var store = Store(profileDirectory);
        var current = new GameFolderList(basis.Paths, basis.Recursive);
        var desired = edit.Kind switch
        {
            FolderEditKind.Add => current.With(edit.Path!),
            FolderEditKind.Remove => current.Without(edit.Path!),
            _ => current with { Recursive = edit.Recursive },
        };
        var result = store.Save(new GameFolderSnapshot(store.IniPath, true, current, basis.Token), desired);
        return new FolderSaveResult(
            result.Status switch
            {
                IniSaveStatus.Saved => SharedSaveStatus.Saved,
                IniSaveStatus.Unchanged => SharedSaveStatus.Unchanged,
                IniSaveStatus.DolphinRunning => SharedSaveStatus.DolphinRunning,
                IniSaveStatus.ChangedOnDisk => SharedSaveStatus.ChangedOnDisk,
                IniSaveStatus.ProfileMissing => SharedSaveStatus.ProfileMissing,
                IniSaveStatus.UnsupportedFormat => SharedSaveStatus.UnsupportedFormat,
                _ => SharedSaveStatus.Failed,
            },
            result.Current is null ? null : ToShared(result.Current),
            result.Error);
    }

    public Task<LibraryScan> ScanAsync(SharedFolders folders, string? dolphinExecutable, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folders);
        BannerImages.Current?.UseDolphin(dolphinExecutable);
        return Task.Run(
            async () =>
            {
                var installation = dolphinExecutable is null ? null : DolphinInstallation.Inspect(dolphinExecutable).Installation;
                var tool = installation is null ? null : new DolphinToolClient(installation, runner);
                var scanner = new GameLibraryScanner(tool, HeaderCache.Load(data.HeaderCache));
                var forward = progress is null ? null : new SynchronousProgress(p => progress.Report(new ScanProgress(p.Done, p.Total)));
                var result = await scanner.ScanAsync(new GameFolderList(folders.Paths, folders.Recursive), forward, cancellationToken).ConfigureAwait(false);
                return new LibraryScan(
                    [.. result.Games.Select(g => new GameItem(g.Title, g.GameId ?? string.Empty, g.Region, g.Format, g.Folder, g.InSubfolder, g.IsDuplicate, g.Path, g.DiscNumber, g.Revision, g.Kind) { BannerPath = g.BannerPath })],
                    [.. result.Folders.Select(f => new FolderState(f.Path, f.State, f.ReadError))],
                    result.Excluded.Count(e => e.Reason == ExcludedReason.WiiGame),
                    result.Excluded.Count(e => e.Reason == ExcludedReason.NotADisc),
                    result.Excluded.Count(e => e.Reason == ExcludedReason.Unreadable),
                    result.CacheWarning)
                {
                    Names = installation is null ? null : new LocalGameNames(GameTitleDatabase.For(installation)),
                };
            },
            cancellationToken);
    }

    private GameFolderStore Store(string profileDirectory) => new(profileDirectory, data.DolphinIniBackups, activity);

    private static SharedFolders ToShared(GameFolderSnapshot snapshot) =>
        new(snapshot.Folders.Paths, snapshot.Folders.Recursive, snapshot.Fingerprint);

    private sealed class LocalGameNames(GameTitleDatabase titles) : IGameNames
    {
        public string? Find(string gameId, string language) => titles.Find(gameId, language);
    }

    private sealed class SynchronousProgress(Action<LibraryScanProgress> report) : IProgress<LibraryScanProgress>
    {
        public void Report(LibraryScanProgress value) => report(value);
    }
}
