using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nautic.Core.Updates;

public enum UpdateTransactionPhase
{
    Preparing,
    Staged,
    BackingUp,
    Committing,
    Verifying,
    RollingBack,
    Completed,
    RolledBack,
    RecoveryIncomplete,
    Failed,
}

public enum JournalLoadStatus
{
    NotFound,
    Valid,
    Corrupt,
}

public sealed record JournalFileRecord(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("existedBefore")] bool ExistedBefore = true);

public sealed record UpdateJournal
{
    public const int CurrentFormat = 2;

    [JsonPropertyName("format")]
    public int Format { get; init; } = CurrentFormat;

    [JsonPropertyName("transactionId")]
    public string TransactionId { get; init; } = string.Empty;

    [JsonPropertyName("installDirectory")]
    public string InstallDirectory { get; init; } = string.Empty;

    [JsonPropertyName("runnerDirectory")]
    public string RunnerDirectory { get; init; } = string.Empty;

    [JsonPropertyName("fromVersion")]
    public string FromVersion { get; init; } = string.Empty;

    [JsonPropertyName("toVersion")]
    public string ToVersion { get; init; } = string.Empty;

    [JsonPropertyName("phase")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public UpdateTransactionPhase Phase { get; init; }

    [JsonPropertyName("originalFiles")]
    public IReadOnlyList<JournalFileRecord> OriginalFiles { get; init; } = [];

    [JsonPropertyName("plannedNewFiles")]
    public IReadOnlyList<JournalFileRecord> PlannedNewFiles { get; init; } = [];

    [JsonPropertyName("plannedRetiredFiles")]
    public IReadOnlyList<JournalFileRecord> PlannedRetiredFiles { get; init; } = [];

    [JsonPropertyName("backedUpFiles")]
    public IReadOnlyList<string> BackedUpFiles { get; init; } = [];

    [JsonPropertyName("placedFiles")]
    public IReadOnlyList<string> PlacedFiles { get; init; } = [];

    [JsonPropertyName("retiredFiles")]
    public IReadOnlyList<string> RetiredFiles { get; init; } = [];

    [JsonPropertyName("pendingOperations")]
    public IReadOnlyList<string> PendingOperations { get; init; } = [];

    [JsonPropertyName("targetManifest")]
    public UpdateManifest? TargetManifest { get; init; }

    [JsonPropertyName("originalManifest")]
    public UpdateManifest? OriginalManifest { get; init; }

    [JsonPropertyName("startedUtc")]
    public DateTimeOffset StartedUtc { get; init; }

    [JsonPropertyName("updatedUtc")]
    public DateTimeOffset UpdatedUtc { get; init; }

    [JsonPropertyName("error")]
    public string? Error { get; init; }

    public bool IsIncomplete => Phase is UpdateTransactionPhase.BackingUp
        or UpdateTransactionPhase.Committing
        or UpdateTransactionPhase.Verifying
        or UpdateTransactionPhase.RollingBack
        or UpdateTransactionPhase.RecoveryIncomplete;

    public bool IsTerminalClean => Phase is UpdateTransactionPhase.Completed
        or UpdateTransactionPhase.RolledBack;

    public bool IsPreCommit => Phase is UpdateTransactionPhase.Preparing
        or UpdateTransactionPhase.Staged
        or UpdateTransactionPhase.Failed;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void SaveDurable(string path, UpdateJournal journal, IUpdaterFileOperations? fileOps = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(journal);
        string json = JsonSerializer.Serialize(journal, JsonOptions);
        WriteDurableExclusiveText(path, json, fileOps);
    }

    public static void WriteDurableExclusiveText(string path, string contents, IUpdaterFileOperations? fileOps = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        string txDir = Path.GetDirectoryName(fullPath)
            ?? throw new IOException($"Could not determine parent directory for '{path}'.");
        string fileName = Path.GetFileName(fullPath);
        string tempDir = Path.Combine(txDir, UpdateInstaller.TempFolderName);
        IUpdaterFileOperations ops = fileOps ?? new ManagedUpdaterFileOperations();
        string installDir = Path.GetDirectoryName(txDir) ?? throw new IOException("Transaction directory has no installation parent.");
        ops.WriteDurableExclusiveText(installDir, txDir, fileName, tempDir, contents, replaceIfExists: true);
    }

    public static JournalLoadStatus TryLoadStrict(
        string path,
        string expectedInstallDirectory,
        out UpdateJournal? journal,
        out string? error,
        IReadOnlyList<TrustedReleaseKey>? trustedKeys = null,
        IUpdaterFileOperations? fileOps = null)
    {
        journal = null;
        error = null;

        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return JournalLoadStatus.NotFound;
            }

            string json;
            if (fileOps is not null)
            {
                using FileStream fs = fileOps.OpenVerifiedFileStreamForRead(expectedInstallDirectory, path, FileShare.Read);
                using var reader = new StreamReader(fs);
                json = reader.ReadToEnd();
            }
            else
            {
                json = File.ReadAllText(path);
            }

            UpdateJournal? parsed = JsonSerializer.Deserialize<UpdateJournal>(json, JsonOptions);
            if (parsed is null)
            {
                error = "Journal file is empty.";
                return JournalLoadStatus.Corrupt;
            }

            if (!ValidateStructure(parsed, expectedInstallDirectory, out error, trustedKeys))
            {
                return JournalLoadStatus.Corrupt;
            }

            journal = parsed;
            return JournalLoadStatus.Valid;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return JournalLoadStatus.NotFound;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            error = $"Journal could not be read or validated: {ex.Message}";
            return JournalLoadStatus.Corrupt;
        }
    }

    public static bool ValidateStructure(
        UpdateJournal journal,
        string expectedInstallDirectory,
        out string? error,
        IReadOnlyList<TrustedReleaseKey>? trustedKeys = null)
    {
        ArgumentNullException.ThrowIfNull(journal);
        error = null;

        if (journal.Format != CurrentFormat)
        {
            error = $"Unsupported journal format {journal.Format}.";
            return false;
        }

        if (!IsValidTransactionId(journal.TransactionId))
        {
            error = "Journal transaction identifier is invalid.";
            return false;
        }

        if (!Enum.IsDefined(journal.Phase))
        {
            error = "Journal phase is unrecognized.";
            return false;
        }

        if (!TryGetNormalizedFullPath(expectedInstallDirectory, out string expectedNorm)
            || !TryGetNormalizedFullPath(journal.InstallDirectory, out string journalNorm))
        {
            error = "Journal install directory path is invalid.";
            return false;
        }

        if (!string.Equals(expectedNorm, journalNorm, StringComparison.OrdinalIgnoreCase))
        {
            error = "Journal install directory does not match target installation.";
            return false;
        }

        string expectedRunnerNorm = Path.Combine(expectedNorm, UpdateInstaller.TransactionFolderName, UpdateInstaller.RunnerFolderName);
        if (!TryGetNormalizedFullPath(journal.RunnerDirectory, out string journalRunnerNorm)
            || !string.Equals(expectedRunnerNorm, journalRunnerNorm, StringComparison.OrdinalIgnoreCase))
        {
            error = "Journal runner directory does not match authorized transaction layout.";
            return false;
        }

        if (!SemanticVersion.TryParse(journal.FromVersion, out SemanticVersion fromVer)
            || !SemanticVersion.TryParse(journal.ToVersion, out SemanticVersion toVer))
        {
            error = "Journal version fields are invalid.";
            return false;
        }

        if (toVer <= fromVer)
        {
            error = $"Journal target version {toVer} is not newer than source version {fromVer}.";
            return false;
        }

        if (!ValidateFileRecords(journal.OriginalFiles, "originalFiles", out Dictionary<string, JournalFileRecord> origMap, out error)
            || !ValidateFileRecords(journal.PlannedNewFiles, "plannedNewFiles", out Dictionary<string, JournalFileRecord> plannedMap, out error)
            || !ValidateFileRecords(journal.PlannedRetiredFiles, "plannedRetiredFiles", out Dictionary<string, JournalFileRecord> retiredPlanMap, out error))
        {
            return false;
        }

        if (!ValidatePathSubset(journal.BackedUpFiles, origMap, "backedUpFiles", out HashSet<string> backedUpSet, out error)
            || !ValidatePathSubset(journal.PlacedFiles, plannedMap, "placedFiles", out HashSet<string> placedSet, out error)
            || !ValidatePathSubset(journal.RetiredFiles, retiredPlanMap, "retiredFiles", out HashSet<string> retiredSet, out error))
        {
            return false;
        }

        if (journal.PendingOperations is null || journal.PendingOperations.Count > UpdateFeedConfig.MaxZipEntries * 4)
        {
            error = "Journal pendingOperations list is null or exceeds safety limits.";
            return false;
        }

        if (journal.IsPreCommit)
        {
            if (backedUpSet.Count > 0 || placedSet.Count > 0 || retiredSet.Count > 0)
            {
                error = $"Pre-commit journal phase {journal.Phase} cannot contain backup, placement or retirement records.";
                return false;
            }

            return true;
        }

        foreach (string required in UpdateManifest.EssentialFiles)
        {
            if (!origMap.ContainsKey(required))
            {
                error = $"Journal originalFiles is incomplete: missing required product file '{required}'.";
                return false;
            }

            if (!plannedMap.ContainsKey(required))
            {
                error = $"Journal plannedNewFiles is incomplete: missing required product file '{required}'.";
                return false;
            }
        }

        if (!plannedMap.ContainsKey(UpdateManifest.RelativePath))
        {
            error = $"Journal plannedNewFiles is incomplete: missing '{UpdateManifest.RelativePath}'.";
            return false;
        }

        foreach (JournalFileRecord orig in journal.OriginalFiles)
        {
            if (!orig.ExistedBefore)
            {
                error = $"Journal originalFiles entry '{orig.Path}' must have existedBefore=true.";
                return false;
            }
        }

        var expectedOriginals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JournalFileRecord planned in journal.PlannedNewFiles)
        {
            if (retiredPlanMap.ContainsKey(planned.Path))
            {
                error = $"Journal path '{planned.Path}' cannot appear in both plannedNewFiles and plannedRetiredFiles.";
                return false;
            }

            if (planned.ExistedBefore)
            {
                expectedOriginals.Add(planned.Path);
            }
            else if (origMap.ContainsKey(planned.Path))
            {
                error = $"Journal path '{planned.Path}' has existedBefore=false in plannedNewFiles but is listed in originalFiles.";
                return false;
            }
        }

        foreach (JournalFileRecord ret in journal.PlannedRetiredFiles)
        {
            if (!ret.ExistedBefore)
            {
                error = $"Journal plannedRetiredFiles entry '{ret.Path}' must have existedBefore=true.";
                return false;
            }

            if (!origMap.TryGetValue(ret.Path, out JournalFileRecord? origMatch)
                || origMatch.Size != ret.Size
                || !string.Equals(origMatch.Sha256, ret.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Journal plannedRetiredFiles entry '{ret.Path}' does not match originalFiles.";
                return false;
            }

            expectedOriginals.Add(ret.Path);
        }

        if (origMap.Count != expectedOriginals.Count || !expectedOriginals.SetEquals(origMap.Keys))
        {
            error = "Journal originalFiles does not match the union of existedBefore plannedNewFiles and plannedRetiredFiles.";
            return false;
        }

        if (journal.Phase is UpdateTransactionPhase.Committing or UpdateTransactionPhase.Verifying or UpdateTransactionPhase.Completed)
        {
            if (backedUpSet.Count != origMap.Count)
            {
                error = $"Journal phase {journal.Phase} requires all originalFiles to be backed up.";
                return false;
            }

            if (retiredSet.Count != retiredPlanMap.Count)
            {
                error = $"Journal phase {journal.Phase} requires all plannedRetiredFiles to be recorded as retired.";
                return false;
            }
        }

        if (journal.Phase is UpdateTransactionPhase.Verifying or UpdateTransactionPhase.Completed)
        {
            if (placedSet.Count != plannedMap.Count)
            {
                error = $"Journal phase {journal.Phase} requires all plannedNewFiles to be recorded as placed.";
                return false;
            }
        }

        if (journal.IsTerminalClean && journal.PendingOperations.Count != 0)
        {
            error = $"Terminal journal phase {journal.Phase} still has pending operations.";
            return false;
        }

        if (trustedKeys is not { Count: > 0 }
            || journal.OriginalManifest is not { } original
            || journal.TargetManifest is not { } target
            || !original.IsAuthenticatedFor(fromVer, trustedKeys)
            || !target.IsAuthenticatedFor(toVer, trustedKeys))
        {
            error = "An active or terminal transaction requires both authenticated, version-bound manifests.";
            return false;
        }

        if (!MatchesAuthenticatedInventory(origMap, original) || !MatchesAuthenticatedInventory(plannedMap, target))
        {
            error = "Journal inventories do not match the authenticated manifests and their canonical file bytes.";
            return false;
        }

        return true;
    }

    private static bool MatchesAuthenticatedInventory(
        Dictionary<string, JournalFileRecord> records, UpdateManifest manifest) =>
        records.Count == manifest.Files.Count + 1
        && manifest.Files.Append(manifest.GetManifestFileEntry()).All(entry =>
            records.TryGetValue(entry.Path, out JournalFileRecord? record)
            && record.Size == entry.Size
            && string.Equals(record.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase));

    public static bool IsValidTransactionId(string? transactionId)
    {
        if (string.IsNullOrEmpty(transactionId) || transactionId.Length is < 8 or > 64)
        {
            return false;
        }

        for (int i = 0; i < transactionId.Length; i++)
        {
            char c = transactionId[i];
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool TryGetNormalizedFullPath(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        for (int i = 0; i < path.Length; i++)
        {
            if (char.IsControl(path[i]))
            {
                return false;
            }
        }

        try
        {
            if (!Path.IsPathRooted(path))
            {
                return false;
            }

            normalized = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return normalized.Length > 0;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return false;
        }
    }

    private static bool ValidateFileRecords(
        IReadOnlyList<JournalFileRecord>? records,
        string fieldName,
        out Dictionary<string, JournalFileRecord> map,
        out string? error)
    {
        map = new Dictionary<string, JournalFileRecord>(StringComparer.OrdinalIgnoreCase);
        error = null;
        if (records is null || records.Count > UpdateFeedConfig.MaxZipEntries)
        {
            error = $"Journal '{fieldName}' is null or exceeds safety limits.";
            return false;
        }

        foreach (JournalFileRecord rec in records)
        {
            if (rec is null || !UpdateManifest.IsAllowedProductPath(rec.Path, allowManifestItself: true))
            {
                error = $"Journal '{fieldName}' contains unauthorized path '{rec?.Path}'.";
                return false;
            }

            if (!map.TryAdd(rec.Path, rec))
            {
                error = $"Journal '{fieldName}' contains duplicate path '{rec.Path}'.";
                return false;
            }

            if (!UpdateSignature.IsValidSha256Hex(rec.Sha256) || rec.Size < 0 || rec.Size > UpdateFeedConfig.MaxZipBytes)
            {
                error = $"Journal '{fieldName}' entry '{rec.Path}' has invalid integrity metadata.";
                return false;
            }
        }

        return true;
    }

    private static bool ValidatePathSubset(
        IReadOnlyList<string>? paths,
        Dictionary<string, JournalFileRecord> allowedInventory,
        string fieldName,
        out HashSet<string> seen,
        out string? error)
    {
        seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        error = null;
        if (paths is null || paths.Count > UpdateFeedConfig.MaxZipEntries)
        {
            error = $"Journal '{fieldName}' is null or exceeds safety limits.";
            return false;
        }

        foreach (string p in paths)
        {
            if (!UpdateManifest.IsAllowedProductPath(p, allowManifestItself: true))
            {
                error = $"Journal '{fieldName}' contains unauthorized path '{p}'.";
                return false;
            }

            if (!seen.Add(p))
            {
                error = $"Journal '{fieldName}' contains duplicate path '{p}'.";
                return false;
            }

            if (!allowedInventory.ContainsKey(p))
            {
                error = $"Journal '{fieldName}' path '{p}' is not declared in the transaction inventory.";
                return false;
            }
        }

        return true;
    }
}

public sealed record UpdatePlan
{
    [JsonPropertyName("format")]
    public int Format { get; init; } = 1;

    [JsonPropertyName("transactionId")]
    public string TransactionId { get; init; } = string.Empty;

    [JsonPropertyName("installDirectory")]
    public string InstallDirectory { get; init; } = string.Empty;

    [JsonPropertyName("currentVersion")]
    public string CurrentVersion { get; init; } = string.Empty;

    [JsonPropertyName("targetVersion")]
    public string TargetVersion { get; init; } = string.Empty;

    [JsonPropertyName("tagName")]
    public string TagName { get; init; } = string.Empty;

    [JsonPropertyName("zipDownloadUrl")]
    public string ZipDownloadUrl { get; init; } = string.Empty;

    [JsonPropertyName("zipFileName")]
    public string ZipFileName { get; init; } = string.Empty;

    [JsonPropertyName("zipSize")]
    public long ZipSize { get; init; }

    [JsonPropertyName("expectedGitHubSha256")]
    public string? ExpectedGitHubSha256 { get; init; }

    [JsonPropertyName("signatureDownloadUrl")]
    public string SignatureDownloadUrl { get; init; } = string.Empty;

    [JsonPropertyName("signatureFileName")]
    public string SignatureFileName { get; init; } = string.Empty;

    [JsonPropertyName("signatureSize")]
    public long SignatureSize { get; init; }

    [JsonPropertyName("parentPid")]
    public int? ParentPid { get; init; }

    [JsonPropertyName("parentStartTimeUtcTicks")]
    public long? ParentStartTimeUtcTicks { get; init; }

    [JsonPropertyName("reopenSettings")]
    public bool ReopenSettings { get; init; } = true;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static void Save(string path, UpdatePlan plan, IUpdaterFileOperations? fileOps = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        UpdateJournal.WriteDurableExclusiveText(path, JsonSerializer.Serialize(plan, JsonOptions), fileOps);
    }

    public static bool TryLoadAndValidate(
        string runnerDirectory,
        string planPath,
        SemanticVersion actualInstalledVersion,
        UpdateFeedConfig feedConfig,
        Func<string, bool>? isReparsePoint,
        Func<string, string, bool>? isRealPathConfined,
        out UpdatePlan? plan,
        out string? error,
        IUpdaterFileOperations? fileOps = null)
    {
        plan = null;
        error = null;
        IUpdaterFileOperations ops = fileOps ?? new ManagedUpdaterFileOperations(isReparsePoint, isRealPathConfined);

        if (!feedConfig.IsConfigured)
        {
            error = "Update origin is not configured.";
            return false;
        }

        try
        {
            if (!UpdateJournal.TryGetNormalizedFullPath(runnerDirectory, out string fullRunner)
                || !UpdateJournal.TryGetNormalizedFullPath(planPath, out string fullPlan))
            {
                error = "Updater runner or plan path is invalid.";
                return false;
            }

            if (!string.Equals(Path.GetFileName(fullRunner), UpdateInstaller.RunnerFolderName, StringComparison.OrdinalIgnoreCase))
            {
                error = "Updater runner is not in an authorized transaction directory.";
                return false;
            }

            string? txDir = Path.GetDirectoryName(fullRunner);
            if (string.IsNullOrEmpty(txDir) || !string.Equals(Path.GetFileName(txDir), UpdateInstaller.TransactionFolderName, StringComparison.OrdinalIgnoreCase))
            {
                error = "Updater transaction directory layout is invalid.";
                return false;
            }

            string? expectedInstallDir = Path.GetDirectoryName(txDir);
            if (string.IsNullOrEmpty(expectedInstallDir))
            {
                error = "Could not determine installation directory from transaction layout.";
                return false;
            }

            string expectedPlanPath = Path.Combine(txDir, UpdateInstaller.PlanFileName);
            if (!string.Equals(fullPlan, expectedPlanPath, StringComparison.OrdinalIgnoreCase))
            {
                error = "Update plan path is outside the authorized transaction directory.";
                return false;
            }

            if (ops.IsReparsePoint(expectedInstallDir)
                || ops.IsReparsePoint(txDir)
                || ops.IsReparsePoint(fullRunner)
                || ops.IsReparsePoint(fullPlan)
                || !ops.IsRealPathConfined(expectedInstallDir, txDir)
                || !ops.IsRealPathConfined(txDir, fullRunner)
                || !ops.IsRealPathConfined(txDir, fullPlan))
            {
                error = "Real-path or reparse-point verification failed for update transaction directory.";
                return false;
            }

            if (!File.Exists(fullPlan))
            {
                error = "Update plan file does not exist.";
                return false;
            }

            string planJson;
            using (FileStream fs = ops.OpenVerifiedFileStreamForRead(expectedInstallDir, fullPlan, FileShare.Read))
            using (var reader = new StreamReader(fs))
            {
                planJson = reader.ReadToEnd();
            }

            UpdatePlan? parsed = JsonSerializer.Deserialize<UpdatePlan>(planJson, JsonOptions);
            if (parsed is null || parsed.Format != 1 || !UpdateJournal.IsValidTransactionId(parsed.TransactionId))
            {
                error = "Update plan file is invalid.";
                return false;
            }

            if (!UpdateJournal.TryGetNormalizedFullPath(parsed.InstallDirectory, out string normalizedPlanInstall)
                || !UpdateJournal.TryGetNormalizedFullPath(expectedInstallDir, out string normalizedExpectedInstall)
                || !string.Equals(normalizedPlanInstall, normalizedExpectedInstall, StringComparison.OrdinalIgnoreCase))
            {
                error = "Update plan installation directory does not match the authorized folder.";
                return false;
            }

            if (parsed.ParentPid is not > 0 || parsed.ParentStartTimeUtcTicks is not > 0)
            {
                error = "Update plan is missing verified initiator process metadata.";
                return false;
            }

            if (!SemanticVersion.TryParse(parsed.TargetVersion, out SemanticVersion targetVer))
            {
                error = "Update plan target version is invalid.";
                return false;
            }

            if (targetVer <= actualInstalledVersion)
            {
                error = $"Update plan target version {targetVer} is not newer than installed version {actualInstalledVersion}.";
                return false;
            }

            if (!SemanticVersion.TryParse(parsed.TagName, out SemanticVersion tagVer) || tagVer != targetVer)
            {
                error = "Update plan tag does not match target version.";
                return false;
            }

            string expectedZip = UpdateFeedConfig.ExpectedZipName(targetVer);
            string expectedSig = UpdateFeedConfig.ExpectedSignatureName(targetVer);
            if (!string.Equals(parsed.ZipFileName, expectedZip, StringComparison.Ordinal)
                || !string.Equals(parsed.SignatureFileName, expectedSig, StringComparison.Ordinal))
            {
                error = "Update plan asset filenames do not match the expected Windows x64 package.";
                return false;
            }

            if (!Uri.TryCreate(parsed.ZipDownloadUrl, UriKind.Absolute, out Uri? zipUri)
                || !feedConfig.IsAuthorizedReleaseAssetUrl(zipUri, parsed.TagName, expectedZip)
                || !Uri.TryCreate(parsed.SignatureDownloadUrl, UriKind.Absolute, out Uri? sigUri)
                || !feedConfig.IsAuthorizedReleaseAssetUrl(sigUri, parsed.TagName, expectedSig))
            {
                error = "Update plan download URLs do not belong to the authorized official repository/tag/asset.";
                return false;
            }

            if (parsed.ZipSize <= 0 || parsed.ZipSize > UpdateFeedConfig.MaxZipBytes
                || parsed.SignatureSize <= 0 || parsed.SignatureSize > UpdateFeedConfig.MaxSignatureBytes)
            {
                error = "Update plan asset sizes are out of range.";
                return false;
            }

            plan = parsed with { CurrentVersion = actualInstalledVersion.ToString() };
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            error = $"Failed to validate update plan: {ex.Message}";
            return false;
        }
    }
}
