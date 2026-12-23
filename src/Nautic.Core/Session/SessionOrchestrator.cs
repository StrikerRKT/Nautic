using System.Diagnostics;
using Nautic.Core.Library;

namespace Nautic.Core.Session;

public sealed record SessionOptions
{
    public bool ReturnToMenu { get; init; } = true;

    public TimeSpan MenuReconnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan LinkDropGrace { get; init; } = TimeSpan.FromSeconds(3);

    public TimeSpan MenuReadyTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan MenuEarliestClose { get; init; } = TimeSpan.FromSeconds(3);

    public TimeSpan CloseTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan GameWindowTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan GameLoadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan RevealSettleDelay { get; init; } = TimeSpan.FromMilliseconds(600);

    public TimeSpan GameCloseTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan FocusSettleDelay { get; init; } = TimeSpan.FromMilliseconds(300);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    public TimeSpan GeometrySettle { get; init; } = TimeSpan.FromSeconds(1.2);

    public TimeSpan TrackInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    public Func<string, bool> FileExists { get; init; } = File.Exists;

    public Func<StopQuestion, bool, CancellationToken, Task<bool>>? AskStop { get; init; }
}

public sealed class SessionOrchestrator(
    ISessionPreparer preparer,
    IEmulatorHost host,
    IMenuChannel channel,
    IWindowTracker windows,
    ITransitionOverlay overlay,
    SessionOptions options,
    IInGameResetSource? inGameReset = null)
{
    private readonly IInGameResetSource _inGameReset = inGameReset ?? new NoInGameReset();
    private readonly List<IEmulatorInstance> _instances = [];
    private readonly Lock _instancesLock = new();
    private int _running;

    private ManifestEntry? _browsed;

    private readonly Stopwatch _menuAge = new();
    private bool _menuReady;
    private bool _menuLate;

    private CancellationTokenSource? _stop;
    private Task _stopping = Task.CompletedTask;

    private (CancellationTokenSource Over, Task Task)? _question;
    private StopRequests? _requests;

    private sealed record StopRequests(Func<Task<bool>> Apply, SemaphoreSlim Signal);

    public SessionStateMachine Machine { get; } = new();

    public SessionState State => Machine.State;

    public WindowSnapshot? LastSnapshot { get; private set; }

    public event Action<SessionNotice>? Notice;

    public async Task<bool> AskAgainAsync()
    {
        if (Volatile.Read(ref _requests) is not { } requests || !await requests.Apply().ConfigureAwait(false))
        {
            return false;
        }

        SafeRelease(requests.Signal);
        return true;
    }

    public async Task<SessionResult> RunAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            throw new InvalidOperationException("The session is already running.");
        }

        string? error = null;
        var failure = SessionFailureKind.None;
        int launched = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Volatile.Write(ref _stop, stop);
        try
        {
            Machine.MoveTo(SessionState.Validating);
            await ValidateAsync(stop.Token).ConfigureAwait(false);

            Machine.MoveTo(SessionState.Preparing);
            var prepared = await preparer.PrepareAsync(stop.Token).ConfigureAwait(false);
            foreach (string line in prepared.Report ?? [])
            {
                Raise(SessionNoticeKind.LibraryPrepared, line);
            }

            Machine.MoveTo(SessionState.StartingMenu);
            while (true)
            {
                var entry = await RunMenuAsync(prepared, stop.Token).ConfigureAwait(false);
                if (entry is null)
                {
                    break;
                }

                launched++;
                await RunGameAsync(entry, stop.Token).ConfigureAwait(false);
                await preparer.RememberAsync(entry, stop.Token).ConfigureAwait(false);
                if (!options.ReturnToMenu)
                {
                    break;
                }

                Machine.MoveTo(SessionState.StartingMenu);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            error = ex is SessionFailureException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            failure = ex is SessionFailureException { Kind: not SessionFailureKind.None and var kind } ? kind : FailureIn(Machine.State);
        }

        try
        {
            if (Machine.State is not (SessionState.Idle or SessionState.Error or SessionState.Stopping))
            {
                Machine.MoveTo(SessionState.Stopping, error);
            }

            await ReleaseAsync(stop.Token).ConfigureAwait(false);

            if (_browsed is { } browsedEntry)
            {
                _browsed = null;
                await preparer.RememberAsync(browsedEntry, CancellationToken.None).ConfigureAwait(false);
            }

            Machine.MoveTo(error is null ? SessionState.Idle : SessionState.Error, error);
            return new SessionResult(Machine.State, error, launched) { Failure = error is null ? SessionFailureKind.None : failure };
        }
        finally
        {
            Volatile.Write(ref _stop, null);
            await _stopping.ConfigureAwait(false);
            Volatile.Write(ref _running, 0);
        }
    }

    private void StopSession(SessionNoticeKind kind, string message)
    {
        if (Volatile.Read(ref _stop) is not { IsCancellationRequested: false } stop)
        {
            return;
        }

        Raise(kind, message);
        try
        {
            _stopping = stop.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task ValidateAsync(CancellationToken cancellationToken)
    {
        var problems = await preparer.ValidateAsync(cancellationToken).ConfigureAwait(false);
        foreach (var problem in problems.Where(p => !p.Blocking))
        {
            Raise(SessionNoticeKind.ValidationWarning, problem.Message);
        }

        var blocking = problems.Where(p => p.Blocking).Select(p => p.Message).ToList();
        if (blocking.Count > 0)
        {
            throw new SessionFailureException(string.Join(" ", blocking), SessionFailureKind.Validation);
        }
    }

    private async Task<ManifestEntry?> RunMenuAsync(PreparedSession prepared, CancellationToken cancellationToken)
    {
        _browsed = null;
        _menuReady = false;
        _menuLate = false;
        var menu = Track(host.StartMenu(new MenuLaunchRequest(prepared.MenuImagePath, LastSnapshot?.ToPlacement())));
        _menuAge.Restart();
        Raise(SessionNoticeKind.MenuStarted, $"Menu process {menu.ProcessId} started.");
        Machine.MoveTo(SessionState.WaitingForGecko);

        using var exitWatch = WatchExit(menu);
        await AskAsync(over => AskAboutSlowMenuAsync(menu, over)).ConfigureAwait(false);

        bool heard = true;
        Task AskOnRequestAsync() => AskAsync(over => AskToStopAsync(StopQuestion.SlowDolphin, askNow: false, async () => !Volatile.Read(ref heard) || !Responds(menu) || await IsIdleInFrontAsync(menu).ConfigureAwait(false), over));
        async Task BecomeReadyOnceAsync()
        {
            if (!_menuReady)
            {
                await AskAsync(null).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                await BecomeReadyAsync(menu, _menuLate, cancellationToken).ConfigureAwait(false);
                await AskOnRequestAsync().ConfigureAwait(false);
            }
        }

        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        IMenuLink? link = null;
        IAsyncEnumerator<MenuSignal>? reader = null;
        Task<bool>? next = null;
        try
        {
            link = await ConnectAsync(menu, cancellationToken).ConfigureAwait(false);
            if (link is null)
            {
                return MenuEnded(menu);
            }

            reader = link.ReadAsync(readCts.Token).GetAsyncEnumerator(readCts.Token);
            next = reader.MoveNextAsync().AsTask();
            while (true)
            {
                var done = await Task.WhenAny(menu.Exited, next).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (done != next)
                {
                    return MenuEnded(menu);
                }

                if (!await next.ConfigureAwait(false))
                {
                    await DisposeReaderAsync(reader, null).ConfigureAwait(false);
                    link.Dispose();
                    await Task.WhenAny(menu.Exited, Task.Delay(options.LinkDropGrace, cancellationToken)).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (menu.HasExited)
                    {
                        return MenuEnded(menu);
                    }

                    Raise(SessionNoticeKind.GeckoDisconnected, "Menu link dropped while the menu is running; reconnecting.");
                    if (_menuReady)
                    {
                        Machine.MoveTo(SessionState.WaitingForGecko, "reconnecting");
                        await AskAsync(over => AskAboutLostMenuAsync(over)).ConfigureAwait(false);
                    }

                    link = await ConnectAsync(menu, cancellationToken).ConfigureAwait(false);
                    if (link is null)
                    {
                        return MenuEnded(menu);
                    }

                    if (_menuReady)
                    {
                        Volatile.Write(ref heard, false);
                        Machine.MoveTo(SessionState.MenuReady, "reconnected");
                        await AskOnRequestAsync().ConfigureAwait(false);
                    }

                    reader = link.ReadAsync(readCts.Token).GetAsyncEnumerator(readCts.Token);
                    next = reader.MoveNextAsync().AsTask();
                    continue;
                }

                var signal = reader.Current;
                Volatile.Write(ref heard, true);
                next = reader.MoveNextAsync().AsTask();
                switch (signal)
                {
                    case MenuSignal.Ready r:
                        Raise(SessionNoticeKind.MenuSignal, $"READY:{r.GameCount}");
                        await BecomeReadyOnceAsync().ConfigureAwait(false);
                        if (r.GameCount != prepared.Manifest.GameCount)
                        {
                            Raise(SessionNoticeKind.MenuSignal, $"Menu loaded {r.GameCount} games, manifest has {prepared.Manifest.GameCount}.");
                        }

                        break;

                    case MenuSignal.Launch l:
                        await BecomeReadyOnceAsync().ConfigureAwait(false);
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = Resolve(prepared.Manifest, l.Index);
                        if (entry is not null)
                        {
                            exitWatch.Dispose();
                            await AskAsync(null).ConfigureAwait(false);
                            _browsed = entry;
                            Machine.MoveTo(SessionState.GameSelected, $"[{entry.Index}] {entry.GameName}");
                            await RunTransitionAsync(menu, cancellationToken).ConfigureAwait(false);
                            _browsed = null;
                            return entry;
                        }

                        break;

                    case MenuSignal.Selected s:
                        if (prepared.Manifest.TryGetEntry(s.Index, out var browsed) && browsed.Kind != EntryKind.Folder)
                        {
                            _browsed = browsed;
                        }

                        break;

                    case MenuSignal.Info i:
                        Raise(SessionNoticeKind.MenuSignal, i.Text);
                        break;

                    case MenuSignal.Invalid v:
                        Raise(SessionNoticeKind.MenuSignal, "Ignored frame: " + v.Reason);
                        break;

                    case MenuSignal.ListRejected x:
                        throw new SessionFailureException(
                            $"The menu refused the game list ({x.Reason}). The patched DOL does not match the firmware contract.",
                            SessionFailureKind.Preparation);
                }
            }
        }
        finally
        {
            await AskAsync(null).ConfigureAwait(false);

            await readCts.CancelAsync().ConfigureAwait(false);
            if (reader is not null)
            {
                await DisposeReaderAsync(reader, next).ConfigureAwait(false);
            }

            link?.Dispose();
        }
    }

    private IDisposable WatchExit(IEmulatorInstance instance) => _inGameReset.WatchExit(
        instance.ProcessId, () => StopSession(SessionNoticeKind.SessionExitRequested, "Exit combination held; ending the session."));

    private async Task AskAsync(Func<CancellationToken, Task>? next)
    {
        if (_question is { } previous)
        {
            _question = null;
            await previous.Over.CancelAsync().ConfigureAwait(false);
            try
            {
                await previous.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (previous.Over.IsCancellationRequested)
            {
            }

            previous.Over.Dispose();
        }

        if (next is not null)
        {
            var over = new CancellationTokenSource();
            _question = (over, next(over.Token));
        }
    }

    private async Task AskAboutSlowMenuAsync(IEmulatorInstance menu, CancellationToken over)
    {
        await Task.Delay(options.MenuReadyTimeout, over).ConfigureAwait(false);
        _menuLate = true;
        Raise(SessionNoticeKind.ReadyTimeout, $"No READY from the menu within {options.MenuReadyTimeout.TotalSeconds:0} s; the user is asked and the session keeps waiting.");
        if (overlay.IsCovering)
        {
            ApplyLastGeometry(menu);
            await overlay.RevealAsync(over).ConfigureAwait(false);
        }

        await AskToStopAsync(StopQuestion.SlowMenu, askNow: true, () => Task.FromResult(true), over).ConfigureAwait(false);
    }

    private async Task AskAboutLostMenuAsync(CancellationToken over)
    {
        await Task.Delay(options.MenuReconnectTimeout, over).ConfigureAwait(false);
        await AskToStopAsync(StopQuestion.SlowDolphin, askNow: true, () => Task.FromResult(true), over).ConfigureAwait(false);
    }

    private async Task AskToStopAsync(StopQuestion question, bool askNow, Func<Task<bool>> apply, CancellationToken over)
    {
        using var signal = new SemaphoreSlim(0);
        Volatile.Write(ref _requests, new StopRequests(apply, signal));
        try
        {
            bool wantedByUser = !askNow;
            if (wantedByUser)
            {
                await signal.WaitAsync(over).ConfigureAwait(false);
            }

            while (options.AskStop is not { } ask || !await ask(question, wantedByUser, over).ConfigureAwait(false))
            {
                while (signal.Wait(0, over))
                {
                }

                await signal.WaitAsync(over).ConfigureAwait(false);
                wantedByUser = true;
            }

            StopSession(SessionNoticeKind.StopChosen, "The user chose to stop the session.");
        }
        finally
        {
            Volatile.Write(ref _requests, null);
        }
    }

    private bool Responds(IEmulatorInstance instance) =>
        windows.Capture(instance.ProcessId) is not null && windows.IsResponding(instance.ProcessId);

    private async Task<bool> IsIdleInFrontAsync(IEmulatorInstance instance)
    {
        windows.Focus(instance.ProcessId);
        await Task.Delay(options.FocusSettleDelay).ConfigureAwait(false);
        return !instance.HasExited && await instance.IsIdleAsync().ConfigureAwait(false);
    }

    private async Task<IMenuLink?> ConnectAsync(IEmulatorInstance menu, CancellationToken cancellationToken)
    {
        var link = await channel.ConnectAsync(menu, cancellationToken).ConfigureAwait(false);
        if (link is not null)
        {
            Raise(SessionNoticeKind.GeckoConnected, "Menu link connected.");
        }

        return link;
    }

    private ManifestEntry? MenuEnded(IEmulatorInstance menu)
    {
        int? exitCode = menu.ExitCode;
        Untrack(menu);

        if (exitCode is int code and not 0)
        {
            throw new SessionFailureException($"Dolphin closed unexpectedly while the menu was shown (exit code 0x{code:X8}).", SessionFailureKind.DolphinClosed);
        }

        Raise(SessionNoticeKind.MenuClosedByUser, "The menu was closed; ending the session.");
        return null;
    }

    private ManifestEntry? Resolve(GameManifest manifest, int index)
    {
        if (!manifest.TryGetEntry(index, out var entry))
        {
            Raise(SessionNoticeKind.InvalidSelection, $"Menu index {index} is outside 0..{manifest.Games.Count - 1}; ignored.");
            return null;
        }

        if (entry.Kind == EntryKind.Folder)
        {
            Raise(SessionNoticeKind.InvalidSelection, $"Menu index {index} is a folder; ignored.");
            return null;
        }

        if (!options.FileExists(entry.Path))
        {
            Raise(SessionNoticeKind.GameMissing, $"'{entry.GameName}' is no longer at its path (moved or deleted); rebuild the library.");
            return null;
        }

        return entry;
    }

    private async Task BecomeReadyAsync(IEmulatorInstance menu, bool late, CancellationToken cancellationToken)
    {
        if (!late)
        {
            ApplyLastGeometry(menu);
        }

        if (!(late ? windows.FocusUnlessElsewhere(menu.ProcessId) : windows.Focus(menu.ProcessId)))
        {
            Raise(SessionNoticeKind.FocusFailed, "Could not give focus to the menu window.");
        }

        if (overlay.IsCovering)
        {
            await overlay.RevealAsync(cancellationToken).ConfigureAwait(false);
        }

        _menuReady = true;
        Machine.MoveTo(SessionState.MenuReady);
    }

    private void ApplyLastGeometry(IEmulatorInstance menu)
    {
        if (LastSnapshot is { } snapshot)
        {
            windows.Apply(menu.ProcessId, snapshot);
        }
    }

    private async Task RunTransitionAsync(IEmulatorInstance menu, CancellationToken cancellationToken)
    {
        Machine.MoveTo(SessionState.Transitioning);
        if (windows.Capture(menu.ProcessId) is { Minimized: false } snapshot)
        {
            LastSnapshot = snapshot;
        }

        await overlay.CoverAsync(LastSnapshot?.Cover, cancellationToken).ConfigureAwait(false);
        bool ended = await CloseAsync(menu).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ended)
        {
            await WaitForExitAsync(menu, () => false, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await overlay.CoverAsync(LastSnapshot?.Cover, cancellationToken).ConfigureAwait(false);
        }

        Untrack(menu);
    }

    private async Task<bool> CloseAsync(IEmulatorInstance instance)
    {
        bool isMenu = instance.Role == EmulatorRole.Menu;
        if (isMenu && !_menuReady)
        {
            await PollAsync(() => instance.IsEmulating || _menuAge.Elapsed >= options.MenuEarliestClose, instance, Timeout.InfiniteTimeSpan).ConfigureAwait(false);
        }

        var result = await instance.CloseAsync(options.CloseTimeout, CancellationToken.None).ConfigureAwait(false);
        if (isMenu && result == EmulatorCloseResult.NoWindow
            && await PollAsync(() => windows.Capture(instance.ProcessId) is not null, instance, options.CloseTimeout).ConfigureAwait(false))
        {
            result = await instance.CloseAsync(options.CloseTimeout, CancellationToken.None).ConfigureAwait(false);
        }

        return result is EmulatorCloseResult.Exited or EmulatorCloseResult.AlreadyExited || instance.HasExited;
    }

    private async Task WaitForExitAsync(IEmulatorInstance instance, Func<bool> recovered, CancellationToken stop)
    {
        Raise(SessionNoticeKind.CloseTimeout, $"{instance.Role} process {instance.ProcessId} has not closed; the user is asked and the session keeps waiting.");
        overlay.ReleaseGuard();
        if (overlay.IsCovering)
        {
            await overlay.RevealAsync(CancellationToken.None).ConfigureAwait(false);
        }

        using var exitWatch = WatchExit(instance);
        await AskAsync(over => AskToStopAsync(StopQuestion.SlowDolphin, askNow: true, () => Task.FromResult(true), over)).ConfigureAwait(false);
        try
        {
            while (!instance.HasExited && !stop.IsCancellationRequested && !recovered())
            {
                await Task.WhenAny(instance.Exited, Task.Delay(options.PollInterval, stop)).ConfigureAwait(false);
            }
        }
        finally
        {
            await AskAsync(null).ConfigureAwait(false);
        }
    }

    private async Task<bool> PollAsync(Func<bool> condition, IEmulatorInstance instance, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (!instance.HasExited)
        {
            if (condition())
            {
                return true;
            }

            if (timeout != Timeout.InfiniteTimeSpan && clock.Elapsed >= timeout)
            {
                return false;
            }

            await Task.Delay(options.PollInterval).ConfigureAwait(false);
        }

        return false;
    }

    private async Task RunGameAsync(ManifestEntry entry, CancellationToken cancellationToken)
    {
        Machine.MoveTo(SessionState.StartingGame);
        IEmulatorInstance game;
        try
        {
            game = Track(host.StartGame(new GameLaunchRequest(entry.Path, LastSnapshot?.ToPlacement())));
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Raise(SessionNoticeKind.GameStartFailed, $"Could not start '{entry.GameName}': {ex.Message}");
            await EndGameAsync(null, cancellationToken).ConfigureAwait(false);
            return;
        }

        Raise(SessionNoticeKind.GameStarted, $"Game process {game.ProcessId} started: {entry.GameName}.");
        using var wake = new SemaphoreSlim(0);
        using (windows.Watch(game.ProcessId, () => SafeRelease(wake)))
        {
            await RevealGameAsync(entry, game, wake, cancellationToken).ConfigureAwait(false);
            if (!game.HasExited)
            {
                Machine.MoveTo(SessionState.Playing, entry.GameName);
                await TrackUntilExitAsync(entry, game, wake, cancellationToken).ConfigureAwait(false);
            }
        }

        Raise(SessionNoticeKind.GameExited, game.ExitCode is int code and not 0
            ? $"'{entry.GameName}' exited with code 0x{code:X8} (not a normal close); back to the menu."
            : $"'{entry.GameName}' exited.");
        await EndGameAsync(game, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsLoaded(ManifestEntry entry, IEmulatorInstance game) =>
        entry.Kind == EntryKind.Game ? game.LoadedGameId is not null : game.IsEmulating;

    private async Task RevealGameAsync(ManifestEntry entry, IEmulatorInstance game, SemaphoreSlim wake, CancellationToken cancellationToken)
    {
        bool window = await WaitUntilAsync(() => windows.Capture(game.ProcessId) is not null, game, wake, options.GameWindowTimeout, cancellationToken).ConfigureAwait(false);
        if (game.HasExited)
        {
            return;
        }

        if (!window)
        {
            Raise(SessionNoticeKind.GameWindowTimeout, $"No game window within {options.GameWindowTimeout.TotalSeconds:0} s.");
        }
        else if (LastSnapshot is { } placement)
        {
            windows.Apply(game.ProcessId, placement);
        }

        bool program = entry.Kind != EntryKind.Game;
        bool loaded = await WaitUntilAsync(() => IsLoaded(entry, game), game, wake, options.GameLoadTimeout, cancellationToken).ConfigureAwait(false);
        if (game.HasExited)
        {
            return;
        }

        if (loaded && program)
        {
            Raise(SessionNoticeKind.GameLoaded, $"Program running: {entry.GameName}.");
        }
        else if (loaded)
        {
            string id = game.LoadedGameId ?? string.Empty;
            Raise(SessionNoticeKind.GameLoaded, string.Equals(id, entry.GameId, StringComparison.Ordinal)
                ? $"Loaded {id}."
                : $"Loaded {id}; the manifest expected {entry.GameId}.");
        }
        else
        {
            Raise(SessionNoticeKind.LoadSignalTimeout, $"No load signal within {options.GameLoadTimeout.TotalSeconds:0} s; revealing anyway.");
        }

        await Task.Delay(options.RevealSettleDelay, cancellationToken).ConfigureAwait(false);
        if (LastSnapshot is { } again)
        {
            windows.Apply(game.ProcessId, again);
        }

        if (!windows.Focus(game.ProcessId))
        {
            Raise(SessionNoticeKind.FocusFailed, "Could not give focus to the game window.");
        }

        if (options.ReturnToMenu)
        {
            overlay.Guard(game.ProcessId);
        }

        await overlay.RevealAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task TrackUntilExitAsync(ManifestEntry entry, IEmulatorInstance game, SemaphoreSlim wake, CancellationToken cancellationToken)
    {
        var stable = LastSnapshot;
        WindowSnapshot? candidate = null;
        var candidateClock = Stopwatch.StartNew();
        int resetRequested = 0;
        IDisposable? WatchReset() => options.ReturnToMenu
            ? _inGameReset.Watch(game.ProcessId, () =>
            {
                Volatile.Write(ref resetRequested, 1);
                SafeRelease(wake);
            })
            : null;
        var reset = WatchReset();
        Stopwatch? withoutWindow = null;
        bool resetFailed = false;

        Task AskOnRequestAsync() => AskAsync(over => AskToStopAsync(
            StopQuestion.Game,
            askNow: false,
            async () => !overlay.IsCovering && (Volatile.Read(ref resetFailed) || !IsLoaded(entry, game) || !windows.IsResponding(game.ProcessId)
                || await IsIdleInFrontAsync(game).ConfigureAwait(false)),
            over));
        try
        {
            await AskOnRequestAsync().ConfigureAwait(false);
            while (!game.HasExited)
            {
                await Task.WhenAny(game.Exited, wake.WaitAsync(options.TrackInterval, cancellationToken)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (game.HasExited)
                {
                    break;
                }

                if (Interlocked.Exchange(ref resetRequested, 0) == 1)
                {
                    reset?.Dispose();
                    if (await InGameResetAsync(game, stable, cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    Volatile.Write(ref resetFailed, true);
                    reset = WatchReset();
                    candidate = null;
                    continue;
                }

                var snapshot = windows.Capture(game.ProcessId);
                bool leftFullscreen = snapshot is { Minimized: false, Fullscreen: false } && stable is { Fullscreen: true };
                if ((snapshot is null || leftFullscreen) && options.ReturnToMenu && !overlay.IsCovering)
                {
                    await overlay.CoverAsync(stable?.Cover, cancellationToken).ConfigureAwait(false);
                }

                withoutWindow = snapshot is null ? withoutWindow ?? Stopwatch.StartNew() : null;
                if (withoutWindow?.Elapsed >= options.GameCloseTimeout)
                {
                    reset?.Dispose();
                    reset = null;
                    await WaitForExitAsync(game, () => windows.Capture(game.ProcessId) is not null, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (game.HasExited)
                    {
                        break;
                    }

                    withoutWindow = null;
                    reset = WatchReset();
                    await AskOnRequestAsync().ConfigureAwait(false);
                }

                if (snapshot is null or { Minimized: true })
                {
                    candidate = null;
                    continue;
                }

                if (snapshot != candidate)
                {
                    candidate = snapshot;
                    candidateClock.Restart();
                    continue;
                }

                if (candidateClock.Elapsed < options.GeometrySettle)
                {
                    continue;
                }

                stable = snapshot;
                LastSnapshot = snapshot;
                if (overlay.IsCovering && !game.HasExited)
                {
                    windows.Focus(game.ProcessId);
                    await overlay.RevealAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            reset?.Dispose();
            await AskAsync(null).ConfigureAwait(false);
        }
    }

    private async Task<bool> InGameResetAsync(IEmulatorInstance game, WindowSnapshot? stable, CancellationToken cancellationToken)
    {
        Raise(SessionNoticeKind.InGameReset, "In-game reset: covering, then closing the game.");
        if (!overlay.IsCovering)
        {
            await overlay.CoverAsync(windows.Capture(game.ProcessId)?.Cover ?? stable?.Cover, cancellationToken).ConfigureAwait(false);
        }

        var result = await game.CloseAsync(options.GameCloseTimeout, cancellationToken).ConfigureAwait(false);
        if (result is EmulatorCloseResult.Exited or EmulatorCloseResult.AlreadyExited || game.HasExited)
        {
            return true;
        }

        Raise(SessionNoticeKind.InGameResetFailed, $"The game did not close ({result}); it keeps running.");
        windows.Focus(game.ProcessId);
        await overlay.RevealAsync(cancellationToken).ConfigureAwait(false);
        return false;
    }

    private async Task EndGameAsync(IEmulatorInstance? game, CancellationToken cancellationToken)
    {
        overlay.ReleaseGuard();
        if (game is not null)
        {
            Untrack(game);
        }

        if (!options.ReturnToMenu)
        {
            return;
        }

        if (!overlay.IsCovering)
        {
            await overlay.CoverAsync(LastSnapshot?.Cover, cancellationToken).ConfigureAwait(false);
        }

        Machine.MoveTo(SessionState.ReturningToMenu);
    }

    private async Task<bool> WaitUntilAsync(Func<bool> condition, IEmulatorInstance instance, SemaphoreSlim wake, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (condition())
            {
                return true;
            }

            if (instance.HasExited || clock.Elapsed >= timeout)
            {
                return false;
            }

            await Task.WhenAny(instance.Exited, wake.WaitAsync(options.PollInterval, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private async Task ReleaseAsync(CancellationToken stop)
    {
        List<IEmulatorInstance> instances;
        lock (_instancesLock)
        {
            instances = [.. _instances];
        }

        foreach (var instance in instances)
        {
            try
            {
                bool ended = await CloseAsync(instance).ConfigureAwait(false);
                if (!ended && !stop.IsCancellationRequested)
                {
                    await WaitForExitAsync(instance, () => false, stop).ConfigureAwait(false);
                    ended = await CloseAsync(instance).ConfigureAwait(false);
                }

                if (!ended)
                {
                    instance.ForceStop(userConfirmed: true);
                    Raise(instance.Role == EmulatorRole.Menu ? SessionNoticeKind.MenuForceStopped : SessionNoticeKind.GameForceStopped,
                        $"{instance.Role} process {instance.ProcessId} of this session did not close within {options.CloseTimeout.TotalSeconds:0} s; terminated, as the user stopped the session.");
                    await instance.Exited.ConfigureAwait(false);
                }
            }
#pragma warning disable CA1031
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Raise(SessionNoticeKind.LeftRunning, $"Could not release process {instance.ProcessId}: {ex.Message}");
            }

            Untrack(instance);
        }

        overlay.ReleaseGuard();
        if (overlay.IsCovering)
        {
            try
            {
                await overlay.RevealAsync(CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    private static async Task DisposeReaderAsync(IAsyncEnumerator<MenuSignal> reader, Task<bool>? pending)
    {
        if (pending is not null)
        {
            try
            {
                await pending.ConfigureAwait(false);
            }
#pragma warning disable CA1031
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        try
        {
            await reader.DisposeAsync().ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void SafeRelease(SemaphoreSlim semaphore)
    {
        try
        {
            semaphore.Release();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private IEmulatorInstance Track(IEmulatorInstance instance)
    {
        lock (_instancesLock)
        {
            _instances.Add(instance);
        }

        return instance;
    }

    private void Untrack(IEmulatorInstance instance)
    {
        bool removed;
        lock (_instancesLock)
        {
            removed = _instances.Remove(instance);
        }

        if (removed)
        {
            instance.Dispose();
        }
    }

    private void Raise(SessionNoticeKind kind, string message) => Notice?.Invoke(new SessionNotice(kind, message));

    internal static SessionFailureKind FailureIn(SessionState state) => state switch
    {
        SessionState.Validating => SessionFailureKind.Validation,
        SessionState.Preparing => SessionFailureKind.Preparation,
        SessionState.StartingMenu or SessionState.WaitingForGecko => SessionFailureKind.MenuStart,
        SessionState.MenuReady => SessionFailureKind.MenuLink,
        SessionState.GameSelected or SessionState.Transitioning or SessionState.StartingGame or SessionState.Playing or SessionState.ReturningToMenu => SessionFailureKind.Game,
        _ => SessionFailureKind.Unexpected,
    };
}

public sealed class SessionFailureException : Exception
{
    public SessionFailureException()
    {
    }

    public SessionFailureException(string message)
        : base(message)
    {
    }

    public SessionFailureException(string message, SessionFailureKind kind)
        : base(message)
    {
        Kind = kind;
    }

    public SessionFailureKind Kind { get; }

    public SessionFailureException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
