namespace Nautic.Core.Session;

public enum SessionState
{
    Idle,

    Validating,

    Preparing,

    StartingMenu,

    WaitingForGecko,

    MenuReady,

    GameSelected,

    Transitioning,

    StartingGame,

    Playing,

    ReturningToMenu,

    Stopping,

    Error,
}

public sealed class InvalidSessionTransitionException(SessionState from, SessionState to)
    : InvalidOperationException($"Invalid session transition {from} -> {to}.")
{
    public SessionState From { get; } = from;

    public SessionState To { get; } = to;
}

public sealed record SessionStateChange(SessionState From, SessionState To, string? Reason);

public sealed class SessionStateMachine
{
    private static readonly Dictionary<SessionState, SessionState[]> Allowed = new()
    {
        [SessionState.Idle] = [SessionState.Validating],
        [SessionState.Validating] = [SessionState.Preparing],
        [SessionState.Preparing] = [SessionState.StartingMenu],
        [SessionState.StartingMenu] = [SessionState.WaitingForGecko],
        [SessionState.WaitingForGecko] = [SessionState.MenuReady],
        [SessionState.MenuReady] = [SessionState.GameSelected, SessionState.WaitingForGecko],
        [SessionState.GameSelected] = [SessionState.Transitioning],
        [SessionState.Transitioning] = [SessionState.StartingGame],
        [SessionState.StartingGame] = [SessionState.Playing, SessionState.ReturningToMenu],
        [SessionState.Playing] = [SessionState.ReturningToMenu],
        [SessionState.ReturningToMenu] = [SessionState.StartingMenu],
        [SessionState.Stopping] = [SessionState.Idle, SessionState.Error],
        [SessionState.Error] = [SessionState.Validating, SessionState.Idle],
    };

    private readonly Lock _lock = new();

    public SessionState State { get; private set; } = SessionState.Idle;

    public event Action<SessionStateChange>? Changed;

    public static bool IsAllowed(SessionState from, SessionState to) =>
        (to == SessionState.Stopping && from is not (SessionState.Idle or SessionState.Stopping or SessionState.Error))
        || (Allowed.TryGetValue(from, out var targets) && targets.Contains(to));

    public void MoveTo(SessionState next, string? reason = null)
    {
        SessionStateChange change;
        lock (_lock)
        {
            if (!IsAllowed(State, next))
            {
                throw new InvalidSessionTransitionException(State, next);
            }

            change = new SessionStateChange(State, next, reason);
            State = next;
        }

        Changed?.Invoke(change);
    }
}
