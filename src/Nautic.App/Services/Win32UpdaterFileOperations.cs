using System.Diagnostics;
using System.Security.Cryptography;
using System.IO;
using Nautic.Core.Updates;
using Nautic.Platform.Windows;

namespace Nautic.App.Services;

internal sealed class Win32UpdaterFileOperations : IUpdaterFileOperations
{
    public static Win32UpdaterFileOperations Instance { get; } = new();

    private Win32UpdaterFileOperations()
    {
    }

    public bool StartVerifiedRunner(string installDirectory, UpdateManifest original, params string[] arguments)
    {
        string runner = UpdateInstaller.RunnerDirectory(installDirectory);
        using IDisposable runnerGuard = GuardDirectory(installDirectory, runner);
        var folderGuards = new List<IDisposable>();
        var handles = new List<FileStream>();
        try
        {
            ManifestFileEntry[] files = [.. UpdateInstaller.RunnerFiles(original)];
            if (!files.Any(static f => f.Path == "Nautic Updater.exe"))
            {
                return false;
            }

            foreach (string folder in files.Select(f => Path.GetDirectoryName(UpdateManifest.ToFullPath(runner, f.Path))!)
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                folderGuards.Add(GuardDirectory(runner, folder));
            }

            foreach (ManifestFileEntry expected in files)
            {
                FileStream stream = OpenVerifiedFileStreamForRead(runner, UpdateManifest.ToFullPath(runner, expected.Path));
                handles.Add(stream);
                if (stream.Length != expected.Size
                    || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), expected.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            var start = new ProcessStartInfo(Path.Combine(runner, "Nautic Updater.exe"))
            {
                UseShellExecute = false,
                WorkingDirectory = runner,
            };
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using Process? process = Process.Start(start);
            return process is not null;
        }
        finally
        {
            foreach (FileStream stream in handles)
            {
                stream.Dispose();
            }

            foreach (IDisposable guard in folderGuards)
            {
                guard.Dispose();
            }
        }
    }

    public bool IsReparsePoint(string path) => UpdaterWin32.IsReparsePoint(path);

    public bool IsRealPathConfined(string rootDirectory, string candidatePath, bool allowEqual = false) =>
        UpdaterWin32.IsRealPathConfinedToRoot(rootDirectory, candidatePath, allowEqual);

    public string? TryGetDirectoryIdentityKey(string directory) =>
        UpdaterWin32.TryGetDirectoryLockKey(directory);

    public IDisposable GuardDirectory(string rootDirectory, string directoryPath) =>
        UpdaterWin32.GuardDirectory(rootDirectory, directoryPath);

    public void EnsureConfinedDirectory(string rootDirectory, string directoryPath) =>
        UpdaterWin32.EnsureConfinedDirectory(rootDirectory, directoryPath);

    public FileStream OpenVerifiedFileStreamForRead(string rootDirectory, string filePath, FileShare share = FileShare.Read) =>
        UpdaterWin32.OpenVerifiedFileStreamForRead(rootDirectory, filePath, share);

    public void WriteDurableExclusiveText(
        string rootDirectory,
        string targetDirectory,
        string fileName,
        string tempDirectory,
        string contents,
        bool replaceIfExists = true) =>
        UpdaterWin32.WriteDurableExclusiveText(rootDirectory, targetDirectory, fileName, tempDirectory, contents, replaceIfExists);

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
        string? expectedSha256) =>
        UpdaterWin32.CopyVerifiedAndPublish(
            sourceRootDirectory,
            sourceFilePath,
            destRootDirectory,
            destDirectory,
            destFileName,
            tempRootDirectory,
            tempDirectory,
            replaceIfExists,
            expectedSize,
            expectedSha256);

    public void MoveVerifiedFile(
        string sourceRootDirectory,
        string sourceFilePath,
        string destRootDirectory,
        string destDirectory,
        string destFileName,
        bool replaceIfExists,
        long? expectedSize,
        string? expectedSha256) =>
        UpdaterWin32.MoveVerifiedFile(
            sourceRootDirectory,
            sourceFilePath,
            destRootDirectory,
            destDirectory,
            destFileName,
            replaceIfExists,
            expectedSize,
            expectedSha256);

    public bool DeleteVerifiedFile(
        string rootDirectory,
        string filePath,
        long? expectedSize,
        string? expectedSha256) =>
        UpdaterWin32.DeleteVerifiedFile(rootDirectory, filePath, expectedSize, expectedSha256);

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
        CancellationToken cancellationToken) =>
        UpdaterWin32.ExtractStreamToExclusiveFile(
            rootDirectory,
            targetDirectory,
            fileName,
            source,
            maxEntryBytes,
            ref totalBytes,
            maxTotalBytes,
            out writtenBytes,
            out sha256Hex,
            captureBytes,
            cancellationToken);

    public bool SafeDeleteDirectoryTree(string authorizedParentDir, string targetDir) =>
        UpdaterWin32.SafeDeleteDirectoryTree(authorizedParentDir, targetDir);

    public bool SafeDeleteEmptyDirectory(string authorizedParentDir, string targetDir) =>
        UpdaterWin32.SafeDeleteEmptyDirectory(authorizedParentDir, targetDir);
}
