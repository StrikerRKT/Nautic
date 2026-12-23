using System.IO;
using Nautic.App.Session;
using Nautic.Core.Firmware;
using Nautic.Core.Session;
using Nautic.Core.Settings;
using Nautic.Core.Storage;
using Nautic.Dolphin.Configuration;
using Nautic.Dolphin.Session;
using Nautic.Platform.Windows;
using Nautic.Presentation.Localization;
using Nautic.Presentation.Services;

namespace Nautic.App.Services;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The foreground tracker lives only while RunAsync runs, which disposes it.")]
internal sealed class SessionService(DataDirectories data, Localizer localizer, bool debug = false, bool rebuild = false) : ISessionService
{
    private int running;
    private int rebuildPending = rebuild ? 1 : 0;
    private ForegroundTracker? foreground;

    private bool userWasElsewhere;

    public bool UserIsElsewhere => foreground?.UserIsElsewhere ?? userWasElsewhere;

    public bool ShowRunning() => SingleInstance.Ask(SingleInstance.RunningSession, Win32Windows.AllowForeground);

    public async Task<SessionResult> RunAsync(AppSettings settings, IProgress<SessionStateChange> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(progress);
        if (Interlocked.Exchange(ref running, 1) == 1)
        {
            throw new InvalidOperationException("A session is already running.");
        }

        SessionComposer? composer = null;
        try
        {
            foreground = new ForegroundTracker(id => RunningDolphinProcesses.List().Any(dolphin => dolphin.Id == id));
            composer = new SessionComposer(SessionSetup.FromSettings(settings, data) with
            {
                Debug = debug,
                Rebuild = Interlocked.Exchange(ref rebuildPending, 0) == 1,
                ExitHoldText = localizer["Session_ExitHold"],
                NamesLanguage = localizer.Culture.TwoLetterISOLanguageName,
            });

            if (SessionComposer.OtherDolphinRunning())
            {
                composer.Log("Not started: " + DolphinEmulatorHost.ExternalDolphinMessage);
                throw new DolphinAlreadyOpenException();
            }

            SessionOrchestrator orchestrator = composer.Compose(new SessionDialogs(localizer, () => UserIsElsewhere));
            orchestrator.Machine.Changed += progress.Report;

            SessionResult result = await Task.Run(() => orchestrator.RunAsync(cancellationToken), CancellationToken.None).ConfigureAwait(true);
            composer.Log($"Session ended: {result.FinalState}, games launched {result.GamesLaunched}" + (result.Error is null ? "." : $", error: {result.Error}"));
            if (result is { FinalState: SessionState.Error, Failure: SessionFailureKind.OtherDolphinOpen })
            {
                throw new DolphinAlreadyOpenException();
            }

            return result;
        }
        catch (Exception ex) when (ex is SessionAlreadyRunningException or DolphinAlreadyOpenException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or FirmwareContractException)
        {
            composer?.Log("Could not start: " + ex.Message);
            return new SessionResult(SessionState.Error, ex.Message, 0)
            {
                Failure = ex is ArgumentException or FirmwareContractException ? SessionFailureKind.Validation : SessionFailureKind.Unexpected,
            };
        }
        finally
        {
            composer?.Dispose();
            userWasElsewhere = UserIsElsewhere;
            foreground?.Dispose();
            foreground = null;
            Volatile.Write(ref running, 0);
        }
    }
}
