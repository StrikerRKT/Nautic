using Nautic.Core.Library;

namespace Nautic.Core.Session;

public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public sealed record WindowSnapshot(ScreenRect Outer, ScreenRect Client, ScreenRect Cover, ScreenRect Monitor, bool Maximized, bool Fullscreen, bool Minimized = false)
{
    public RenderWindowPlacement ToPlacement() => Fullscreen || Client.IsEmpty
        ? RenderWindowPlacement.FullscreenPlacement
        : RenderWindowPlacement.Windowed(Client.X, Client.Y, Client.Width, Client.Height);
}

public enum EmulatorRole
{
    Menu,
    Game,
}

public enum EmulatorCloseResult
{
    AlreadyExited,
    Exited,
    NoWindow,
    TimedOut,
}

public interface IEmulatorInstance : IDisposable
{
    EmulatorRole Role { get; }

    int ProcessId { get; }

    bool HasExited { get; }

    Task Exited { get; }

    int? ExitCode { get; }

    string? LoadedGameId { get; }

    bool IsEmulating => LoadedGameId is not null;

    Task<bool> IsIdleAsync() => Task.FromResult(false);

    Task<EmulatorCloseResult> CloseAsync(TimeSpan timeout, CancellationToken cancellationToken);

    void ForceStop(bool userConfirmed);
}

public enum StopQuestion
{
    SlowMenu,

    SlowDolphin,

    Game,
}

public sealed record MenuLaunchRequest(string MenuImagePath, RenderWindowPlacement? Placement);

public sealed record GameLaunchRequest(string GamePath, RenderWindowPlacement? Placement);

public interface IEmulatorHost
{
    IEmulatorInstance StartMenu(MenuLaunchRequest request);

    IEmulatorInstance StartGame(GameLaunchRequest request);
}

public abstract record MenuSignal
{
    private MenuSignal()
    {
    }

    public sealed record Ready(int GameCount) : MenuSignal;

    public sealed record Launch(int Index) : MenuSignal;

    public sealed record Selected(int Index) : MenuSignal;

    public sealed record Info(string Text) : MenuSignal;

    public sealed record ListRejected(string Reason) : MenuSignal;

    public sealed record Invalid(string Reason) : MenuSignal;
}

public interface IMenuLink : IDisposable
{
    IAsyncEnumerable<MenuSignal> ReadAsync(CancellationToken cancellationToken);
}

public interface IMenuChannel
{
    Task<IMenuLink?> ConnectAsync(IEmulatorInstance menu, CancellationToken cancellationToken);
}

public interface IWindowTracker
{
    WindowSnapshot? Capture(int processId);

    bool Apply(int processId, WindowSnapshot snapshot);

    bool Focus(int processId);

    bool FocusUnlessElsewhere(int processId) => Focus(processId);

    bool IsResponding(int processId) => true;

    IDisposable Watch(int processId, Action changed);
}

public interface ITransitionOverlay
{
    bool IsCovering { get; }

    Task CoverAsync(ScreenRect? area, CancellationToken cancellationToken);

    Task RevealAsync(CancellationToken cancellationToken);

    void Guard(int processId);

    void ReleaseGuard();
}

public sealed class NoTransitionOverlay : ITransitionOverlay
{
    public bool IsCovering => false;

    public Task CoverAsync(ScreenRect? area, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RevealAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Guard(int processId)
    {
    }

    public void ReleaseGuard()
    {
    }
}

public interface IInGameResetSource
{
    IDisposable Watch(int processId, Action requested);

    IDisposable WatchExit(int processId, Action requested);
}

public sealed class NoInGameReset : IInGameResetSource
{
    public IDisposable Watch(int processId, Action requested) => NoWatch.Instance;

    public IDisposable WatchExit(int processId, Action requested) => NoWatch.Instance;

    private sealed class NoWatch : IDisposable
    {
        public static readonly NoWatch Instance = new();

        public void Dispose()
        {
        }
    }
}

public sealed record SessionProblem(string Message, bool Blocking);

public sealed record PreparedSession(string MenuImagePath, GameManifest Manifest, IReadOnlyList<string>? Report = null);

public interface ISessionPreparer
{
    Task<IReadOnlyList<SessionProblem>> ValidateAsync(CancellationToken cancellationToken);

    Task<PreparedSession> PrepareAsync(CancellationToken cancellationToken);

    Task RememberAsync(ManifestEntry launched, CancellationToken cancellationToken) => Task.CompletedTask;
}

public enum SessionNoticeKind
{
    ValidationWarning,
    MenuStarted,
    GeckoConnected,
    GeckoDisconnected,
    ReadyTimeout,
    MenuSignal,
    InvalidSelection,
    GameMissing,
    GameStarted,
    GameStartFailed,
    GameWindowTimeout,
    GameLoaded,
    LoadSignalTimeout,
    GameExited,
    MenuForceStopped,

    CloseTimeout,
    MenuClosedByUser,

    LeftRunning,
    GameForceStopped,
    FocusFailed,
    InGameReset,
    InGameResetFailed,

    SessionExitRequested,

    StopChosen,

    LibraryPrepared,
}

public sealed record SessionNotice(SessionNoticeKind Kind, string Message);

public sealed record SessionResult(SessionState FinalState, string? Error, int GamesLaunched)
{
    public SessionFailureKind Failure { get; init; }
}

public enum SessionFailureKind
{
    None,

    Validation,

    NoGames,

    Preparation,

    MenuStart,

    MenuLink,

    Game,

    OtherDolphinOpen,

    DolphinClosed,

    Unexpected,
}
