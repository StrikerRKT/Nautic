using System.Security.Cryptography;
using System.Text;

namespace Nautic.Core.Updates;

public interface IUpdaterFileOperations
{
    bool IsReparsePoint(string path);

    bool IsRealPathConfined(string rootDirectory, string candidatePath, bool allowEqual = false);

    string? TryGetDirectoryIdentityKey(string directory);

    IDisposable? GuardDirectory(string rootDirectory, string directoryPath);

    void EnsureConfinedDirectory(string rootDirectory, string directoryPath);

    FileStream OpenVerifiedFileStreamForRead(string rootDirectory, string filePath, FileShare share = FileShare.Read);

    void WriteDurableExclusiveText(
        string rootDirectory,
        string targetDirectory,
        string fileName,
        string tempDirectory,
        string contents,
        bool replaceIfExists = true);

    void CopyVerifiedAndPublish(
        string sourceRootDirectory,
        string sourceFilePath,
        string destRootDirectory,
        string destDirectory,
        string destFileName,
        string tempRootDirectory,
        string tempDirectory,
        bool replaceIfExists,
        long? expectedSize,
        string? expectedSha256);

    void MoveVerifiedFile(
        string sourceRootDirectory,
        string sourceFilePath,
        string destRootDirectory,
        string destDirectory,
        string destFileName,
        bool replaceIfExists,
        long? expectedSize,
        string? expectedSha256);

    bool DeleteVerifiedFile(
        string rootDirectory,
        string filePath,
        long? expectedSize,
        string? expectedSha256);

    void ExtractStreamToExclusiveFile(
        string rootDirectory,
        string targetDirectory,
        string fileName,
        Stream source,
        long maxEntryBytes,
        ref long totalBytes,
        long maxTotalBytes,
        out long writtenBytes,
        out string sha256Hex,
        MemoryStream? captureBytes,
        CancellationToken cancellationToken);

    bool SafeDeleteDirectoryTree(string authorizedParentDir, string targetDir);

    bool SafeDeleteEmptyDirectory(string authorizedParentDir, string targetDir);
}

public sealed class ManagedUpdaterFileOperations : IUpdaterFileOperations
{
    private readonly Func<string, bool> isReparsePoint;
    private readonly Func<string, string, bool>? isRealPathConfined;
    private readonly Func<string, string?>? directoryIdentityProvider;

    public ManagedUpdaterFileOperations(
        Func<string, bool>? isReparsePoint = null,
        Func<string, string, bool>? isRealPathConfined = null,
        Func<string, string?>? directoryIdentityProvider = null)
    {
        this.isReparsePoint = isReparsePoint ?? UpdateInstaller.DefaultIsReparsePoint;
        this.isRealPathConfined = isRealPathConfined;
        this.directoryIdentityProvider = directoryIdentityProvider;
    }

    public bool IsReparsePoint(string path) => isReparsePoint(path);

    public bool IsRealPathConfined(string rootDirectory, string candidatePath, bool allowEqual = false)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        if (isReparsePoint(rootDirectory) || isReparsePoint(candidatePath))
        {
            return false;
        }

        string rootNorm = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candNorm = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (allowEqual && string.Equals(rootNorm, candNorm, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!candNorm.StartsWith(rootNorm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return isRealPathConfined is null || isRealPathConfined(rootNorm, candNorm);
    }

    public string? TryGetDirectoryIdentityKey(string directory) =>
        directoryIdentityProvider?.Invoke(directory);

    public IDisposable? GuardDirectory(string rootDirectory, string directoryPath)
    {
        if ((File.GetAttributes(directoryPath) & FileAttributes.Directory) == 0
            || !IsRealPathConfined(rootDirectory, directoryPath, allowEqual: true))
        {
            throw new IOException($"Directory '{directoryPath}' failed confinement.");
        }

        return null;
    }

    public void EnsureConfinedDirectory(string rootDirectory, string directoryPath)
    {
        string rootNorm = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string targetNorm = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.Equals(rootNorm, targetNorm, StringComparison.OrdinalIgnoreCase)
            && !targetNorm.StartsWith(rootNorm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"Directory '{directoryPath}' is outside '{rootDirectory}'.");
        }

        if (!Directory.Exists(targetNorm))
        {
            Directory.CreateDirectory(targetNorm);
        }

        if (!IsRealPathConfined(rootNorm, targetNorm, allowEqual: true))
        {
            throw new IOException($"Directory '{directoryPath}' failed confinement or reparse check.");
        }
    }

    public FileStream OpenVerifiedFileStreamForRead(string rootDirectory, string filePath, FileShare share = FileShare.Read)
    {
        if (!IsRealPathConfined(rootDirectory, filePath, allowEqual: false))
        {
            throw new IOException($"File '{filePath}' is a reparse point or outside '{rootDirectory}'.");
        }

        return new FileStream(filePath, FileMode.Open, FileAccess.Read, share == FileShare.None ? FileShare.None : FileShare.Read);
    }

    public void WriteDurableExclusiveText(
        string rootDirectory,
        string targetDirectory,
        string fileName,
        string tempDirectory,
        string contents,
        bool replaceIfExists = true)
    {
        ValidateLeafName(fileName);
        EnsureConfinedDirectory(rootDirectory, targetDirectory);
        EnsureConfinedDirectory(rootDirectory, tempDirectory);

        string destPath = Path.Combine(targetDirectory, fileName);
        if (File.Exists(destPath) && !IsRealPathConfined(rootDirectory, destPath, allowEqual: false))
        {
            throw new IOException($"Destination '{destPath}' is unsafe.");
        }

        string tempPath = Path.Combine(tempDirectory, $"nautic-tx-{Guid.NewGuid():N}.tmp");
        byte[] bytes = Encoding.UTF8.GetBytes(contents);
        bool created = false;
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                created = true;
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            MoveWithShortRetry(tempPath, destPath, replaceIfExists);
        }
        catch
        {
            if (created)
            {
                TryDeleteTempFile(tempPath);
            }

            throw;
        }
    }

    public void CopyVerifiedAndPublish(
        string sourceRootDirectory,
        string sourceFilePath,
        string destRootDirectory,
        string destDirectory,
        string destFileName,
        string tempRootDirectory,
        string tempDirectory,
        bool replaceIfExists,
        long? expectedSize,
        string? expectedSha256)
    {
        ValidateLeafName(destFileName);
        EnsureConfinedDirectory(destRootDirectory, destDirectory);
        EnsureConfinedDirectory(tempRootDirectory, tempDirectory);

        string destPath = Path.Combine(destDirectory, destFileName);
        if (File.Exists(destPath) && !IsRealPathConfined(destRootDirectory, destPath, allowEqual: false))
        {
            throw new IOException($"Destination '{destPath}' failed confinement check.");
        }

        string tempPath = Path.Combine(tempDirectory, $"nautic-swap-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (FileStream src = OpenVerifiedFileStreamForRead(sourceRootDirectory, sourceFilePath, FileShare.Read))
            using (var dst = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough))
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                created = true;
                byte[] buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (expectedSize is { } limit && total > limit)
                    {
                        throw new IOException($"Source file '{Path.GetFileName(sourceFilePath)}' exceeded expected size.");
                    }

                    dst.Write(buffer, 0, read);
                    hasher.AppendData(buffer, 0, read);
                }

                string actualHash = Convert.ToHexStringLower(hasher.GetHashAndReset());
                if (expectedSize is { } expectedLen && total != expectedLen)
                {
                    throw new IOException($"Source file '{Path.GetFileName(sourceFilePath)}' size mismatch.");
                }

                if (!string.IsNullOrEmpty(expectedSha256)
                    && !string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"Source file '{Path.GetFileName(sourceFilePath)}' failed SHA-256 verification during copy.");
                }

                dst.Flush(flushToDisk: true);
            }

            MoveWithShortRetry(tempPath, destPath, replaceIfExists);
        }
        catch
        {
            if (created)
            {
                TryDeleteTempFile(tempPath);
            }

            throw;
        }
    }

    public void MoveVerifiedFile(
        string sourceRootDirectory,
        string sourceFilePath,
        string destRootDirectory,
        string destDirectory,
        string destFileName,
        bool replaceIfExists,
        long? expectedSize,
        string? expectedSha256)
    {
        ValidateLeafName(destFileName);
        EnsureConfinedDirectory(destRootDirectory, destDirectory);

        if (!File.Exists(sourceFilePath) || !IsRealPathConfined(sourceRootDirectory, sourceFilePath, allowEqual: false))
        {
            throw new IOException($"Source file '{sourceFilePath}' failed confinement check.");
        }

        if (expectedSize is not null || !string.IsNullOrEmpty(expectedSha256))
        {
            using FileStream stream = OpenVerifiedFileStreamForRead(sourceRootDirectory, sourceFilePath, FileShare.None);
            if (!StreamMatchesIntegrity(stream, expectedSize, expectedSha256))
            {
                throw new IOException($"Source file '{Path.GetFileName(sourceFilePath)}' failed integrity check before move.");
            }
        }

        string destPath = Path.Combine(destDirectory, destFileName);
        MoveWithShortRetry(sourceFilePath, destPath, replaceIfExists);
    }

    public bool DeleteVerifiedFile(
        string rootDirectory,
        string filePath,
        long? expectedSize,
        string? expectedSha256)
    {
        if (!File.Exists(filePath) || !IsRealPathConfined(rootDirectory, filePath, allowEqual: false))
        {
            throw new IOException($"File '{filePath}' failed confinement check.");
        }

        if (expectedSize is not null || !string.IsNullOrEmpty(expectedSha256))
        {
            using FileStream stream = OpenVerifiedFileStreamForRead(rootDirectory, filePath, FileShare.None);
            if (!StreamMatchesIntegrity(stream, expectedSize, expectedSha256))
            {
                return false;
            }
        }

        File.Delete(filePath);
        return true;
    }

    public void ExtractStreamToExclusiveFile(
        string rootDirectory,
        string targetDirectory,
        string fileName,
        Stream source,
        long maxEntryBytes,
        ref long totalBytes,
        long maxTotalBytes,
        out long writtenBytes,
        out string sha256Hex,
        MemoryStream? captureBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ValidateLeafName(fileName);
        EnsureConfinedDirectory(rootDirectory, targetDirectory);

        string destPath = Path.Combine(targetDirectory, fileName);
        using var target = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        byte[] buffer = new byte[81920];
        long entryBytes = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entryBytes += read;
            totalBytes += read;
            if (entryBytes > maxEntryBytes || totalBytes > maxTotalBytes)
            {
                throw new InvalidDataException("Update archive exceeds maximum uncompressed size.");
            }

            target.Write(buffer, 0, read);
            hasher.AppendData(buffer, 0, read);
            captureBytes?.Write(buffer, 0, read);
        }

        target.Flush(flushToDisk: false);
        if (!IsRealPathConfined(rootDirectory, destPath, allowEqual: false))
        {
            throw new IOException($"Extracted file '{fileName}' failed real-path confinement check.");
        }

        writtenBytes = entryBytes;
        sha256Hex = Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    public bool SafeDeleteDirectoryTree(string authorizedParentDir, string targetDir)
    {
        if (!Directory.Exists(targetDir))
        {
            return true;
        }

        if (!IsRealPathConfined(authorizedParentDir, targetDir, allowEqual: false))
        {
            return false;
        }

        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(targetDir))
            {
                if (isReparsePoint(entry) || !IsRealPathConfined(targetDir, entry, allowEqual: false))
                {
                    return false;
                }

                if (Directory.Exists(entry))
                {
                    if (!SafeDeleteDirectoryTree(targetDir, entry))
                    {
                        return false;
                    }
                }
                else
                {
                    File.Delete(entry);
                }
            }

            Directory.Delete(targetDir, recursive: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool SafeDeleteEmptyDirectory(string authorizedParentDir, string targetDir)
    {
        try
        {
            if (!Directory.Exists(targetDir) || !IsRealPathConfined(authorizedParentDir, targetDir, allowEqual: false))
            {
                return false;
            }

            if (Directory.EnumerateFileSystemEntries(targetDir).Any())
            {
                return false;
            }

            Directory.Delete(targetDir, recursive: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool StreamMatchesIntegrity(Stream stream, long? expectedSize, string? expectedSha256)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (expectedSize is { } limit && total > limit)
            {
                return false;
            }

            hasher.AppendData(buffer, 0, read);
        }

        if (expectedSize is { } expectedLen && total != expectedLen)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(expectedSha256))
        {
            string actual = Convert.ToHexStringLower(hasher.GetHashAndReset());
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateLeafName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName is "." or ".."
            || fileName.Contains('\\', StringComparison.Ordinal)
            || fileName.Contains('/', StringComparison.Ordinal)
            || fileName.Contains(':', StringComparison.Ordinal)
            || fileName.Contains('\0', StringComparison.Ordinal))
        {
            throw new IOException($"Invalid leaf filename '{fileName}'.");
        }
    }

    private static void MoveWithShortRetry(string source, string destination, bool overwrite)
    {
        const int maxAttempts = 6;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < maxAttempts)
            {
                Thread.Sleep(attempt * 150);
            }
        }
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
