using System.Security;
using System.Security.Cryptography;

namespace Nautic.Core.Updates;

public enum UpdateInstallOutcome
{
    Succeeded,
    FailedBeforeModification,
    RolledBackCleanly,
    RecoveryIncomplete,
    CompletedButJournalPersistFailed,
}

public enum TransactionStateKind
{
    None,
    Active,
    CompletedOrRolledBack,
    PreCommitLeftover,
    IncompleteRecoverable,
    CorruptOrAmbiguous,
}

public sealed record TransactionInspection(
    TransactionStateKind Kind,
    UpdateJournal? Journal,
    string? Reason);

public sealed record UpdateInstallResult(
    UpdateInstallOutcome Outcome,
    string? Error,
    IReadOnlyList<string> Details)
{
    public static UpdateInstallResult Ok() => new(UpdateInstallOutcome.Succeeded, null, []);

    public static UpdateInstallResult Untouched(string error) => new(UpdateInstallOutcome.FailedBeforeModification, error, []);

    public static UpdateInstallResult RolledBack(string error, IReadOnlyList<string>? details = null) =>
        new(UpdateInstallOutcome.RolledBackCleanly, error, details ?? []);

    public static UpdateInstallResult Incomplete(string error, IReadOnlyList<string> details) =>
        new(UpdateInstallOutcome.RecoveryIncomplete, error, details);

    public static UpdateInstallResult TerminalPersistFailed(string error) =>
        new(UpdateInstallOutcome.CompletedButJournalPersistFailed, error, []);
}

public sealed record PreflightResult(
    bool CanProceed,
    UpdateManifest? AuthenticatedInstalledManifest,
    IReadOnlyList<string> ObsoleteOfficialPaths,
    string? Error)
{
    public static PreflightResult Ok(UpdateManifest? authenticatedManifest, IReadOnlyList<string> obsoletePaths) =>
        new(true, authenticatedManifest, obsoletePaths, null);

    public static PreflightResult Fail(string error) => new(false, null, [], error);
}

public sealed class UpdateInstaller
{
    public const string TransactionFolderName = ".nautic-update";
    public const string RunnerFolderName = "runner";
    public const string StageFolderName = "stage";
    public const string BackupFolderName = "backup";
    public const string DownloadFolderName = "download";
    public const string TempFolderName = "tmp";
    public const string JournalFileName = "journal.json";
    public const string PlanFileName = "plan.json";
    private const long FreeSpaceMarginBytes = 16L * 1024 * 1024;

    private static readonly HashSet<string> KnownTransactionEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        RunnerFolderName,
        StageFolderName,
        BackupFolderName,
        DownloadFolderName,
        TempFolderName,
        JournalFileName,
        PlanFileName,
        "updater.log",
    };

    public static IEnumerable<ManifestFileEntry> RunnerFiles(UpdateManifest installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        return installed.Files
            .Where(static f => f.Path.StartsWith("System/", StringComparison.OrdinalIgnoreCase)
                && !f.Path.StartsWith("System/firmware/", StringComparison.OrdinalIgnoreCase))
            .Select(static f => f with { Path = f.Path["System/".Length..] });
    }

    private readonly IUpdaterFileOperations fileOps;
    private readonly Func<string, long?> getFreeSpaceBytes;
    private readonly IReadOnlyList<TrustedReleaseKey> trustedKeys;
    private readonly Action<string>? log;

    public UpdateInstaller(
        Func<string, bool>? isReparsePoint = null,
        Func<string, string, bool>? isRealPathConfined = null,
        Func<string, long?>? getFreeSpaceBytes = null,
        IReadOnlyList<TrustedReleaseKey>? trustedKeys = null,
        Action<string>? log = null,
        IUpdaterFileOperations? fileOps = null)
    {
        this.fileOps = fileOps ?? new ManagedUpdaterFileOperations(isReparsePoint, isRealPathConfined);
        this.getFreeSpaceBytes = getFreeSpaceBytes ?? DefaultGetFreeSpaceBytes;
        this.trustedKeys = trustedKeys ?? [];
        this.log = log;
    }

    public static bool DefaultIsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return false;
            }

            FileAttributes attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static long? DefaultGetFreeSpaceBytes(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static string TransactionDirectory(string installDirectory) =>
        Path.Combine(Path.GetFullPath(installDirectory), TransactionFolderName);

    public static string RunnerDirectory(string installDirectory) =>
        Path.Combine(TransactionDirectory(installDirectory), RunnerFolderName);

    public static string StageDirectory(string installDirectory) =>
        Path.Combine(TransactionDirectory(installDirectory), StageFolderName);

    public static string BackupDirectory(string installDirectory) =>
        Path.Combine(TransactionDirectory(installDirectory), BackupFolderName);

    public static string DownloadDirectory(string installDirectory) =>
        Path.Combine(TransactionDirectory(installDirectory), DownloadFolderName);

    public static string TempDirectory(string installDirectory) =>
        Path.Combine(TransactionDirectory(installDirectory), TempFolderName);

    public static string JournalPath(string installDirectory) =>
        Path.Combine(TransactionDirectory(installDirectory), JournalFileName);

    public static string PlanPath(string installDirectory) =>
        Path.Combine(TransactionDirectory(installDirectory), PlanFileName);

    public TransactionInspection InspectTransaction(string installDirectory, bool assumeMutexAlreadyHeldByCaller = false)
    {
        try
        {
            if (!UpdateJournal.TryGetNormalizedFullPath(installDirectory, out string fullInstall))
            {
                return new TransactionInspection(TransactionStateKind.CorruptOrAmbiguous, null, "Installation directory path is invalid.");
            }

            if (!assumeMutexAlreadyHeldByCaller)
            {
                if (!UpdateLocks.TryGetUpdateMutexName(fullInstall, out string? mutexName) || mutexName is null)
                {
                    return new TransactionInspection(TransactionStateKind.CorruptOrAmbiguous, null, "Could not verify real installation identity for shared lock.");
                }

                if (UpdateLocks.IsHeldByAnotherProcess(mutexName))
                {
                    return new TransactionInspection(TransactionStateKind.Active, null, "Another update or recovery operation is currently running.");
                }
            }

            string txDir = TransactionDirectory(fullInstall);
            IDisposable? txGuard;
            try
            {
                txGuard = fileOps.GuardDirectory(fullInstall, txDir);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new TransactionInspection(TransactionStateKind.None, null, null);
            }

            using var heldTransaction = txGuard;
            if (fileOps.IsReparsePoint(txDir) || !fileOps.IsRealPathConfined(fullInstall, txDir))
            {
                return new TransactionInspection(TransactionStateKind.CorruptOrAmbiguous, null, "Transaction directory is a symbolic link or outside the installation.");
            }

            string[] topEntries = Directory.GetFileSystemEntries(txDir);
            foreach (string entry in topEntries)
            {
                string name = Path.GetFileName(entry);
                if (!KnownTransactionEntries.Contains(name))
                {
                    return new TransactionInspection(
                        TransactionStateKind.CorruptOrAmbiguous,
                        null,
                        $"Transaction directory contains unrecognized entry '{name}'; preserving all files.");
                }
            }

            string backupDir = BackupDirectory(fullInstall);
            if (!TryEnumerateBackupFiles(txDir, backupDir, out List<string> backupRelFiles, out string? backupEnumError))
            {
                return new TransactionInspection(TransactionStateKind.CorruptOrAmbiguous, null, backupEnumError ?? "Backup directory is inaccessible or unsafe.");
            }

            string journalPath = JournalPath(fullInstall);
            if (File.Exists(journalPath) && (fileOps.IsReparsePoint(journalPath) || !fileOps.IsRealPathConfined(txDir, journalPath)))
            {
                return new TransactionInspection(TransactionStateKind.CorruptOrAmbiguous, null, "Transaction journal is a symbolic link or outside transaction directory.");
            }

            JournalLoadStatus status = UpdateJournal.TryLoadStrict(journalPath, fullInstall, out UpdateJournal? journal, out string? error, trustedKeys, fileOps);
            switch (status)
            {
                case JournalLoadStatus.Corrupt:
                    return new TransactionInspection(TransactionStateKind.CorruptOrAmbiguous, null, error ?? "Transaction journal is unreadable or tampered.");

                case JournalLoadStatus.NotFound:
                    if (topEntries.Length > 0)
                    {
                        return new TransactionInspection(
                            TransactionStateKind.CorruptOrAmbiguous,
                            null,
                            "Transaction directory contains files without a valid journal; preserving all recovery material.");
                    }

                    return new TransactionInspection(TransactionStateKind.PreCommitLeftover, null, null);

                case JournalLoadStatus.Valid when journal is not null:
                    if (backupRelFiles.Count > 0)
                    {
                        var declaredOriginals = journal.OriginalFiles.ToDictionary(static f => f.Path, StringComparer.OrdinalIgnoreCase);
                        foreach (string bakRel in backupRelFiles)
                        {
                            if (!declaredOriginals.TryGetValue(bakRel, out JournalFileRecord? record)
                            || InspectFile(backupDir, bakRel, record.Size, record.Sha256) != FileEvidence.Matches)
                            {
                                return new TransactionInspection(
                                    TransactionStateKind.CorruptOrAmbiguous,
                                    journal,
                                    $"Backup file '{bakRel}' is undeclared or does not match the authenticated original.");
                            }
                        }
                    }

                    if (journal.IsIncomplete)
                    {
                        return new TransactionInspection(TransactionStateKind.IncompleteRecoverable, journal, journal.Error);
                    }

                    if (journal.IsTerminalClean)
                    {
                        if (!VerifyTerminalStateOnDisk(fullInstall, journal, out string? terminalErr))
                        {
                            return new TransactionInspection(
                                TransactionStateKind.CorruptOrAmbiguous,
                                journal,
                                terminalErr ?? "Declared terminal journal state does not match files on disk; preserving backups.");
                        }

                        return new TransactionInspection(TransactionStateKind.CompletedOrRolledBack, journal, null);
                    }

                    if (backupRelFiles.Count > 0)
                    {
                        return new TransactionInspection(TransactionStateKind.CorruptOrAmbiguous, journal, "Backup directory contains files alongside a pre-commit journal.");
                    }

                    return new TransactionInspection(TransactionStateKind.PreCommitLeftover, journal, null);

                default:
                    return new TransactionInspection(TransactionStateKind.CorruptOrAmbiguous, null, "Unknown transaction state.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException or SecurityException or InvalidOperationException)
        {
            return new TransactionInspection(TransactionStateKind.CorruptOrAmbiguous, null, $"Could not safely inspect transaction state: {ex.Message}");
        }
    }

    public TransactionInspection InspectForLaunch(string installDirectory)
    {
        if (IsCertainlyAbsent(TransactionDirectory(installDirectory)))
        {
            return new TransactionInspection(TransactionStateKind.None, null, null);
        }

        TransactionInspection state = InspectTransaction(installDirectory);
        return state.Kind == TransactionStateKind.CorruptOrAmbiguous && IsCertainlyAbsent(BackupDirectory(installDirectory))
            ? new TransactionInspection(TransactionStateKind.PreCommitLeftover, null, state.Reason)
            : state;
    }

    private static bool IsCertainlyAbsent(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public string StageRunnerCopy(string installDirectory, UpdateManifest installedManifest, bool assumeMutexAlreadyHeldByCaller = false)
    {
        string fullInstall = Path.GetFullPath(installDirectory);
        ValidateAncestorsForReparsePoints(fullInstall);

        TransactionInspection state = InspectTransaction(fullInstall, assumeMutexAlreadyHeldByCaller);
        if (state.Kind is TransactionStateKind.Active or TransactionStateKind.IncompleteRecoverable or TransactionStateKind.CorruptOrAmbiguous)
        {
            throw new InvalidOperationException(state.Reason ?? "A pending or damaged update transaction exists; refusing to start a new update.");
        }

        string systemDir = Path.Combine(fullInstall, "System");
        if (!Directory.Exists(systemDir) || fileOps.IsReparsePoint(systemDir) || !fileOps.IsRealPathConfined(fullInstall, systemDir))
        {
            throw new InvalidOperationException("System directory is missing or unsafe.");
        }

        string txDir = TransactionDirectory(fullInstall);
        string tmpDir = TempDirectory(fullInstall);
        fileOps.EnsureConfinedDirectory(fullInstall, txDir);
        fileOps.EnsureConfinedDirectory(txDir, tmpDir);

        string runnerDir = RunnerDirectory(fullInstall);
        try
        {
            _ = File.GetAttributes(runnerDir);
            throw new InvalidOperationException("Runner directory already exists; preserving previous work.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
        }

        fileOps.EnsureConfinedDirectory(txDir, runnerDir);

        foreach (ManifestFileEntry expected in RunnerFiles(installedManifest))
        {
            string rel = expected.Path;
            string src = UpdateManifest.ToFullPath(systemDir, rel);
            if (!File.Exists(src) || HasUnsafeIntermediateOrLeafReparsePoint(systemDir, rel) || !fileOps.IsRealPathConfined(systemDir, src))
            {
                throw new FileNotFoundException($"Required updater runtime file is missing or unsafe: '{rel}'.", src);
            }

            string dst = UpdateManifest.ToFullPath(runnerDir, rel);
            string dstDir = Path.GetDirectoryName(dst)!;
            string dstLeaf = Path.GetFileName(dst);
            EnsureSafeParentDirectories(runnerDir, rel);
            fileOps.CopyVerifiedAndPublish(
                systemDir,
                src,
                runnerDir,
                dstDir,
                dstLeaf,
                txDir,
                tmpDir,
                replaceIfExists: false,
                expectedSize: expected.Size,
                expectedSha256: expected.Sha256);
        }

        string runnerExe = Path.Combine(runnerDir, "Nautic Updater.exe");
        if (fileOps.IsReparsePoint(runnerExe) || !fileOps.IsRealPathConfined(runnerDir, runnerExe))
        {
            throw new InvalidOperationException("Runner executable failed real-path verification.");
        }

        return runnerExe;
    }

    public PreflightResult ValidatePreflight(
        string installDirectory,
        SemanticVersion installedVersion,
        UpdateManifest newManifest,
        long totalNewBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);
        ArgumentNullException.ThrowIfNull(newManifest);

        string fullInstall = Path.GetFullPath(installDirectory);
        if (!Directory.Exists(fullInstall))
        {
            return PreflightResult.Fail("Installation directory does not exist.");
        }

        if (HasReparsePointInChain(fullInstall))
        {
            return PreflightResult.Fail("Installation path contains a symbolic link or junction.");
        }

        string systemDir = Path.Combine(fullInstall, "System");
        if (Directory.Exists(systemDir) && (fileOps.IsReparsePoint(systemDir) || !fileOps.IsRealPathConfined(fullInstall, systemDir)))
        {
            return PreflightResult.Fail("System directory is a symbolic link or outside the installation.");
        }

        long requiredBytes = (totalNewBytes * 3L) + FreeSpaceMarginBytes;
        long? available = getFreeSpaceBytes(fullInstall);
        if (available is { } free && free < requiredBytes)
        {
            return PreflightResult.Fail($"Not enough disk space to install the update (need {requiredBytes / (1024 * 1024)} MB free).");
        }

        if (!SemanticVersion.TryParse(newManifest.Version, out SemanticVersion targetVersion)
            || targetVersion <= installedVersion || !newManifest.IsAuthenticatedFor(targetVersion, trustedKeys))
        {
            return PreflightResult.Fail("Target manifest failed authentication or version verification.");
        }

        if (!TryLoadAuthenticatedInstalledManifest(fullInstall, installedVersion, out UpdateManifest? authenticatedInstalled, out string? manifestErr)
            || authenticatedInstalled is null)
        {
            return PreflightResult.Fail(manifestErr ?? "Installed manifest failed authentication.");
        }

        var originalPaths = authenticatedInstalled.Files.Select(static f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestFileEntry old in authenticatedInstalled.Files.Append(authenticatedInstalled.GetManifestFileEntry()))
        {
            if (InspectFile(fullInstall, old) != FileEvidence.Matches)
            {
                return PreflightResult.Fail($"Installed file '{old.Path}' is missing, modified or could not be verified.");
            }
        }

        var newPaths = newManifest.Files.Select(static f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestFileEntry next in newManifest.Files)
        {
            if (!originalPaths.Contains(next.Path) && InspectFile(fullInstall, next) != FileEvidence.Absent)
            {
                return PreflightResult.Fail($"Unexpected or inaccessible file at new path '{next.Path}'; refusing to overwrite.");
            }
        }

        var obsolete = authenticatedInstalled.Files.Where(f => !newPaths.Contains(f.Path)).Select(static f => f.Path).ToArray();
        return PreflightResult.Ok(authenticatedInstalled, obsolete);
    }

    public UpdateInstallResult CommitAndVerify(
        string installDirectory,
        string transactionId,
        SemanticVersion fromVersion,
        SemanticVersion toVersion,
        UpdateManifest newManifest,
        string newManifestSha256,
        long newManifestSize,
        long totalNewBytes,
        Action<double>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(transactionId);
        ArgumentNullException.ThrowIfNull(newManifest);

        string fullInstall = Path.GetFullPath(installDirectory);
        string txDir = TransactionDirectory(fullInstall);
        using IDisposable? transactionGuard = fileOps.GuardDirectory(fullInstall, txDir);
        string stageDir = StageDirectory(fullInstall);
        string backupDir = BackupDirectory(fullInstall);
        string tmpDir = TempDirectory(fullInstall);
        string journalPath = JournalPath(fullInstall);
        string runnerDir = RunnerDirectory(fullInstall);

        if (toVersion <= fromVersion)
        {
            return UpdateInstallResult.Untouched($"Refusing downgrade or equal version ({fromVersion} -> {toVersion}).");
        }

        TransactionInspection inspection = InspectTransaction(fullInstall, assumeMutexAlreadyHeldByCaller: true);
        if (inspection.Kind is TransactionStateKind.IncompleteRecoverable or TransactionStateKind.CorruptOrAmbiguous)
        {
            return UpdateInstallResult.Untouched(inspection.Reason ?? "Cannot start commit over an incomplete or damaged transaction.");
        }

        if (Directory.Exists(backupDir) && Directory.EnumerateFileSystemEntries(backupDir).Any())
        {
            return UpdateInstallResult.Untouched("Existing backup directory is not empty; refusing to overwrite prior recovery material.");
        }

        if (!Directory.Exists(stageDir) || fileOps.IsReparsePoint(stageDir) || !fileOps.IsRealPathConfined(txDir, stageDir))
        {
            return UpdateInstallResult.Untouched("Staged update directory is missing or unsafe.");
        }

        PreflightResult preflight = ValidatePreflight(fullInstall, fromVersion, newManifest, totalNewBytes);
        if (!preflight.CanProceed)
        {
            return UpdateInstallResult.Untouched(preflight.Error ?? "Final preflight check under commit lock failed.");
        }

        ManifestFileEntry targetMetadata = newManifest.GetManifestFileEntry();
        if (!newManifest.IsAuthenticatedFor(toVersion, trustedKeys)
            || targetMetadata.Size != newManifestSize
            || !string.Equals(targetMetadata.Sha256, newManifestSha256, StringComparison.OrdinalIgnoreCase))
        {
            return UpdateInstallResult.Untouched("Staged manifest bytes do not match the authenticated target manifest.");
        }

        UpdateManifest originalManifest = preflight.AuthenticatedInstalledManifest!;
        var allNewFiles = newManifest.Files.Append(targetMetadata).ToList();
        var originalFiles = originalManifest.Files.Append(originalManifest.GetManifestFileEntry())
            .Select(static entry => new JournalFileRecord(entry.Path, entry.Sha256, entry.Size, ExistedBefore: true))
            .ToList();
        var filesToBackUp = originalFiles.Select(static f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plannedNewFiles = allNewFiles
            .Select(entry => new JournalFileRecord(entry.Path, entry.Sha256, entry.Size, filesToBackUp.Contains(entry.Path)))
            .ToList();
        var retiredPaths = preflight.ObsoleteOfficialPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plannedRetiredFiles = originalFiles.Where(f => retiredPaths.Contains(f.Path)).ToList();

        var backedUp = new List<string>();
        var placed = new List<string>();
        var retired = new List<string>();
        var pending = new List<string>(originalFiles.Select(p => $"backup:{p.Path}"))
            .Concat(allNewFiles.Select(f => $"place:{f.Path}"))
            .Concat(allNewFiles.Select(f => $"verify:{f.Path}"))
            .ToList();

        DateTimeOffset started = DateTimeOffset.UtcNow;
        var journal = new UpdateJournal
        {
            TransactionId = transactionId,
            InstallDirectory = fullInstall,
            RunnerDirectory = runnerDir,
            FromVersion = fromVersion.ToString(),
            ToVersion = toVersion.ToString(),
            Phase = UpdateTransactionPhase.BackingUp,
            OriginalFiles = originalFiles,
            PlannedNewFiles = plannedNewFiles,
            PlannedRetiredFiles = plannedRetiredFiles,
            BackedUpFiles = backedUp,
            PlacedFiles = placed,
            RetiredFiles = retired,
            PendingOperations = pending,
            TargetManifest = newManifest,
            OriginalManifest = preflight.AuthenticatedInstalledManifest,
            StartedUtc = started,
            UpdatedUtc = started,
        };

        if (!UpdateJournal.ValidateStructure(journal, fullInstall, out string? selfCheckErr, trustedKeys))
        {
            return UpdateInstallResult.Untouched(selfCheckErr ?? "Prepared transaction journal failed coherence validation.");
        }

        fileOps.EnsureConfinedDirectory(txDir, backupDir);
        fileOps.EnsureConfinedDirectory(txDir, tmpDir);

        UpdateJournal.SaveDurable(journalPath, journal, fileOps);

        int totalSteps = Math.Max(1, originalFiles.Count + allNewFiles.Count + allNewFiles.Count);
        int doneSteps = 0;

        try
        {
            foreach (JournalFileRecord orig in originalFiles)
            {
                if (!UpdateManifest.TryConfinePath(fullInstall, orig.Path, allowManifestItself: true, out string src)
                    || !UpdateManifest.TryConfinePath(backupDir, orig.Path, allowManifestItself: true, out string dst))
                {
                    throw new IOException($"Path confinement failed for backup '{orig.Path}'.");
                }

                if (HasUnsafeIntermediateOrLeafReparsePoint(fullInstall, orig.Path) || !fileOps.IsRealPathConfined(fullInstall, src))
                {
                    throw new IOException($"Source file '{orig.Path}' failed real-path check before backup.");
                }

                EnsureSafeParentDirectories(backupDir, orig.Path);
                string dstDir = Path.GetDirectoryName(dst)!;
                string dstLeaf = Path.GetFileName(dst);
                fileOps.MoveVerifiedFile(
                    fullInstall,
                    src,
                    backupDir,
                    dstDir,
                    dstLeaf,
                    replaceIfExists: false,
                    expectedSize: orig.Size,
                    expectedSha256: orig.Sha256);

                backedUp.Add(orig.Path);
                if (plannedRetiredFiles.Any(r => string.Equals(r.Path, orig.Path, StringComparison.OrdinalIgnoreCase)))
                {
                    retired.Add(orig.Path);
                }

                pending.Remove($"backup:{orig.Path}");
                journal = journal with
                {
                    BackedUpFiles = [.. backedUp],
                    RetiredFiles = [.. retired],
                    PendingOperations = [.. pending],
                    UpdatedUtc = DateTimeOffset.UtcNow,
                };
                UpdateJournal.SaveDurable(journalPath, journal, fileOps);
                doneSteps++;
                progress?.Invoke((double)doneSteps / totalSteps);
            }

            journal = journal with { Phase = UpdateTransactionPhase.Committing, UpdatedUtc = DateTimeOffset.UtcNow };
            UpdateJournal.SaveDurable(journalPath, journal, fileOps);

            foreach (ManifestFileEntry next in allNewFiles)
            {
                if (!UpdateManifest.TryConfinePath(stageDir, next.Path, allowManifestItself: true, out string src)
                    || !UpdateManifest.TryConfinePath(fullInstall, next.Path, allowManifestItself: true, out string dst))
                {
                    throw new IOException($"Path confinement failed for commit '{next.Path}'.");
                }

                if (!File.Exists(src) || HasUnsafeIntermediateOrLeafReparsePoint(stageDir, next.Path) || !fileOps.IsRealPathConfined(stageDir, src))
                {
                    throw new IOException($"Staged file '{next.Path}' is missing or failed real-path verification.");
                }

                if (HasUnsafeIntermediateOrLeafReparsePoint(fullInstall, next.Path))
                {
                    throw new IOException($"Destination path '{next.Path}' contains a symbolic link or junction.");
                }

                EnsureSafeParentDirectories(fullInstall, next.Path);
                string dstDir = Path.GetDirectoryName(dst)!;
                string dstLeaf = Path.GetFileName(dst);
                fileOps.CopyVerifiedAndPublish(
                    stageDir,
                    src,
                    fullInstall,
                    dstDir,
                    dstLeaf,
                    txDir,
                    tmpDir,
                    replaceIfExists: false,
                    expectedSize: next.Size,
                    expectedSha256: next.Sha256);

                placed.Add(next.Path);
                pending.Remove($"place:{next.Path}");
                journal = journal with
                {
                    PlacedFiles = [.. placed],
                    PendingOperations = [.. pending],
                    UpdatedUtc = DateTimeOffset.UtcNow,
                };
                UpdateJournal.SaveDurable(journalPath, journal, fileOps);
                doneSteps++;
                progress?.Invoke((double)doneSteps / totalSteps);
            }

            journal = journal with { Phase = UpdateTransactionPhase.Verifying, UpdatedUtc = DateTimeOffset.UtcNow };
            UpdateJournal.SaveDurable(journalPath, journal, fileOps);

            foreach (ManifestFileEntry expected in allNewFiles)
            {
                if (!UpdateManifest.TryConfinePath(fullInstall, expected.Path, allowManifestItself: true, out string installedPath))
                {
                    throw new IOException($"Path confinement failed for verification '{expected.Path}'.");
                }

                if (!File.Exists(installedPath)
                    || HasUnsafeIntermediateOrLeafReparsePoint(fullInstall, expected.Path)
                    || !VerifiedFileMatchesIntegrity(fullInstall, installedPath, expected.Size, expected.Sha256))
                {
                    throw new IOException($"Post-install verification failed for '{expected.Path}'.");
                }

                pending.Remove($"verify:{expected.Path}");
                doneSteps++;
                progress?.Invoke((double)doneSteps / totalSteps);
            }

            PruneRetiredParentDirectories(fullInstall, retired);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            log?.Invoke($"Update failed during {journal.Phase}: {ex.Message}");
            return RollbackFromJournal(fullInstall, journal, ex.Message);
        }

        try
        {
            journal = journal with
            {
                Phase = UpdateTransactionPhase.Completed,
                PendingOperations = [],
                UpdatedUtc = DateTimeOffset.UtcNow,
            };
            UpdateJournal.SaveDurable(journalPath, journal, fileOps);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Installation verified, but persisting Completed journal failed; backups preserved: {ex.Message}");
            return UpdateInstallResult.TerminalPersistFailed(ex.Message);
        }

        if (!TryCleanVerifiedTerminalArtifacts(fullInstall))
        {
            return UpdateInstallResult.TerminalPersistFailed("Terminal cleanup could not be verified or completed; recovery material retained.");
        }

        progress?.Invoke(1.0);
        return UpdateInstallResult.Ok();
    }

    public UpdateInstallResult RecoverInterruptedTransaction(string installDirectory, bool assumeMutexAlreadyHeldByCaller = false)
    {
        string fullInstall = Path.GetFullPath(installDirectory);
        TransactionInspection state = InspectTransaction(fullInstall, assumeMutexAlreadyHeldByCaller);

        return state.Kind switch
        {
            TransactionStateKind.None or TransactionStateKind.CompletedOrRolledBack or TransactionStateKind.PreCommitLeftover =>
                UpdateInstallResult.Ok(),
            TransactionStateKind.Active =>
                UpdateInstallResult.Untouched(state.Reason ?? "Another update operation is currently active."),
            TransactionStateKind.CorruptOrAmbiguous =>
                UpdateInstallResult.Incomplete(
                    state.Reason ?? "Transaction journal is unreadable or invalid; recovery material preserved.",
                    [state.Reason ?? "Journal validation failed."]),
            TransactionStateKind.IncompleteRecoverable when state.Journal is not null =>
                RollbackFromJournal(fullInstall, state.Journal, state.Journal.Error ?? "Previous update was interrupted before completion."),
            _ => UpdateInstallResult.Incomplete("Unknown transaction state.", []),
        };
    }

    public static bool TryCleanupCompletedTransaction(
        string installDirectory,
        string? expectedTransactionId = null,
        Func<string, bool>? isReparsePoint = null,
        Func<string, string, bool>? isRealPathConfined = null,
        IReadOnlyList<TrustedReleaseKey>? trustedKeys = null,
        IUpdaterFileOperations? fileOps = null)
    {
        if (!UpdateJournal.TryGetNormalizedFullPath(installDirectory, out string fullInstall))
        {
            return false;
        }

        Mutex? updateMutex = UpdateLocks.TryAcquireUpdateMutex(fullInstall);
        if (updateMutex is null)
        {
            return false;
        }

        try
        {
            string txDir = TransactionDirectory(fullInstall);
            IUpdaterFileOperations ops = fileOps ?? new ManagedUpdaterFileOperations(isReparsePoint, isRealPathConfined);
            using IDisposable? installationGuard = ops.GuardDirectory(fullInstall, fullInstall);
            var installer = new UpdateInstaller(isReparsePoint, isRealPathConfined, trustedKeys: trustedKeys, fileOps: ops);
            TransactionInspection state = installer.InspectTransaction(fullInstall, assumeMutexAlreadyHeldByCaller: true);
            if (state.Kind == TransactionStateKind.None)
            {
                return true;
            }

            bool canClean = state.Kind == TransactionStateKind.CompletedOrRolledBack
                || (state.Kind == TransactionStateKind.PreCommitLeftover
                    && (state.Journal is null || state.Journal.Phase == UpdateTransactionPhase.Failed));

            if (!canClean)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(expectedTransactionId)
                && state.Journal is not null
                && !string.Equals(state.Journal.TransactionId, expectedTransactionId, StringComparison.Ordinal))
            {
                return false;
            }

            if (state.Journal is null)
            {
                return ops.SafeDeleteEmptyDirectory(fullInstall, txDir);
            }

            return installer.TryCleanTransactionDirectory(fullInstall, txDir, state.Journal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            UpdateLocks.Release(ref updateMutex);
        }
    }

    public bool TryDiscardAbandonedPreparation(string installDirectory)
    {
        if (!UpdateJournal.TryGetNormalizedFullPath(installDirectory, out string fullInstall))
        {
            return false;
        }

        string txDir = TransactionDirectory(fullInstall);
        try
        {
            TransactionInspection state = InspectTransaction(fullInstall, assumeMutexAlreadyHeldByCaller: true);
            if (state.Kind == TransactionStateKind.None)
            {
                return true;
            }

            if (state.Kind is not (TransactionStateKind.PreCommitLeftover or TransactionStateKind.CorruptOrAmbiguous)
                || state.Journal is { IsPreCommit: false })
            {
                return false;
            }

            using (fileOps.GuardDirectory(fullInstall, txDir))
            {
                string runnerDir = RunnerDirectory(fullInstall);
                string tempDir = TempDirectory(fullInstall);
                string backupDir = BackupDirectory(fullInstall);
                if (Directory.EnumerateFileSystemEntries(txDir).Any(path => !KnownTransactionEntries.Contains(Path.GetFileName(path)))
                    || !TryEnumerateBackupFiles(txDir, backupDir, out List<string> backups, out _)
                    || backups.Count > 0
                    || !TryEnumerateBackupFiles(txDir, runnerDir, out List<string> runnerFiles, out _)
                    || (runnerFiles.Count > 0 && !AreRunnerFilesOfInstalledVersion(fullInstall, runnerFiles))
                    || !TryEnumerateBackupFiles(txDir, tempDir, out List<string> tempFiles, out _)
                    || tempFiles.Any(static f => !f.StartsWith("nautic-", StringComparison.OrdinalIgnoreCase)
                        || !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                foreach (string directory in new[] { DownloadDirectory(fullInstall), StageDirectory(fullInstall), tempDir, runnerDir, backupDir })
                {
                    if (!fileOps.SafeDeleteDirectoryTree(txDir, directory))
                    {
                        return false;
                    }
                }

                foreach (string name in new[] { PlanFileName, "updater.log", JournalFileName })
                {
                    string path = Path.Combine(txDir, name);
                    if (!IsCertainlyAbsent(path) && !fileOps.DeleteVerifiedFile(txDir, path, expectedSize: null, expectedSha256: null))
                    {
                        return false;
                    }
                }
            }

            return fileOps.SafeDeleteEmptyDirectory(fullInstall, txDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            log?.Invoke($"An abandoned update could not be removed: {ex.Message}");
            return false;
        }
    }

    private bool AreRunnerFilesOfInstalledVersion(string fullInstall, List<string> names) =>
        UpdateManifest.TryLoad(UpdateManifest.ToFullPath(fullInstall, UpdateManifest.RelativePath), out UpdateManifest? listed, out _)
        && listed is not null
        && SemanticVersion.TryParse(listed.Version, out SemanticVersion version)
        && TryLoadAuthenticatedInstalledManifest(fullInstall, version, out UpdateManifest? installed, out _)
        && installed is not null
        && !names.Except(RunnerFiles(installed).Select(static f => f.Path), StringComparer.OrdinalIgnoreCase).Any();

    private UpdateInstallResult RollbackFromJournal(string fullInstall, UpdateJournal journal, string triggerError)
    {
        string txDir = TransactionDirectory(fullInstall);
        using IDisposable? transactionGuard = fileOps.GuardDirectory(fullInstall, txDir);
        string journalPath = JournalPath(fullInstall);
        string backupDir = BackupDirectory(fullInstall);
        string stageDir = StageDirectory(fullInstall);
        string tmpDir = TempDirectory(fullInstall);
        var problems = new List<string>();

        if (!UpdateJournal.ValidateStructure(journal, fullInstall, out string? journalError, trustedKeys))
        {
            log?.Invoke($"Refusing rollback on invalid journal: {journalError}");
            return UpdateInstallResult.Incomplete(journalError ?? "Journal is invalid.", [journalError ?? "Journal validation failed."]);
        }

        if (fileOps.IsReparsePoint(txDir) || !fileOps.IsRealPathConfined(fullInstall, txDir))
        {
            return UpdateInstallResult.Incomplete("Transaction directory failed real-path check.", ["Transaction directory is unsafe."]);
        }

        if (!TryEnumerateBackupFiles(txDir, backupDir, out List<string> backupRelFiles, out string? bakErr))
        {
            return UpdateInstallResult.Incomplete(bakErr ?? "Backup directory failed verification.", [bakErr ?? "Backup directory is unsafe."]);
        }

        var declaredOriginals = journal.OriginalFiles.ToDictionary(static f => f.Path, StringComparer.OrdinalIgnoreCase);
        foreach (string bakRel in backupRelFiles)
        {
            if (!declaredOriginals.TryGetValue(bakRel, out JournalFileRecord? record)
                            || InspectFile(backupDir, bakRel, record.Size, record.Sha256) != FileEvidence.Matches)
            {
                return UpdateInstallResult.Incomplete(
                    $"Backup file '{bakRel}' is undeclared or modified; halting recovery and preserving all files.",
                    [$"Unverified backup entry '{bakRel}'."]);
            }
        }

        log?.Invoke($"Starting idempotent rollback for transaction {journal.TransactionId}: {triggerError}");
        journal = journal with
        {
            Phase = UpdateTransactionPhase.RollingBack,
            Error = triggerError,
            UpdatedUtc = DateTimeOffset.UtcNow,
        };
        TrySaveJournalDurable(journalPath, journal);

        var plannedByPath = journal.PlannedNewFiles.ToDictionary(static f => f.Path, StringComparer.OrdinalIgnoreCase);

        foreach (JournalFileRecord planned in journal.PlannedNewFiles)
        {
            if (planned.ExistedBefore)
            {
                continue;
            }

            if (!UpdateManifest.TryConfinePath(fullInstall, planned.Path, allowManifestItself: true, out string target))
            {
                problems.Add($"Unauthorized newly planned path '{planned.Path}'.");
                break;
            }

            if (InspectFile(fullInstall, planned.Path, planned.Size, planned.Sha256) == FileEvidence.Absent)
            {
                continue;
            }

            if (HasUnsafeIntermediateOrLeafReparsePoint(fullInstall, planned.Path) || !fileOps.IsRealPathConfined(fullInstall, target))
            {
                problems.Add($"Refused to remove unsafe path '{planned.Path}'.");
                break;
            }

            try
            {
                bool deleted = fileOps.DeleteVerifiedFile(fullInstall, target, planned.Size, planned.Sha256);
                if (!deleted)
                {
                    problems.Add($"Discrepant content at newly added path '{planned.Path}'; preserved without deleting.");
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"Could not remove newly added file '{planned.Path}': {ex.Message}");
                break;
            }
        }

        foreach (JournalFileRecord orig in problems.Count == 0 ? journal.OriginalFiles : [])
        {
            if (!UpdateManifest.TryConfinePath(fullInstall, orig.Path, allowManifestItself: true, out string origFile)
                || !UpdateManifest.TryConfinePath(backupDir, orig.Path, allowManifestItself: true, out string bakFile))
            {
                problems.Add($"Unauthorized original path '{orig.Path}'.");
                continue;
            }

            if (HasUnsafeIntermediateOrLeafReparsePoint(fullInstall, orig.Path))
            {
                problems.Add($"Original destination '{orig.Path}' contains a symbolic link or junction.");
                continue;
            }

            FileEvidence destination = InspectFile(fullInstall, orig.Path, orig.Size, orig.Sha256);
            if (destination == FileEvidence.Matches)
            {
                continue;
            }

            JournalFileRecord? placedFile = null;
            if (destination != FileEvidence.Absent
                && (destination != FileEvidence.Different || !plannedByPath.TryGetValue(orig.Path, out placedFile)))
            {
                problems.Add($"Discrepant or inaccessible destination '{orig.Path}'; preserved.");
                break;
            }

            if (!File.Exists(bakFile)
                || HasUnsafeIntermediateOrLeafReparsePoint(backupDir, orig.Path)
                || !VerifiedFileMatchesIntegrity(backupDir, bakFile, orig.Size, orig.Sha256))
            {
                problems.Add($"Backup file is missing, unsafe or failed SHA-256 verification for '{orig.Path}'.");
                continue;
            }

            try
            {
                EnsureSafeParentDirectories(fullInstall, orig.Path);
                if (placedFile is not null
                    && !fileOps.DeleteVerifiedFile(fullInstall, origFile, placedFile.Size, placedFile.Sha256))
                {
                    problems.Add($"Discrepant destination '{orig.Path}'; preserved without overwriting.");
                    break;
                }

                string dstDir = Path.GetDirectoryName(origFile)!;
                string dstLeaf = Path.GetFileName(origFile);
                fileOps.CopyVerifiedAndPublish(
                    backupDir,
                    bakFile,
                    fullInstall,
                    dstDir,
                    dstLeaf,
                    txDir,
                    tmpDir,
                    replaceIfExists: false,
                    expectedSize: orig.Size,
                    expectedSha256: orig.Sha256);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"Could not restore '{orig.Path}': {ex.Message}");
                break;
            }
        }

        if (!VerifyTerminalStateOnDisk(fullInstall, journal with { Phase = UpdateTransactionPhase.RolledBack }, out string? terminalError))
        {
            problems.Add(terminalError!);
        }

        if (problems.Count == 0)
        {
            try
            {
                journal = journal with
                {
                    Phase = UpdateTransactionPhase.RolledBack,
                    PendingOperations = [],
                    UpdatedUtc = DateTimeOffset.UtcNow,
                };
                UpdateJournal.SaveDurable(journalPath, journal, fileOps);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"Rollback verified, but persisting RolledBack journal failed; backups preserved: {ex.Message}");
                return UpdateInstallResult.Incomplete(triggerError, [$"Could not persist RolledBack state: {ex.Message}"]);
            }

            if (!TryCleanVerifiedTerminalArtifacts(fullInstall))
            {
                return UpdateInstallResult.Incomplete(triggerError, ["Terminal cleanup could not be verified or completed; recovery material retained."]);
            }

            return UpdateInstallResult.RolledBack(triggerError);
        }

        journal = journal with
        {
            Phase = UpdateTransactionPhase.RecoveryIncomplete,
            Error = triggerError,
            UpdatedUtc = DateTimeOffset.UtcNow,
        };
        TrySaveJournalDurable(journalPath, journal);
        return UpdateInstallResult.Incomplete(triggerError, problems);
    }

    public bool TryLoadAuthenticatedInstalledManifest(
        string fullInstall, SemanticVersion installedVersion, out UpdateManifest? authenticated, out string? error)
    {
        authenticated = null;
        error = "Installed manifest is missing, noncanonical, unsigned or does not match the installed version.";
        string path = UpdateManifest.ToFullPath(fullInstall, UpdateManifest.RelativePath);
        try
        {
            using FileStream stream = fileOps.OpenVerifiedFileStreamForRead(fullInstall, path);
            if (stream.Length is <= 0 or > 1024 * 1024)
            {
                return false;
            }

            byte[] bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (!UpdateManifest.TryParseBytes(bytes, out UpdateManifest? candidate, out _)
                || candidate is null || !candidate.IsAuthenticatedFor(installedVersion, trustedKeys)
                || !bytes.AsSpan().SequenceEqual(candidate.GetCanonicalFileBytes()))
            {
                return false;
            }

            authenticated = candidate;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"Could not read installed manifest safely: {ex.Message}";
            return false;
        }
    }

    private enum FileEvidence
    {
        Absent,
        Matches,
        Different,
        Inaccessible,
        Unsafe,
    }

    private FileEvidence InspectFile(string root, ManifestFileEntry entry) =>
        InspectFile(root, entry.Path, entry.Size, entry.Sha256);

    private FileEvidence InspectFile(string root, string relativePath, long size, string sha256)
    {
        if (!UpdateManifest.TryConfinePath(root, relativePath, allowManifestItself: true, out string path))
        {
            return FileEvidence.Unsafe;
        }

        try
        {
            using FileStream stream = fileOps.OpenVerifiedFileStreamForRead(root, path);
            return stream.Length == size
                && string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), sha256, StringComparison.OrdinalIgnoreCase)
                ? FileEvidence.Matches : FileEvidence.Different;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return FileEvidence.Absent;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || (ex.HResult & 0xffff) is 32 or 33)
        {
            return FileEvidence.Inaccessible;
        }
        catch (IOException)
        {
            return FileEvidence.Unsafe;
        }
    }

    private bool VerifyTerminalStateOnDisk(string fullInstall, UpdateJournal journal, out string? error)
    {
        bool completed = journal.Phase == UpdateTransactionPhase.Completed;
        error = null;
        foreach (JournalFileRecord record in completed ? journal.PlannedNewFiles : journal.OriginalFiles)
        {
            FileEvidence status = InspectFile(fullInstall, record.Path, record.Size, record.Sha256);
            if (status != FileEvidence.Matches)
            {
                error = $"Terminal file '{record.Path}' has status {status}; preserving recovery material.";
                return false;
            }
        }

        foreach (JournalFileRecord record in completed ? journal.PlannedRetiredFiles : journal.PlannedNewFiles.Where(static f => !f.ExistedBefore))
        {
            FileEvidence status = InspectFile(fullInstall, record.Path, record.Size, record.Sha256);
            if (status != FileEvidence.Absent)
            {
                error = $"Expected absent file '{record.Path}' has status {status}; preserving recovery material.";
                return false;
            }
        }

        return true;
    }

    private bool TryCleanTransactionDirectory(string fullInstall, string txDir, UpdateJournal journal)
    {
        using (fileOps.GuardDirectory(fullInstall, txDir))
        {
            UpdateManifest? original = journal.OriginalManifest;
            if (journal.IsTerminalClean)
            {
                if (!TryCleanVerifiedTerminalArtifacts(fullInstall))
                {
                    return false;
                }
            }
            else if (!SemanticVersion.TryParse(journal.FromVersion, out SemanticVersion version)
                || !TryLoadAuthenticatedInstalledManifest(fullInstall, version, out original, out _))
            {
                return false;
            }

            if (original is null || !TryCleanVerifiedTree(txDir, TempDirectory(fullInstall), []))
            {
                return false;
            }

            JournalFileRecord[] runtime = RunnerFiles(original)
                .Select(static f => new JournalFileRecord(f.Path, f.Sha256, f.Size, ExistedBefore: true)).ToArray();

            string[] metadata = [PlanFileName, "updater.log", JournalFileName];
            var allowed = metadata.Append(RunnerFolderName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (Directory.EnumerateFileSystemEntries(txDir).Any(path => !allowed.Contains(Path.GetFileName(path)))
                || !TryCleanVerifiedTree(txDir, RunnerDirectory(fullInstall), runtime))
            {
                return false;
            }

            foreach (string name in metadata)
            {
                string path = Path.Combine(txDir, name);
                try
                {
                    long size;
                    string hash;
                    using (FileStream stream = fileOps.OpenVerifiedFileStreamForRead(txDir, path))
                    {
                        size = stream.Length;
                        hash = Convert.ToHexStringLower(SHA256.HashData(stream));
                    }

                    if (!fileOps.DeleteVerifiedFile(txDir, path, size, hash))
                    {
                        return false;
                    }
                }
                catch (FileNotFoundException)
                {
                }
            }
        }

        return fileOps.SafeDeleteEmptyDirectory(fullInstall, txDir);
    }

    private bool TryCleanVerifiedTerminalArtifacts(string fullInstall)
    {
        string txDir = TransactionDirectory(fullInstall);
        string backupDir = BackupDirectory(fullInstall);
        using IDisposable? transactionGuard = fileOps.GuardDirectory(fullInstall, txDir);
        TransactionInspection state = InspectTransaction(fullInstall, assumeMutexAlreadyHeldByCaller: true);
        if (state.Kind != TransactionStateKind.CompletedOrRolledBack || state.Journal is not { } journal)
        {
            return false;
        }

        var held = new List<FileStream>();
        try
        {
            foreach (JournalFileRecord record in journal.Phase == UpdateTransactionPhase.Completed
                         ? journal.PlannedNewFiles : journal.OriginalFiles)
            {
                FileStream stream = fileOps.OpenVerifiedFileStreamForRead(fullInstall, UpdateManifest.ToFullPath(fullInstall, record.Path));
                held.Add(stream);
                if (stream.Length != record.Size
                    || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), record.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return VerifyTerminalStateOnDisk(fullInstall, journal, out _)
                && TryCleanVerifiedTree(txDir, StageDirectory(fullInstall), journal.PlannedNewFiles)
                && TryCleanVerifiedTree(txDir, TempDirectory(fullInstall), [])
                && TryCleanVerifiedTree(txDir, backupDir, journal.OriginalFiles);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            foreach (FileStream stream in held)
            {
                stream.Dispose();
            }
        }
    }

    private bool TryCleanVerifiedTree(string txDir, string directory, IReadOnlyList<JournalFileRecord> inventory)
    {
        var directories = new List<string>();
        if (!TryEnumerateBackupFiles(txDir, directory, out List<string> files, out _, directories))
        {
            return false;
        }

        var expectedByPath = inventory.ToDictionary(static f => f.Path, StringComparer.OrdinalIgnoreCase);
        foreach (string path in files)
        {
            if (!expectedByPath.TryGetValue(path, out JournalFileRecord? expected)
                || !VerifiedFileMatchesIntegrity(directory, UpdateManifest.ToFullPath(directory, path), expected.Size, expected.Sha256))
            {
                return false;
            }
        }

        foreach (string path in files)
        {
            JournalFileRecord expected = expectedByPath[path];
            if (!fileOps.DeleteVerifiedFile(directory, UpdateManifest.ToFullPath(directory, path), expected.Size, expected.Sha256))
            {
                return false;
            }
        }

        return directories.OrderByDescending(static p => p.Length)
            .All(path => fileOps.SafeDeleteEmptyDirectory(txDir, path));
    }

    private bool TryEnumerateBackupFiles(string txDir, string backupDir, out List<string> relativePaths, out string? error, List<string>? directories = null)
    {
        relativePaths = [];
        error = null;
        try
        {
            using IDisposable? backupGuard = fileOps.GuardDirectory(txDir, backupDir);
            directories?.Add(backupDir);
            var stack = new Stack<string>();
            stack.Push(backupDir);
            while (stack.Count > 0)
            {
                string current = stack.Pop();
                using IDisposable? currentGuard = fileOps.GuardDirectory(backupDir, current);
                foreach (string entry in Directory.EnumerateFileSystemEntries(current))
                {
                    if (fileOps.IsReparsePoint(entry) || !fileOps.IsRealPathConfined(backupDir, entry))
                    {
                        error = $"Backup contains a reparse point or unconfined entry '{entry}'.";
                        return false;
                    }

                    if (Directory.Exists(entry))
                    {
                        stack.Push(entry);
                        directories?.Add(entry);
                    }
                    else
                    {
                        string rel = Path.GetRelativePath(backupDir, entry).Replace('\\', '/');
                        relativePaths.Add(rel);
                    }
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            if (relativePaths.Count == 0 && (directories is null || directories.Count == 0) && !Directory.Exists(backupDir))
            {
                return true;
            }

            error = $"Backup directory changed during inspection: {ex.Message}";
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            error = $"Backup directory could not be enumerated: {ex.Message}";
            return false;
        }
    }

    private bool TryComputeVerifiedFileHashAndSize(string rootDir, string filePath, out long size, out string sha256Hex)
    {
        size = 0;
        sha256Hex = string.Empty;
        try
        {
            using FileStream fs = fileOps.OpenVerifiedFileStreamForRead(rootDir, filePath, FileShare.Read);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                hasher.AppendData(buffer, 0, read);
            }

            size = total;
            sha256Hex = Convert.ToHexStringLower(hasher.GetHashAndReset());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool VerifiedFileMatchesIntegrity(string rootDir, string filePath, long expectedSize, string expectedSha256)
    {
        return TryComputeVerifiedFileHashAndSize(rootDir, filePath, out long actualSize, out string actualHash)
            && actualSize == expectedSize
            && string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    private void EnsureSafeParentDirectories(string rootDir, string relativePath)
    {
        string[] parts = relativePath.Split('/');
        string current = Path.GetFullPath(rootDir);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            current = Path.Combine(current, parts[i]);
            fileOps.EnsureConfinedDirectory(rootDir, current);
        }
    }

    private void PruneRetiredParentDirectories(string fullInstall, List<string> retiredPaths)
    {
        if (retiredPaths.Count == 0)
        {
            return;
        }

        string systemDir = Path.Combine(fullInstall, "System");
        if (!Directory.Exists(systemDir) || fileOps.IsReparsePoint(systemDir) || !fileOps.IsRealPathConfined(fullInstall, systemDir))
        {
            return;
        }

        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rel in retiredPaths)
        {
            string[] parts = rel.Split('/');
            for (int depth = parts.Length - 1; depth >= 2; depth--)
            {
                string relDir = string.Join('/', parts, 0, depth);
                if (UpdateManifest.IsAllowedProductDirectory(relDir))
                {
                    candidateDirs.Add(UpdateManifest.ToFullPath(fullInstall, relDir));
                }
            }
        }

        foreach (string dir in candidateDirs.OrderByDescending(static d => d.Length))
        {
            fileOps.SafeDeleteEmptyDirectory(systemDir, dir);
        }
    }

    private void ValidateAncestorsForReparsePoints(string path)
    {
        if (HasReparsePointInChain(path))
        {
            throw new InvalidOperationException("Target directory path contains a symbolic link or junction.");
        }
    }

    private bool HasReparsePointInChain(string path)
    {
        string? current = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (!string.IsNullOrEmpty(current))
        {
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent))
            {
                break;
            }

            if (fileOps.IsReparsePoint(current))
            {
                return true;
            }

            current = parent;
        }

        return false;
    }

    private bool HasUnsafeIntermediateOrLeafReparsePoint(string rootDir, string relativePath)
    {
        string[] segments = relativePath.Split('/');
        string current = Path.GetFullPath(rootDir);
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (fileOps.IsReparsePoint(current))
            {
                return true;
            }
        }

        return false;
    }

    private void TrySaveJournalDurable(string path, UpdateJournal journal)
    {
        try
        {
            UpdateJournal.SaveDurable(path, journal, fileOps);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
