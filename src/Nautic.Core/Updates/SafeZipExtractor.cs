using System.IO.Compression;

namespace Nautic.Core.Updates;

public static class SafeZipExtractor
{
    private const string RequiredTopFolder = "Nautic/";
    private const int MaxManifestBytes = 1024 * 1024;

    public static VerifiedZipExtractionResult VerifyAndExtractLockedZip(
        string zipPath,
        string signatureText,
        SemanticVersion expectedVersion,
        string expectedZipFileName,
        string? expectedGitHubSha256,
        IReadOnlyList<TrustedReleaseKey> trustedKeys,
        string stageDirectory,
        Func<string, string, bool>? isRealPathConfined = null,
        string? confinementRootDirectory = null,
        IUpdaterFileOperations? fileOps = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(stageDirectory);

        IUpdaterFileOperations ops = fileOps ?? new ManagedUpdaterFileOperations(isRealPathConfined: isRealPathConfined);
        string anchorRoot = !string.IsNullOrWhiteSpace(confinementRootDirectory)
            ? Path.GetFullPath(confinementRootDirectory)
            : Path.GetFullPath(stageDirectory);

        try
        {
            using FileStream lockedStream = !string.IsNullOrWhiteSpace(confinementRootDirectory)
                ? ops.OpenVerifiedFileStreamForRead(anchorRoot, zipPath, FileShare.Read)
                : new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);

            if (lockedStream.Length <= 0 || lockedStream.Length > UpdateFeedConfig.MaxZipBytes)
            {
                return VerifiedZipExtractionResult.Fail($"Update archive size ({lockedStream.Length} bytes) is out of range.");
            }

            string computedSha256 = UpdateSignature.ComputeSha256Hex(lockedStream);
            if (!string.IsNullOrWhiteSpace(expectedGitHubSha256)
                && !string.Equals(computedSha256, expectedGitHubSha256, StringComparison.OrdinalIgnoreCase))
            {
                return VerifiedZipExtractionResult.Fail($"GitHub metadata digest mismatch: expected {expectedGitHubSha256}, actual {computedSha256}.");
            }

            SignatureVerificationResult sig = UpdateSignature.Verify(
                signatureText,
                expectedVersion,
                UpdateFeedConfig.RuntimeId,
                expectedZipFileName,
                computedSha256,
                trustedKeys);
            if (!sig.IsValid)
            {
                return VerifiedZipExtractionResult.Fail(sig.Error ?? "ECDSA P-256 signature verification failed.");
            }

            lockedStream.Position = 0;
            ZipExtractionResult extracted = ExtractAndValidate(
                lockedStream,
                stageDirectory,
                expectedVersion,
                isRealPathConfined,
                anchorRoot,
                ops,
                trustedKeys,
                cancellationToken);

            return extracted.IsValid && extracted.Manifest is not null && extracted.ManifestSha256 is not null
                ? VerifiedZipExtractionResult.Success(computedSha256, sig.KeyId!, extracted)
                : VerifiedZipExtractionResult.Fail(extracted.Error ?? "Package extraction failed.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return VerifiedZipExtractionResult.Fail($"Failed to verify and extract update archive: {ex.Message}");
        }
    }

    public static ZipExtractionResult ExtractAndValidate(
        string zipPath,
        string stageDirectory,
        SemanticVersion expectedVersion,
        Func<string, string, bool>? isRealPathConfined = null,
        string? confinementRootDirectory = null,
        IUpdaterFileOperations? fileOps = null,
        IReadOnlyList<TrustedReleaseKey>? requireSignedManifestWithKeys = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        try
        {
            using var lockedStream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ExtractAndValidate(
                lockedStream,
                stageDirectory,
                expectedVersion,
                isRealPathConfined,
                confinementRootDirectory,
                fileOps,
                requireSignedManifestWithKeys,
                cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ZipExtractionResult.Fail($"Failed to open update archive: {ex.Message}");
        }
    }

    public static ZipExtractionResult ExtractAndValidate(
        Stream lockedZipStream,
        string stageDirectory,
        SemanticVersion expectedVersion,
        Func<string, string, bool>? isRealPathConfined = null,
        string? confinementRootDirectory = null,
        IUpdaterFileOperations? fileOps = null,
        IReadOnlyList<TrustedReleaseKey>? requireSignedManifestWithKeys = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lockedZipStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(stageDirectory);

        IUpdaterFileOperations ops = fileOps ?? new ManagedUpdaterFileOperations(isRealPathConfined: isRealPathConfined);
        string fullStage = Path.GetFullPath(stageDirectory);
        string anchorRoot = !string.IsNullOrWhiteSpace(confinementRootDirectory)
            ? Path.GetFullPath(confinementRootDirectory)
            : fullStage;
        string stagePrefix = fullStage.EndsWith(Path.DirectorySeparatorChar) ? fullStage : fullStage + Path.DirectorySeparatorChar;

        try
        {
            ops.EnsureConfinedDirectory(anchorRoot, fullStage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ZipExtractionResult.Fail($"Staging directory failed confinement check: {ex.Message}");
        }

        var extractedFiles = new Dictionary<string, (long Size, string Sha256)>(StringComparer.OrdinalIgnoreCase);
        var explicitDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[]? manifestBytes = null;
        long totalBytes = 0;

        try
        {
            using var archive = new ZipArchive(lockedZipStream, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count == 0)
            {
                return ZipExtractionResult.Fail("Update archive is empty.");
            }

            if (archive.Entries.Count > UpdateFeedConfig.MaxZipEntries)
            {
                return ZipExtractionResult.Fail($"Update archive exceeds the maximum entry count ({UpdateFeedConfig.MaxZipEntries}).");
            }

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string rawName = entry.FullName;
                if (string.IsNullOrEmpty(rawName) || rawName.Contains('\\', StringComparison.Ordinal))
                {
                    return ZipExtractionResult.Fail($"Archive contains an unsafe path '{rawName}'.");
                }

                if (IsSymlinkOrReparseEntry(entry))
                {
                    return ZipExtractionResult.Fail($"Archive contains a symbolic link or reparse entry '{rawName}'.");
                }

                bool isDir = rawName.EndsWith('/');
                if (!rawName.StartsWith(RequiredTopFolder, StringComparison.Ordinal))
                {
                    return ZipExtractionResult.Fail($"Archive entry '{rawName}' is outside the expected '{RequiredTopFolder}' folder.");
                }

                string rel = rawName[RequiredTopFolder.Length..];
                if (isDir)
                {
                    string dirTrimmed = rel.TrimEnd('/');
                    if (dirTrimmed.Length == 0)
                    {
                        if (!explicitDirectories.Add(string.Empty))
                        {
                            return ZipExtractionResult.Fail($"Archive contains duplicate root directory '{rawName}'.");
                        }

                        continue;
                    }

                    if (!UpdateManifest.IsAllowedProductDirectory(dirTrimmed))
                    {
                        return ZipExtractionResult.Fail($"Archive contains an unauthorized directory '{rawName}'.");
                    }

                    if (!explicitDirectories.Add(dirTrimmed))
                    {
                        return ZipExtractionResult.Fail($"Archive contains duplicate directory '{rawName}'.");
                    }

                    string[] dirParts = dirTrimmed.Split('/');
                    for (int i = 0; i < dirParts.Length; i++)
                    {
                        string prefix = string.Join('/', dirParts, 0, i + 1);
                        if (extractedFiles.ContainsKey(prefix))
                        {
                            return ZipExtractionResult.Fail($"Archive directory '{rawName}' collides with file '{prefix}'.");
                        }

                        allDirectories.Add(prefix);
                    }

                    continue;
                }

                if (!UpdateManifest.IsAllowedProductPath(rel, allowManifestItself: true))
                {
                    return ZipExtractionResult.Fail($"Archive contains an unauthorized file path '{rawName}'.");
                }

                if (extractedFiles.ContainsKey(rel))
                {
                    return ZipExtractionResult.Fail($"Archive contains duplicate or case-colliding path '{rel}'.");
                }

                if (allDirectories.Contains(rel))
                {
                    return ZipExtractionResult.Fail($"Archive file '{rel}' collides with a directory of the same name.");
                }

                string[] parts = rel.Split('/');
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    string ancestor = string.Join('/', parts, 0, i + 1);
                    if (extractedFiles.ContainsKey(ancestor))
                    {
                        return ZipExtractionResult.Fail($"Archive path '{rel}' collides with file '{ancestor}'.");
                    }

                    allDirectories.Add(ancestor);
                }

                if (entry.Length < 0 || entry.Length > UpdateFeedConfig.MaxZipBytes)
                {
                    return ZipExtractionResult.Fail($"Archive entry '{rel}' exceeds the maximum file size.");
                }

                string dest = Path.GetFullPath(UpdateManifest.ToFullPath(fullStage, rel));
                if (!dest.StartsWith(stagePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return ZipExtractionResult.Fail($"Archive entry '{rel}' resolves outside the staging directory.");
                }

                string currentDir = fullStage;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    currentDir = Path.Combine(currentDir, parts[i]);
                    ops.EnsureConfinedDirectory(anchorRoot, currentDir);
                }

                bool isManifest = string.Equals(rel, UpdateManifest.RelativePath, StringComparison.OrdinalIgnoreCase);
                long maxEntryLimit = isManifest ? MaxManifestBytes : UpdateFeedConfig.MaxZipBytes;
                using MemoryStream? manifestCapture = isManifest ? new MemoryStream() : null;
                using Stream source = entry.Open();

                ops.ExtractStreamToExclusiveFile(
                    anchorRoot,
                    currentDir,
                    parts[^1],
                    source,
                    maxEntryLimit,
                    ref totalBytes,
                    UpdateFeedConfig.MaxUncompressedBytes,
                    out long entryBytes,
                    out string sha256,
                    manifestCapture,
                    cancellationToken);

                if (isManifest && manifestCapture is not null)
                {
                    manifestBytes = manifestCapture.ToArray();
                }

                extractedFiles[rel] = (entryBytes, sha256);
            }
        }
        catch (InvalidDataException ex)
        {
            return ZipExtractionResult.Fail($"Update archive is corrupt: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ZipExtractionResult.Fail($"Failed to extract update archive: {ex.Message}");
        }

        if (!extractedFiles.TryGetValue(UpdateManifest.RelativePath, out var manifestMeta) || manifestBytes is null)
        {
            return ZipExtractionResult.Fail($"Update archive is missing '{UpdateManifest.RelativePath}'.");
        }

        if (!UpdateManifest.TryParseBytes(manifestBytes, out UpdateManifest? manifest, out string? manifestError) || manifest is null)
        {
            return ZipExtractionResult.Fail(manifestError ?? "Update manifest is invalid.");
        }

        if (!SemanticVersion.TryParse(manifest.Version, out SemanticVersion manifestVersion) || manifestVersion != expectedVersion)
        {
            return ZipExtractionResult.Fail($"Manifest version '{manifest.Version}' does not match expected version '{expectedVersion}'.");
        }

        if (requireSignedManifestWithKeys is not null)
        {
            SignatureVerificationResult manifestSig = UpdateSignature.VerifyManifest(manifest, requireSignedManifestWithKeys);
            if (!manifestSig.IsValid || !manifestBytes.AsSpan().SequenceEqual(manifest.GetCanonicalFileBytes()))
            {
                return ZipExtractionResult.Fail(manifestSig.Error ?? "Embedded manifest is unsigned, invalid, or not in canonical file format.");
            }
        }

        if (manifest.Files.Count != extractedFiles.Count - 1)
        {
            return ZipExtractionResult.Fail($"Archive file count ({extractedFiles.Count - 1}) does not match manifest ({manifest.Files.Count}).");
        }

        foreach (ManifestFileEntry entry in manifest.Files)
        {
            if (!extractedFiles.TryGetValue(entry.Path, out var actual))
            {
                return ZipExtractionResult.Fail($"File listed in manifest is missing from archive: '{entry.Path}'.");
            }

            if (actual.Size != entry.Size || !string.Equals(actual.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return ZipExtractionResult.Fail($"Integrity mismatch for extracted file '{entry.Path}'.");
            }
        }

        foreach (string required in UpdateManifest.EssentialFiles)
        {
            if (!extractedFiles.ContainsKey(required))
            {
                return ZipExtractionResult.Fail($"Required product file is missing from update package: '{required}'.");
            }
        }

        return ZipExtractionResult.Success(manifest, manifestMeta.Sha256, manifestMeta.Size, totalBytes, manifestBytes);
    }

    private static bool IsSymlinkOrReparseEntry(ZipArchiveEntry entry)
    {
        int unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixMode == 0xA000)
        {
            return true;
        }

        int dosAttrs = entry.ExternalAttributes & 0xFFFF;
        return (dosAttrs & 0x0400) != 0;
    }
}

public sealed record ZipExtractionResult(
    bool IsValid,
    UpdateManifest? Manifest,
    string? ManifestSha256,
    long ManifestSize,
    long TotalUncompressedBytes,
    string? Error,
    byte[]? ManifestBytes = null)
{
    public static ZipExtractionResult Success(
        UpdateManifest manifest,
        string manifestSha256,
        long manifestSize,
        long totalBytes,
        byte[]? manifestBytes = null) =>
        new(true, manifest, manifestSha256, manifestSize, totalBytes, null, manifestBytes);

    public static ZipExtractionResult Fail(string error) =>
        new(false, null, null, 0, 0, error, null);
}

public sealed record VerifiedZipExtractionResult(
    bool IsValid,
    string? ZipSha256,
    string? KeyId,
    ZipExtractionResult? Extraction,
    string? Error)
{
    public static VerifiedZipExtractionResult Success(string zipSha256, string keyId, ZipExtractionResult extraction) =>
        new(true, zipSha256, keyId, extraction, null);

    public static VerifiedZipExtractionResult Fail(string error) =>
        new(false, null, null, null, error);
}
