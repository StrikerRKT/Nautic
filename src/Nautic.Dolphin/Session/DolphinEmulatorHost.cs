using Nautic.Core.GameCube;
using Nautic.Core.Session;
using Nautic.Dolphin.Cli;
using Nautic.Dolphin.Installation;
using Nautic.Dolphin.Processes;

namespace Nautic.Dolphin.Session;

public sealed record DolphinSessionSettings(
    DolphinInstallation Installation,
    MenuLocale MenuLocale,
    int? GameLanguage,
    bool ForceFullscreen,
    string? UserDirectory,
    IReadOnlyList<string>? ExtraConfig = null);

public sealed record DolphinWindowAccess(Func<int, string?> RenderWindowTitle, Func<int, bool> PostCloseToRenderWindow);

public sealed class DolphinEmulatorHost(DolphinSessionSettings settings, DolphinWindowAccess? windows = null) : IEmulatorHost
{
    public const string ExternalDolphinMessage = "Another Dolphin is open. Close Dolphin before starting Nautic.";

    private bool _started;

    public Func<bool>? IsOtherDolphinRunning { get; init; }

    public Action<string>? Diagnostic { get; init; }

    public IEmulatorInstance StartMenu(MenuLaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckFirstStart();
        var args = DolphinArgumentBuilder.Menu(request.MenuImagePath, settings.MenuLocale, request.Placement, settings.ForceFullscreen, settings.UserDirectory, settings.ExtraConfig);
        Report("Menu", args);
        return DolphinEmulatorInstance.Start(EmulatorRole.Menu, settings.Installation.ExecutablePath, args, windows);
    }

    public IEmulatorInstance StartGame(GameLaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckFirstStart();
        var args = DolphinArgumentBuilder.Game(request.GamePath, settings.GameLanguage, request.Placement, settings.ForceFullscreen, settings.UserDirectory, settings.ExtraConfig);
        Report("Game", args);
        return DolphinEmulatorInstance.Start(EmulatorRole.Game, settings.Installation.ExecutablePath, args, windows);
    }

    private void Report(string role, IReadOnlyList<string> args) =>
        Diagnostic?.Invoke($"{role} arguments: {string.Join(' ', args.Select(a => a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a))}");

    private void CheckFirstStart()
    {
        if (!_started && IsOtherDolphinRunning?.Invoke() == true)
        {
            throw new SessionFailureException(ExternalDolphinMessage, SessionFailureKind.OtherDolphinOpen);
        }

        _started = true;
    }
}

public sealed class DolphinEmulatorInstance : IEmulatorInstance
{
    private readonly DolphinProcess _process;
    private readonly DolphinWindowAccess? _windows;

    private DolphinEmulatorInstance(EmulatorRole role, DolphinProcess process, DolphinWindowAccess? windows)
    {
        Role = role;
        _process = process;
        _windows = windows;
        ProcessId = process.Id;
        Exited = process.WaitForExitAsync(CancellationToken.None);
    }

    public EmulatorRole Role { get; }

    public int ProcessId { get; }

    public bool HasExited => _process.HasExited;

    public Task Exited { get; }

    public int? ExitCode => _process.ExitCode;

    public string? LoadedGameId
    {
        get
        {
            if (HasExited)
            {
                return null;
            }

            string? title = _windows?.RenderWindowTitle(ProcessId) ?? _process.MainWindowTitle;
            return DolphinProcess.GameIdFromTitle(title);
        }
    }

    public bool IsEmulating => !HasExited && DolphinProcess.IsEmulationTitle(_windows?.RenderWindowTitle(ProcessId) ?? _process.MainWindowTitle);

    public static DolphinEmulatorInstance Start(EmulatorRole role, string executable, IReadOnlyList<string> arguments, DolphinWindowAccess? windows = null) =>
        new(role, DolphinProcess.Start(executable, arguments), windows);

    public async Task<EmulatorCloseResult> CloseAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (HasExited)
        {
            return EmulatorCloseResult.AlreadyExited;
        }

        if (_windows is null || !_windows.PostCloseToRenderWindow(ProcessId))
        {
            return await _process.RequestCloseAsync(timeout, cancellationToken).ConfigureAwait(false) switch
            {
                CloseOutcome.AlreadyExited => EmulatorCloseResult.AlreadyExited,
                CloseOutcome.Exited => EmulatorCloseResult.Exited,
                CloseOutcome.NoWindow => EmulatorCloseResult.NoWindow,
                _ => EmulatorCloseResult.TimedOut,
            };
        }

        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(timeout);
        try
        {
            await _process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            return EmulatorCloseResult.Exited;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return EmulatorCloseResult.TimedOut;
        }
    }

    public Task<bool> IsIdleAsync() => _process.IsIdleAsync();

    public void ForceStop(bool userConfirmed)
    {
        _process.Terminate(userConfirmed);
    }

    public void Dispose() => _process.Dispose();
}

public static class DolphinWindows
{
    public static int SelectRenderWindow(IReadOnlyList<string> visibleTitles)
    {
        ArgumentNullException.ThrowIfNull(visibleTitles);
        int fallback = -1;
        for (int i = 0; i < visibleTitles.Count; i++)
        {
            string title = visibleTitles[i] ?? string.Empty;
            if (title.StartsWith("Dolphin", StringComparison.Ordinal) && title.Contains(" | ", StringComparison.Ordinal))
            {
                return i;
            }

            if (fallback < 0 && title == "Dolphin")
            {
                fallback = i;
            }
        }

        return fallback;
    }

    public static int SelectMainWindow(IReadOnlyList<string> visibleTitles)
    {
        int render = SelectRenderWindow(visibleTitles);
        if (render >= 0)
        {
            return render;
        }

        for (int i = 0; i < visibleTitles.Count; i++)
        {
            if ((visibleTitles[i] ?? string.Empty).StartsWith("Dolphin", StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
