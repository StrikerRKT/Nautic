using System.Diagnostics;
using System.IO;
using Nautic.Core.Storage;
using Nautic.Core.Updates;
using Nautic.Platform.Windows;
using Nautic.Presentation.Services;

namespace Nautic.App.Services;

internal sealed class UpdateService : IUpdateService
{
    private static readonly HashSet<string> RunnerExecutable = new(StringComparer.OrdinalIgnoreCase) { "Nautic Updater.exe" };

    private readonly UpdateFeedConfig config;
    private readonly UpdateStateStore stateStore;
    private readonly string installDirectory;
    private readonly string logPath;
    private readonly SemanticVersion currentVersion;

    public UpdateService(DataDirectories data, string installDirectory, string currentVersionText, UpdateFeedConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);
        this.config = config ?? UpdateFeedConfig.ResolveCurrent();
        stateStore = new UpdateStateStore(data.UpdateState);
        logPath = data.UpdaterLog;
        this.installDirectory = Path.GetFullPath(installDirectory);
        currentVersion = SemanticVersion.TryParse(currentVersionText, out SemanticVersion parsed) ? parsed : new SemanticVersion(0, 0, 0);
    }

    public bool IsConfigured => config.IsConfigured;

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(bool forceCheck, CancellationToken cancellationToken)
    {
        UpdateCheckState state = stateStore.Load();
        using var client = new GitHubReleaseClient(config);
        UpdateCheckResult result = await client.CheckLatestAsync(currentVersion, state, forceCheck, cancellationToken).ConfigureAwait(false);
        if (!Equals(result.UpdatedState, state))
        {
            stateStore.Save(result.UpdatedState);
        }

        return result;
    }

    public void DismissVersion(SemanticVersion version)
    {
        UpdateCheckState state = stateStore.Load();
        stateStore.Save(state with { DismissedVersion = version.ToString() });
    }

    public void OpenReleaseNotes(Uri releaseNotesUrl)
    {
        ArgumentNullException.ThrowIfNull(releaseNotesUrl);
        if (!config.IsAuthorizedReleaseNotesUrl(releaseNotesUrl))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(releaseNotesUrl.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    public bool StartUpdate(ReleaseInfo release, out UpdateStartFailure failure)
    {
        ArgumentNullException.ThrowIfNull(release);
        bool started = TryStartUpdate(release, out failure, out string? detail);
        if (!started)
        {
            LogFailure(detail);
        }

        return started;
    }

    private bool TryStartUpdate(ReleaseInfo release, out UpdateStartFailure failure, out string? failureReason)
    {
        failure = UpdateStartFailure.Failed;
        failureReason = null;

        if (!config.IsConfigured)
        {
            failureReason = "Update channel is not configured.";
            return false;
        }

        try
        {
            using IDisposable location = UpdaterWin32.GuardDirectory(installDirectory, installDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failure = UpdateStartFailure.LocationNotSupported;
            failureReason = ex.Message;
            return false;
        }

        Mutex? updateMutex = UpdateLocks.TryAcquireUpdateMutex(installDirectory);
        if (updateMutex is null)
        {
            failure = UpdateStartFailure.InProgress;
            failureReason = "Could not acquire shared update exclusion lock or another update is already in progress.";
            return false;
        }

        try
        {
            long? parentStartTicks = UpdaterWin32.TryGetProcessStartTimeUtcTicks(Environment.ProcessId);
            if (parentStartTicks is not > 0)
            {
                failureReason = "Could not establish initiator process identity.";
                return false;
            }

            Win32UpdaterFileOperations fileOps = Win32UpdaterFileOperations.Instance;
            using IDisposable installGuard = fileOps.GuardDirectory(installDirectory, installDirectory);
            var installer = new UpdateInstaller(
                trustedKeys: config.TrustedKeys,
                fileOps: fileOps);

            TransactionInspection state = installer.InspectTransaction(installDirectory, assumeMutexAlreadyHeldByCaller: true);
            bool cleaned = state.Kind switch
            {
                TransactionStateKind.None => false,
                TransactionStateKind.CompletedOrRolledBack => UpdateInstaller.TryCleanupCompletedTransaction(
                    installDirectory, state.Journal?.TransactionId, trustedKeys: config.TrustedKeys, fileOps: fileOps),
                _ => !IsRunnerAlive() && installer.TryDiscardAbandonedPreparation(installDirectory),
            };
            if (cleaned)
            {
                state = installer.InspectTransaction(installDirectory, assumeMutexAlreadyHeldByCaller: true);
            }

            if (state.Kind != TransactionStateKind.None)
            {
                failureReason = state.Reason ?? "A pending or damaged update transaction exists.";
                return false;
            }

            if (!installer.TryLoadAuthenticatedInstalledManifest(installDirectory, currentVersion,
                    out UpdateManifest? installedManifest, out failureReason) || installedManifest is null)
            {
                return false;
            }

            string runnerDir = UpdateInstaller.RunnerDirectory(installDirectory);
            fileOps.EnsureConfinedDirectory(installDirectory, UpdateInstaller.TransactionDirectory(installDirectory));

            string transactionId = Guid.NewGuid().ToString("N");
            string planPath = UpdateInstaller.PlanPath(installDirectory);

            var plan = new UpdatePlan
            {
                TransactionId = transactionId,
                InstallDirectory = installDirectory,
                CurrentVersion = currentVersion.ToString(),
                TargetVersion = release.Version.ToString(),
                TagName = release.TagName,
                ZipDownloadUrl = release.ZipDownloadUrl.AbsoluteUri,
                ZipFileName = release.ZipFileName,
                ZipSize = release.ZipSize,
                ExpectedGitHubSha256 = release.ExpectedGitHubSha256,
                SignatureDownloadUrl = release.SignatureDownloadUrl.AbsoluteUri,
                SignatureFileName = release.SignatureFileName,
                SignatureSize = release.SignatureSize,
                ParentPid = Environment.ProcessId,
                ParentStartTimeUtcTicks = parentStartTicks,
                ReopenSettings = true,
            };

            DateTimeOffset now = DateTimeOffset.UtcNow;
            UpdateJournal.SaveDurable(
                UpdateInstaller.JournalPath(installDirectory),
                new UpdateJournal
                {
                    TransactionId = transactionId,
                    InstallDirectory = installDirectory,
                    RunnerDirectory = runnerDir,
                    FromVersion = currentVersion.ToString(),
                    ToVersion = release.Version.ToString(),
                    Phase = UpdateTransactionPhase.Preparing,
                    StartedUtc = now,
                    UpdatedUtc = now,
                },
                fileOps);

            UpdatePlan.Save(planPath, plan, fileOps);
            installer.StageRunnerCopy(installDirectory, installedManifest, assumeMutexAlreadyHeldByCaller: true);
            if (!fileOps.StartVerifiedRunner(installDirectory, installedManifest, "--plan", planPath))
            {
                failureReason = "Nautic Updater failed verification or could not be started.";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            failureReason = ex.Message;
            return false;
        }
        finally
        {
            UpdateLocks.Release(ref updateMutex);
        }
    }

    private bool IsRunnerAlive()
    {
        string runner = UpdateInstaller.RunnerDirectory(installDirectory);
        if (!Directory.Exists(runner))
        {
            return false;
        }

        VerifiedProcessScan scan = UpdaterWin32.ScanVerifiedProcessesInDirectory(runner, RunnerExecutable, Environment.ProcessId);
        return scan.Processes.Count > 0 || scan.HasInaccessibleMatchingProcess;
    }

    private void LogFailure(string? detail)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(logPath, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] The update did not start: {detail}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
