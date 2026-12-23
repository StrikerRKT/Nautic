using System.Diagnostics;
using System.Globalization;
using System.IO;
using Nautic.App.Views;
using Nautic.Core.Storage;
using Nautic.Core.Updates;
using Nautic.Platform.Windows;
using Nautic.Presentation.Localization;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Services;

internal sealed class UpdaterRunner
{
    private static readonly IReadOnlySet<string> NauticExecutables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Nautic.exe",
        "Nautic Settings.exe",
    };

    private static readonly TimeSpan CloseWaitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HandoffMutexWait = TimeSpan.FromSeconds(5);

    private readonly Localizer localizer;
    private readonly UpdateFeedConfig feedConfig;

    public UpdaterRunner(Localizer localizer, UpdateFeedConfig? feedConfig = null)
    {
        this.localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        this.feedConfig = feedConfig ?? UpdateFeedConfig.ResolveCurrent();
    }

    public int RunPlan(string runnerDirectory, string planPath)
    {
        if (!feedConfig.IsConfigured)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_NotConfigured"]));
            return 1;
        }

        if (!TryDeriveInstallDirectoryFromRunner(runnerDirectory, out string? installDir, out _) || installDir is null)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_ErrorTitle"]));
            return 1;
        }

        runnerDirectory = UpdateInstaller.RunnerDirectory(installDir);

        Mutex? updateMutex = UpdateLocks.TryAcquireUpdateMutex(installDir, HandoffMutexWait);
        if (updateMutex is null)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_InProgressNotice"]));
            return 1;
        }

        try
        {
            DataDirectories? data = TryResolveData(installDir);
            string logPath = PrepareLogPath(data, installDir);
            using var log = new UpdaterLogWriter(logPath);

            UpdateInstaller preCheckInstaller = CreateInstaller(log.Write);
            TransactionInspection txState = preCheckInstaller.InspectTransaction(installDir, assumeMutexAlreadyHeldByCaller: true);
            if (txState.Kind is TransactionStateKind.IncompleteRecoverable or TransactionStateKind.CorruptOrAmbiguous)
            {
                log.Write($"Refusing new update plan over pending/damaged transaction: {txState.Reason}");
                new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_CorruptTransactionNotice"]));
                return 1;
            }

            if (txState.Journal is null || txState.Journal.Phase != UpdateTransactionPhase.Preparing)
            {
                log.Write("Refusing update plan without a valid Preparing handoff journal.");
                new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_ErrorTitle"]));
                return 1;
            }

            if (!TryReadInstalledDiskVersion(installDir, out SemanticVersion actualInstalledVersion, out string? versionError))
            {
                log.Write($"Refusing new update plan because installed version could not be verified: {versionError}");
                new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_ErrorTitle"]));
                return 1;
            }

            if (!UpdatePlan.TryLoadAndValidate(
                    runnerDirectory,
                    planPath,
                    actualInstalledVersion,
                    feedConfig,
                    UpdaterWin32.IsReparsePoint,
                    static (root, path) => UpdaterWin32.IsRealPathConfinedToRoot(root, path),
                    out UpdatePlan? plan,
                    out string? planError,
                    Win32UpdaterFileOperations.Instance)
                || plan is null)
            {
                log.Write($"Update plan validation failed: {planError}");
                new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_ErrorTitle"]));
                return 1;
            }

            if (!string.Equals(plan.TransactionId, txState.Journal.TransactionId, StringComparison.Ordinal)
                || !string.Equals(plan.TargetVersion, txState.Journal.ToVersion, StringComparison.Ordinal))
            {
                log.Write($"Update plan transaction/version mismatch with handoff journal ({plan.TransactionId} vs {txState.Journal.TransactionId}).");
                new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_ErrorTitle"]));
                return 1;
            }

            if (plan.ParentPid is not > 0
                || plan.ParentStartTimeUtcTicks is not > 0
                || !UpdaterWin32.VerifyProcessInDirectory(plan.ParentPid.Value, plan.ParentStartTimeUtcTicks, installDir, NauticExecutables))
            {
                log.Write($"Initiator process PID {plan.ParentPid} could not be verified inside '{installDir}'; refusing plan.");
                new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_ErrorTitle"]));
                return 1;
            }

            log.Write($"Starting update transaction {plan.TransactionId}: {actualInstalledVersion} -> {plan.TargetVersion} in '{installDir}'.");

            using var cancelCts = new CancellationTokenSource();
            var vm = new UpdaterWindowViewModel(
                localizer,
                actualInstalledVersion.ToString(),
                plan.TargetVersion,
                cancelAction: () => cancelCts.Cancel(),
                openLogAction: () => OpenLog(logPath));

            var window = new UpdaterWindow(vm);
            int exitCode = 1;

            window.Loaded += async (_, _) =>
            {
                exitCode = await ExecutePlanAsync(plan, txState.Journal, actualInstalledVersion, vm, log, cancelCts.Token).ConfigureAwait(true);
                if (exitCode == 0 || cancelCts.IsCancellationRequested)
                {
                    window.Close();
                }
            };

            window.ShowDialog();
            return exitCode;
        }
        finally
        {
            UpdateLocks.Release(ref updateMutex);
        }
    }

    public int RunRecovery(string runnerDirectory)
    {
        if (!TryDeriveInstallDirectoryFromRunner(runnerDirectory, out string? installDir, out _) || installDir is null)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_ErrorTitle"]));
            return 1;
        }

        Mutex? updateMutex = UpdateLocks.TryAcquireUpdateMutex(installDir, HandoffMutexWait);
        if (updateMutex is null)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, localizer["Update_InProgressNotice"]));
            return 1;
        }

        try
        {
            DataDirectories? data = TryResolveData(installDir);
            string logPath = PrepareLogPath(data, installDir);
            using var log = new UpdaterLogWriter(logPath);
            log.Write($"Starting recovery for '{installDir}'.");

            UpdateInstaller installer = CreateInstaller(log.Write);
            TransactionInspection inspection = installer.InspectTransaction(installDir, assumeMutexAlreadyHeldByCaller: true);
            if (inspection.Kind == TransactionStateKind.CorruptOrAmbiguous)
            {
                log.Write($"Recovery aborted: journal or backup state is corrupt/ambiguous ({inspection.Reason}). Preserving files.");
                var errVm = new UpdaterWindowViewModel(localizer, "0.0.0", "0.0.0", cancelAction: null, openLogAction: () => OpenLog(logPath));
                errVm.SetError(UpdateInstallOutcome.RecoveryIncomplete);
                new UpdaterWindow(errVm).ShowDialog();
                return 1;
            }

            if (inspection.Kind is TransactionStateKind.None or TransactionStateKind.CompletedOrRolledBack or TransactionStateKind.PreCommitLeftover)
            {
                log.Write($"No incomplete transaction to recover (state: {inspection.Kind}).");
                return 0;
            }

            UpdateJournal journal = inspection.Journal!;
            using var cancelCts = new CancellationTokenSource();
            var vm = new UpdaterWindowViewModel(
                localizer,
                journal.FromVersion,
                journal.ToVersion,
                cancelAction: () => cancelCts.Cancel(),
                openLogAction: () => OpenLog(logPath));
            vm.SetWaitingForClose();

            var window = new UpdaterWindow(vm);
            int exitCode = 1;

            window.Loaded += async (_, _) =>
            {
                Mutex? commitGate = UpdateLocks.TryAcquireCommitGate(installDir);
                if (commitGate is null)
                {
                    log.Write("Could not acquire shared commit gate mutex for recovery; refusing to modify files.");
                    vm.SetError(UpdateInstallOutcome.RecoveryIncomplete);
                    exitCode = 1;
                    return;
                }

                try
                {
                    bool closed = await WaitForNauticToCloseGracefullyAsync(installDir, vm, log, cancelCts.Token).ConfigureAwait(true);
                    if (!closed)
                    {
                        log.Write("Nautic did not close before recovery; aborting without modifying files.");
                        vm.SetError(UpdateInstallOutcome.RecoveryIncomplete);
                        exitCode = 1;
                        return;
                    }

                    vm.SetRecovering();
                    UpdateInstallResult result = await Task.Run(() =>
                        installer.RecoverInterruptedTransaction(installDir, assumeMutexAlreadyHeldByCaller: true)).ConfigureAwait(true);

                    if (result.Outcome is UpdateInstallOutcome.RolledBackCleanly or UpdateInstallOutcome.Succeeded)
                    {
                        log.Write("Recovery completed and all original files passed SHA-256 verification.");
                        vm.SetRecoveredCleanly();
                        UpdateLocks.Release(ref commitGate);
                        await Task.Delay(900, CancellationToken.None).ConfigureAwait(true);
                        LaunchSettingsWithCleanup(installDir, journal.TransactionId);
                        exitCode = 0;
                        window.Close();
                    }
                    else
                    {
                        log.Write($"Recovery incomplete: {result.Error}");
                        foreach (string detail in result.Details)
                        {
                            log.Write("  - " + detail);
                        }

                        vm.SetError(UpdateInstallOutcome.RecoveryIncomplete);
                        exitCode = 1;
                    }
                }
                catch (OperationCanceledException) when (cancelCts.IsCancellationRequested)
                {
                    log.Write("Recovery cancelled before modifying files.");
                    exitCode = 2;
                    window.Close();
                }
                finally
                {
                    UpdateLocks.Release(ref commitGate);
                }
            };

            window.ShowDialog();
            return exitCode;
        }
        finally
        {
            UpdateLocks.Release(ref updateMutex);
        }
    }

    private async Task<int> ExecutePlanAsync(
        UpdatePlan plan,
        UpdateJournal handoffJournal,
        SemanticVersion fromVersion,
        UpdaterWindowViewModel vm,
        UpdaterLogWriter log,
        CancellationToken cancellationToken)
    {
        string installDir = plan.InstallDirectory;
        string txDir = UpdateInstaller.TransactionDirectory(installDir);
        string downloadDir = UpdateInstaller.DownloadDirectory(installDir);
        string stageDir = UpdateInstaller.StageDirectory(installDir);
        string zipPath = Path.Combine(downloadDir, plan.ZipFileName);
        string sigPath = Path.Combine(downloadDir, plan.SignatureFileName);

        SemanticVersion toVersion = SemanticVersion.Parse(plan.TargetVersion);
        Win32UpdaterFileOperations fileOps = Win32UpdaterFileOperations.Instance;
        UpdateInstaller installer = CreateInstaller(log.Write);

        Mutex? commitGate = null;
        try
        {
            vm.SetPreparing();
            log.Write("Preparing download and verifying target directory.");

            if (fileOps.IsReparsePoint(txDir) || !fileOps.IsRealPathConfined(installDir, txDir))
            {
                log.Write("Transaction directory failed real-path check.");
                vm.SetError(UpdateInstallOutcome.FailedBeforeModification);
                return 1;
            }

            if (!fileOps.SafeDeleteDirectoryTree(txDir, downloadDir))
            {
                log.Write("Could not safely clear previous download directory (possible reparse point or unsafe path).");
                vm.SetError(UpdateInstallOutcome.FailedBeforeModification);
                return 1;
            }

            if (!fileOps.SafeDeleteDirectoryTree(txDir, stageDir))
            {
                log.Write("Could not safely clear previous staging directory (possible reparse point or unsafe path).");
                vm.SetError(UpdateInstallOutcome.FailedBeforeModification);
                return 1;
            }

            fileOps.EnsureConfinedDirectory(txDir, downloadDir);

            vm.SetDownloading(new DownloadProgress(0, plan.ZipSize > 0 ? plan.ZipSize : null));
            using var client = new GitHubReleaseClient(feedConfig);
            log.Write($"Downloading signature '{plan.SignatureFileName}' from '{plan.SignatureDownloadUrl}'.");
            await client.DownloadAssetAsync(
                new Uri(plan.SignatureDownloadUrl),
                plan.TagName,
                plan.SignatureFileName,
                fromVersion,
                sigPath,
                UpdateFeedConfig.MaxSignatureBytes,
                progress: null,
                cancellationToken,
                () => new FileStream(UpdaterWin32.CreateExclusiveFileHandle(installDir, downloadDir,
                    Path.GetFileName(sigPath), writeThrough: false, out _), FileAccess.Write)).ConfigureAwait(true);

            log.Write($"Downloading package '{plan.ZipFileName}' from '{plan.ZipDownloadUrl}'.");
            var progress = new Progress<DownloadProgress>(p => vm.SetDownloading(p));
            long downloaded = await client.DownloadAssetAsync(
                new Uri(plan.ZipDownloadUrl),
                plan.TagName,
                plan.ZipFileName,
                fromVersion,
                zipPath,
                UpdateFeedConfig.MaxZipBytes,
                progress,
                cancellationToken,
                () => new FileStream(UpdaterWin32.CreateExclusiveFileHandle(installDir, downloadDir,
                    Path.GetFileName(zipPath), writeThrough: false, out _), FileAccess.Write)).ConfigureAwait(true);
            log.Write($"Downloaded {downloaded} bytes.");

            vm.SetVerifying();
            string signatureText;
            using (FileStream sigStream = fileOps.OpenVerifiedFileStreamForRead(installDir, sigPath, FileShare.Read))
            using (var reader = new StreamReader(sigStream))
            {
                signatureText = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(true);
            }

            VerifiedZipExtractionResult verified = await Task.Run(
                () => SafeZipExtractor.VerifyAndExtractLockedZip(
                    zipPath,
                    signatureText,
                    toVersion,
                    plan.ZipFileName,
                    plan.ExpectedGitHubSha256,
                    feedConfig.TrustedKeys,
                    stageDir,
                    static (root, path) => UpdaterWin32.IsRealPathConfinedToRoot(root, path),
                    confinementRootDirectory: installDir,
                    fileOps: fileOps,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(true);

            if (!verified.IsValid || verified.Extraction is not { IsValid: true, Manifest: not null, ManifestSha256: not null } extracted)
            {
                log.Write($"Package verification/extraction failed: {verified.Error}");
                MarkPreCommitFailedAndClean(installDir, txDir, downloadDir, stageDir, handoffJournal, verified.Error ?? "Verification failed.", fileOps);
                vm.SetError(UpdateInstallOutcome.FailedBeforeModification);
                return 1;
            }

            log.Write($"ZIP SHA-256: {verified.ZipSha256}; verified with trusted key '{verified.KeyId}'; extracted {extracted.Manifest.Files.Count} files.");

            PreflightResult earlyPreflight = await Task.Run(
                () => installer.ValidatePreflight(installDir, fromVersion, extracted.Manifest, extracted.TotalUncompressedBytes),
                cancellationToken).ConfigureAwait(true);

            if (!earlyPreflight.CanProceed)
            {
                log.Write($"Preflight check failed: {earlyPreflight.Error}");
                MarkPreCommitFailedAndClean(installDir, txDir, downloadDir, stageDir, handoffJournal, earlyPreflight.Error ?? "Preflight failed.", fileOps);
                vm.SetError(UpdateInstallOutcome.FailedBeforeModification);
                return 1;
            }

            commitGate = UpdateLocks.TryAcquireCommitGate(installDir);
            if (commitGate is null)
            {
                log.Write("Could not acquire shared commit gate mutex; another operation is active.");
                MarkPreCommitFailedAndClean(installDir, txDir, downloadDir, stageDir, handoffJournal, "Could not acquire commit gate.", fileOps);
                vm.SetError(UpdateInstallOutcome.FailedBeforeModification);
                return 1;
            }

            bool closed = await WaitForNauticToCloseGracefullyAsync(installDir, vm, log, cancellationToken).ConfigureAwait(true);
            if (!closed)
            {
                log.Write("Nautic did not close within the waiting window; aborting without modifying files.");
                MarkPreCommitFailedAndClean(installDir, txDir, downloadDir, stageDir, handoffJournal, "Nautic did not close.", fileOps);
                vm.SetError(UpdateInstallOutcome.FailedBeforeModification);
                return 1;
            }

            if (!TryReadInstalledDiskVersion(installDir, out SemanticVersion onDiskVersion, out string? diskVerErr))
            {
                log.Write($"Installed version could not be verified under commit lock: {diskVerErr}");
                MarkPreCommitFailedAndClean(installDir, txDir, downloadDir, stageDir, handoffJournal, diskVerErr ?? "Unverifiable installed version.", fileOps);
                vm.SetError(UpdateInstallOutcome.FailedBeforeModification);
                return 1;
            }

            if (toVersion <= onDiskVersion)
            {
                log.Write($"Refusing downgrade or equal version under commit lock: target {toVersion} <= installed {onDiskVersion}.");
                MarkPreCommitFailedAndClean(installDir, txDir, downloadDir, stageDir, handoffJournal, "Target version is not newer than installed version.", fileOps);
                vm.SetError(UpdateInstallOutcome.FailedBeforeModification);
                return 1;
            }

            vm.SetInstalling(0);
            IProgress<double> installProgress = new Progress<double>(v => vm.SetInstalling(v));
            UpdateInstallResult installResult = await Task.Run(() =>
                installer.CommitAndVerify(
                    installDir,
                    plan.TransactionId,
                    onDiskVersion,
                    toVersion,
                    extracted.Manifest,
                    extracted.ManifestSha256,
                    extracted.ManifestSize,
                    extracted.TotalUncompressedBytes,
                    progress: p => installProgress.Report(p))).ConfigureAwait(true);

            fileOps.SafeDeleteDirectoryTree(txDir, downloadDir);

            if (installResult.Outcome == UpdateInstallOutcome.Succeeded)
            {
                log.Write($"Update to {toVersion} succeeded and all official files passed SHA-256 verification.");
                UpdateLocks.Release(ref commitGate);

                vm.SetFinished(plan.ReopenSettings);
                await Task.Delay(900, CancellationToken.None).ConfigureAwait(true);
                if (plan.ReopenSettings)
                {
                    LaunchSettingsWithCleanup(installDir, plan.TransactionId);
                }

                return 0;
            }

            if (installResult.Outcome == UpdateInstallOutcome.FailedBeforeModification)
            {
                MarkPreCommitFailedAndClean(installDir, txDir, downloadDir, stageDir, handoffJournal, installResult.Error ?? "Failed before modification.", fileOps);
            }

            log.Write($"Install ended with {installResult.Outcome}: {installResult.Error}");
            foreach (string detail in installResult.Details)
            {
                log.Write("  - " + detail);
            }

            vm.SetError(installResult.Outcome);
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Write("Update cancelled by user during a safe phase.");
            MarkPreCommitFailedAndClean(installDir, txDir, downloadDir, stageDir, handoffJournal, "Cancelled by user.", fileOps);
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or TimeoutException or InvalidOperationException or OperationCanceledException)
        {
            log.Write($"Update failed: {ex.Message}");
            bool safePreCommit = MarkPreCommitFailedAndClean(installDir, txDir, downloadDir, stageDir, handoffJournal, ex.Message, fileOps);
            vm.SetError(safePreCommit ? UpdateInstallOutcome.FailedBeforeModification : UpdateInstallOutcome.RecoveryIncomplete);
            return 1;
        }
        finally
        {
            UpdateLocks.Release(ref commitGate);
        }
    }

    private static async Task<bool> WaitForNauticToCloseGracefullyAsync(
        string installDir,
        UpdaterWindowViewModel vm,
        UpdaterLogWriter log,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.Add(CloseWaitTimeout);
        var lastAttemptPerWindow = new Dictionary<nint, DateTimeOffset>();
        bool shownWaiting = false;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool sessionRunning = UpdateLocks.IsHeldByAnotherProcess(UpdateLocks.SessionMutexName);
            VerifiedProcessScan scan = UpdaterWin32.ScanVerifiedProcessesInDirectory(
                installDir,
                NauticExecutables,
                Environment.ProcessId);

            if (!sessionRunning && scan.Processes.Count == 0 && !scan.HasInaccessibleMatchingProcess)
            {
                return true;
            }

            if (!shownWaiting)
            {
                shownWaiting = true;
                vm.SetWaitingForClose();
            }

            if (!sessionRunning)
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                foreach (VerifiedProcessInfo proc in scan.Processes)
                {
                    foreach (WindowInfo win in UpdaterWin32.ListEnabledVisibleTopLevel(proc.ProcessId))
                    {
                        if (lastAttemptPerWindow.TryGetValue(win.Handle, out DateTimeOffset prev)
                            && now - prev < TimeSpan.FromSeconds(2))
                        {
                            continue;
                        }

                        lastAttemptPerWindow[win.Handle] = now;
                        bool sent = UpdaterWin32.RequestGracefulCloseForVerifiedWindow(
                            proc,
                            win.Handle,
                            installDir,
                            NauticExecutables,
                            out int win32Error);
                        if (sent)
                        {
                            log.Write($"Sent verified WM_CLOSE to PID {proc.ProcessId} HWND 0x{win.Handle:X} ('{proc.ExecutablePath}').");
                        }
                        else if (win32Error != 0)
                        {
                            log.Write($"WM_CLOSE rejected for PID {proc.ProcessId} HWND 0x{win.Handle:X} (Win32 error {win32Error}).");
                        }
                    }
                }
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(true);
        }

        return false;
    }

    private UpdateInstaller CreateInstaller(Action<string> writeLog) =>
        new(
            trustedKeys: feedConfig.TrustedKeys,
            log: writeLog,
            fileOps: Win32UpdaterFileOperations.Instance);

    internal static bool TryReadInstalledDiskVersion(string installDir, out SemanticVersion version, out string? error)
    {
        version = default;
        error = null;
        try
        {
            string dll = Path.Combine(installDir, "System", "Nautic.dll");
            if (!File.Exists(dll) || UpdaterWin32.IsReparsePoint(dll) || !UpdaterWin32.IsRealPathConfinedToRoot(installDir, dll))
            {
                error = "Installed System\\Nautic.dll is missing or failed real-path verification.";
                return false;
            }

            using IDisposable guard = UpdaterWin32.GuardDirectory(installDir, Path.GetDirectoryName(dll)!);
            using FileStream lockedDll = Win32UpdaterFileOperations.Instance.OpenVerifiedFileStreamForRead(installDir, dll, FileShare.Read);
            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(dll);
            string? raw = fvi.ProductVersion ?? fvi.FileVersion;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "Installed System\\Nautic.dll does not expose a readable version.";
                return false;
            }

            int plus = raw.IndexOf('+', StringComparison.Ordinal);
            if (plus >= 0)
            {
                raw = raw[..plus];
            }

            string[] parts = raw.Split('.');
            if (parts.Length == 4 && parts[3] == "0")
            {
                raw = $"{parts[0]}.{parts[1]}.{parts[2]}";
            }

            if (!SemanticVersion.TryParse(raw, out version))
            {
                error = $"Installed System\\Nautic.dll version '{raw}' is not a valid semantic version.";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = $"Could not read installed version from System\\Nautic.dll: {ex.Message}";
            return false;
        }
    }

    private static void LaunchSettingsWithCleanup(string installDir, string? transactionId)
    {
        string settingsExe = Path.Combine(installDir, "Nautic Settings.exe");
        if (!File.Exists(settingsExe) || !UpdaterWin32.IsRealPathConfinedToRoot(installDir, settingsExe))
        {
            return;
        }

        try
        {
            using IDisposable guard = UpdaterWin32.GuardDirectory(installDir, installDir);
            using FileStream lockedExe = Win32UpdaterFileOperations.Instance.OpenVerifiedFileStreamForRead(installDir, settingsExe, FileShare.Read);
            var psi = new ProcessStartInfo(settingsExe)
            {
                UseShellExecute = false,
                WorkingDirectory = installDir,
            };
            if (!string.IsNullOrEmpty(transactionId))
            {
                psi.ArgumentList.Add(App.CleanupUpdaterSwitch);
                psi.ArgumentList.Add(transactionId);
                psi.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            }

            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
        }
    }

    internal static bool TryDeriveInstallDirectoryFromRunner(string runnerDirectory, out string? installDir, out string? error)
    {
        installDir = null;
        error = null;
        if (!UpdateJournal.TryGetNormalizedFullPath(runnerDirectory, out string fullRunner))
        {
            error = "Updater runner directory path is invalid.";
            return false;
        }

        if (!string.Equals(Path.GetFileName(fullRunner), UpdateInstaller.RunnerFolderName, StringComparison.OrdinalIgnoreCase))
        {
            error = "Updater is not running from a transaction runner directory.";
            return false;
        }

        string? txDir = Path.GetDirectoryName(fullRunner);
        if (string.IsNullOrEmpty(txDir) || !string.Equals(Path.GetFileName(txDir), UpdateInstaller.TransactionFolderName, StringComparison.OrdinalIgnoreCase))
        {
            error = "Updater transaction directory is invalid.";
            return false;
        }

        string? candidate = Path.GetDirectoryName(txDir);
        if (!string.IsNullOrEmpty(candidate) && UpdaterWin32.TryResolvePhysicalDirectory(candidate) is { } physical)
        {
            candidate = physical;
            txDir = UpdateInstaller.TransactionDirectory(candidate);
            fullRunner = UpdateInstaller.RunnerDirectory(candidate);
        }

        if (string.IsNullOrEmpty(candidate)
            || UpdaterWin32.IsReparsePoint(candidate)
            || UpdaterWin32.IsReparsePoint(txDir)
            || UpdaterWin32.IsReparsePoint(fullRunner)
            || !UpdaterWin32.IsRealPathConfinedToRoot(candidate, txDir)
            || !UpdaterWin32.IsRealPathConfinedToRoot(txDir, fullRunner))
        {
            error = "Installation directory is missing or unsafe.";
            return false;
        }

        installDir = candidate;
        return true;
    }

    private static bool MarkPreCommitFailedAndClean(
        string installDir,
        string txDir,
        string downloadDir,
        string stageDir,
        UpdateJournal handoffJournal,
        string errorMessage,
        Win32UpdaterFileOperations fileOps)
    {
        try
        {
            string journalPath = UpdateInstaller.JournalPath(installDir);
            if (UpdateJournal.TryLoadStrict(journalPath, installDir, out UpdateJournal? onDisk, out _, fileOps: fileOps)
                    != JournalLoadStatus.Valid
                || onDisk is null || !onDisk.IsPreCommit
                || !string.Equals(onDisk.TransactionId, handoffJournal.TransactionId, StringComparison.Ordinal))
            {
                return false;
            }

            fileOps.SafeDeleteDirectoryTree(txDir, downloadDir);
            fileOps.SafeDeleteDirectoryTree(txDir, stageDir);
            UpdateJournal.SaveDurable(
                UpdateInstaller.JournalPath(installDir),
                handoffJournal with
                {
                    Phase = UpdateTransactionPhase.Failed,
                    Error = errorMessage,
                    UpdatedUtc = DateTimeOffset.UtcNow,
                },
                fileOps);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static DataDirectories? TryResolveData(string installDir)
    {
        try
        {
            return DataDirectories.Resolve(installDir, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string PrepareLogPath(DataDirectories? data, string installDir) =>
        data?.UpdaterLog ?? Path.Combine(UpdateInstaller.TransactionDirectory(installDir), "updater.log");

    private static void OpenLog(string logPath)
    {
        if (!File.Exists(logPath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            string? dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true })?.Dispose();
            }
        }
    }

    private sealed class UpdaterLogWriter : IDisposable
    {
        private readonly StreamWriter? writer;

        public UpdaterLogWriter(string path)
        {
            try
            {
                writer = new StreamWriter(UpdaterWin32.OpenUpdaterLog(Path.GetDirectoryName(path)!, Path.GetFileName(path)))
                {
                    AutoFlush = true,
                };
                writer.WriteLine();
                writer.WriteLine($"=== Nautic Updater {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} ===");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                writer = null;
            }
        }

        public void Write(string message)
        {
            try
            {
                writer?.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] {message}");
            }
            catch (IOException)
            {
            }
        }

        public void Dispose() => writer?.Dispose();
    }
}
