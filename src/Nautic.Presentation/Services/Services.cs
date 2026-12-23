using Nautic.Core.GameCube;
using Nautic.Core.Input;
using Nautic.Core.Session;
using Nautic.Core.Settings;
using Nautic.Core.Storage;
using Nautic.Core.Updates;
using Nautic.Presentation.ViewModels;

namespace Nautic.Presentation.Services;

public sealed record AppServices(IDolphinService Dolphin, ISettingsService Settings, IGameLibraryService Library, IFileDialogs Files, IControllerInput Controllers, ISessionService Session, ICubeLogoStore? Logos = null)
{
    public ILibraryOrganizationStore? Organization { get; init; }

    public IUpdateService? Updates { get; init; }
}

public interface IUpdateService
{
    bool IsConfigured { get; }

    Task<UpdateCheckResult> CheckForUpdatesAsync(bool forceCheck, CancellationToken cancellationToken);

    void DismissVersion(SemanticVersion version);

    void OpenReleaseNotes(Uri releaseNotesUrl);

    bool StartUpdate(ReleaseInfo release, out UpdateStartFailure failure);
}

public enum UpdateStartFailure
{
    Failed,

    InProgress,

    LocationNotSupported,
}

public interface ILibraryOrganizationStore
{
    Nautic.Core.Library.LibraryOrganization? Load();

    void Save(Nautic.Core.Library.LibraryOrganization organization);
}

public sealed class LibraryOrganizationFile(string path) : ILibraryOrganizationStore
{
    public Nautic.Core.Library.LibraryOrganization? Load() => Nautic.Core.Library.LibraryOrganization.Load(path);

    public void Save(Nautic.Core.Library.LibraryOrganization organization)
    {
        ArgumentNullException.ThrowIfNull(organization);
        organization.Save(path);
    }
}

public interface ISessionService
{
    Task<SessionResult> RunAsync(AppSettings settings, IProgress<SessionStateChange> progress, CancellationToken cancellationToken);

    bool ShowRunning();
}

public interface IControllerInput
{
    IGamepadSource Open();

    IDisposable Every(TimeSpan interval, Action tick);

    TimeSpan Now { get; }

    IReadOnlyList<(ushort VendorId, ushort ProductId)> XInputHidModels => [];
}

public enum DolphinStatus
{
    NotSet,
    Valid,

    NotFound,

    DriveUnavailable,

    NotDolphin,

    DolphinToolMissing,
}

public enum ProfileOrigin
{
    None,
    Portable,
    Registry,
    Documents,
    AppData,
    ExecutableFolder,
    Custom,
    Isolated,
}

public sealed record DolphinEnvironment(
    DolphinStatus Status,
    string? ExecutablePath,
    string? DolphinToolPath,
    string? ProfileDirectory,
    ProfileOrigin ProfileOrigin,
    bool ProfileExists)
{
    public static DolphinEnvironment NotSet { get; } = new(DolphinStatus.NotSet, null, null, null, ProfileOrigin.None, false);

    public bool HasProfile => ProfileDirectory is not null && Status is DolphinStatus.Valid or DolphinStatus.DolphinToolMissing;
}

public enum BiosStatus
{
    NotFound,
    Valid,
    WrongSize,
    Unreadable,

    WrongRegion,
    DriveUnavailable,
}

public sealed record BiosFile(string? Path, BiosStatus Status)
{
    public static BiosFile None { get; } = new(null, BiosStatus.NotFound);

    public bool IsUsable => Status == BiosStatus.Valid;
}

public sealed record DolphinVersionInfo(string? Version, bool Tested, bool Supported);

public interface IDolphinService
{
    DolphinEnvironment Inspect(string? dolphinPath, DolphinProfileMode mode, string? customProfile);

    BiosFile FindBios(DolphinEnvironment environment, GcRegion region);

    BiosFile CheckBios(string path, GcRegion region);

    Task<DolphinVersionInfo> ProbeAsync(string executablePath, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> FindInstallationsAsync(CancellationToken cancellationToken);

    SharedPreferences ReadPreferences(string profileDirectory);

    PreferenceSaveResult SavePreferences(string profileDirectory, SharedPreferences basis, SharedPreferences desired);

    DolphinOpenResult Open(DolphinEnvironment environment);
}

public enum DolphinOpenStatus
{
    Started,

    BroughtForward,

    AlreadyOpen,

    OtherDolphinOpen,

    NotAvailable,

    Failed,
}

public sealed record DolphinOpenResult(DolphinOpenStatus Status, string? Error = null, Task? Exited = null);

public sealed record SharedPreferences(string ProfileDirectory, bool Fullscreen, int GcLanguage, string Token);

public sealed record PreferenceSaveResult(SharedSaveStatus Status, SharedPreferences? Current, string? Error = null);

public sealed class DolphinAlreadyOpenException : InvalidOperationException
{
    public DolphinAlreadyOpenException()
        : base("Close Dolphin before starting Nautic.")
    {
    }

    public DolphinAlreadyOpenException(string message)
        : base(message)
    {
    }

    public DolphinAlreadyOpenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public interface ISettingsService
{
    SettingsLoadResult Load();

    void Save(AppSettings settings);
}

public enum FileKind
{
    DolphinExecutable,
    Bios,

    Image,
}

public interface ICubeLogoStore
{
    (string? Name, Nautic.Core.Firmware.CubeLogoProblem Problem) Import(string imagePath);

    byte[]? Read(string name);

    bool CanRenderText => true;

    CubeLogoRender Render(string text, Nautic.Core.Settings.RgbColor color);

    string Save(byte[] logo);
}

public sealed record CubeLogoRender(byte[]? Pixels, Nautic.Core.Firmware.LogoTextProblem Problem, string Missing = "");

public interface IFileDialogs
{
    string? OpenFile(FileKind kind, string? current);

    string? OpenFolder(string? current);

    Nautic.Core.Settings.RgbColor? ChooseColor(Nautic.Core.Settings.RgbColor initial);
}

public sealed record SharedFolders(IReadOnlyList<string> Paths, bool Recursive, string Token)
{
    public static SharedFolders None { get; } = new([], false, string.Empty);
}

public enum SharedSaveStatus
{
    Saved,
    Unchanged,
    DolphinRunning,
    ChangedOnDisk,
    ProfileMissing,

    UnsupportedFormat,
    Failed,
}

public sealed record FolderSaveResult(SharedSaveStatus Status, SharedFolders? Current, string? Error = null);

public enum FolderEditKind
{
    Add,
    Remove,
    SetRecursive,
}

public sealed record FolderEdit(FolderEditKind Kind, string? Path = null, bool Recursive = false);

public sealed record FolderState(string Path, PathState State, bool ReadError);

public sealed record LibraryScan(
    IReadOnlyList<GameItem> Games,
    IReadOnlyList<FolderState> Folders,
    int WiiGames,
    int OtherFiles,
    int UnreadableFiles,
    string? CacheWarning = null)
{
    public IGameNames? Names { get; init; }
}

public interface IGameNames
{
    string? Find(string gameId, string language);
}

public sealed record ScanProgress(int Done, int Total);

public interface IGameLibraryService
{
    SharedFolders ReadFolders(string profileDirectory);

    FolderSaveResult Edit(string profileDirectory, SharedFolders basis, FolderEdit edit);

    Task<LibraryScan> ScanAsync(SharedFolders folders, string? dolphinExecutable, IProgress<ScanProgress>? progress, CancellationToken cancellationToken);
}
