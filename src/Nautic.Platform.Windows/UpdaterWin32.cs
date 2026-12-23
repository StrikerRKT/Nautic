using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nautic.Platform.Windows;

public sealed record VerifiedProcessInfo(int ProcessId, string ExecutablePath, long? StartTimeUtcTicks);

public sealed record VerifiedProcessScan(
    IReadOnlyList<VerifiedProcessInfo> Processes,
    bool HasInaccessibleMatchingProcess);

public sealed record FileSystemIdentity(uint VolumeSerialNumber, ulong FileIndex, string FinalPath);

public static unsafe partial class UpdaterWin32
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x00100000;
    private const uint WaitTimeout = 0x00000102;
    private const uint ScClose = 0xF060;
    private const uint MfByCommand = 0x00000000;
    private const uint MfEnabled = 0x00000000;
    private const uint MfGrayed = 0x00000001;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint InvalidFileAttributes = 0xFFFFFFFF;
    private const uint FileShareNone = 0x00000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareReadWrite = FileShareRead | FileShareWrite;
    private const uint FileReadData = 0x00000001;
    private const uint FileReadAttributes = 0x00000080;
    private const uint DeleteAccess = 0x00010000;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint VolumeNameDos = 0x0;
    private const int NtFileRenameInformation = 10;
    private const int FileDispositionInfoClass = 4;
    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private static readonly nint InvalidHandleValue = -1;

    private const uint ListDirectory = 0x00000001;
    private const uint NtOpen = 1;
    private const uint NtCreate = 2;
    private const uint NtOpenIf = 3;
    private const uint NtDirectory = 0x00000001;
    private const uint NtWriteThrough = 0x00000002;
    private const uint NtSynchronous = 0x00000020;
    private const uint NtNonDirectory = 0x00000040;
    private const uint ObjCaseInsensitive = 0x00000040;
    private const uint ObjDontReparse = 0x00001000;

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public char* Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public uint Length;
        public nint RootDirectory;
        public UnicodeString* ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor;
        public nint SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public nint Status;
        public nuint Information;
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtCreateFile(
        out nint handle, uint access, ObjectAttributes* attributes, out IoStatusBlock ioStatus,
        nint allocationSize, uint fileAttributes, uint share, uint disposition, uint options,
        nint eaBuffer, uint eaLength);

    [LibraryImport("ntdll.dll")]
    private static partial int NtSetInformationFile(
        nint handle, out IoStatusBlock ioStatus, byte* fileInformation, uint length, int informationClass);

    [LibraryImport("ntdll.dll")]
    private static partial uint RtlNtStatusToDosError(int status);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;

        public readonly long ToUtcTicks()
        {
            long ft = ((long)High << 32) | Low;
            return DateTime.FromFileTimeUtc(ft).Ticks;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public FileTime CreationTime;
        public FileTime LastAccessTime;
        public FileTime LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint process, uint flags, char* exeName, ref uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint process, out FileTime creation, out FileTime exit, out FileTime kernel, out FileTime user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFileAttributes(string fileName);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        nint securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static partial uint GetFinalPathNameByHandle(nint fileHandle, char* pathBuffer, uint bufferLength, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(nint fileHandle, out ByHandleFileInformation info);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(
        nint fileHandle,
        int fileInformationClass,
        void* fileInformation,
        uint bufferSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlushFileBuffers(nint fileHandle);

    [LibraryImport("user32.dll")]
    private static partial nint GetSystemMenu(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool revert);

    [LibraryImport("user32.dll")]
    private static partial uint EnableMenuItem(nint menu, uint itemId, uint enableFlags);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint hwnd, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowEnabled(nint hwnd);

    public static bool SetCloseButtonEnabled(nint hwnd, bool enabled)
    {
        if (hwnd == 0)
        {
            return false;
        }

        nint menu = GetSystemMenu(hwnd, revert: false);
        return menu != 0 && EnableMenuItem(menu, ScClose, MfByCommand | (enabled ? MfEnabled : MfGrayed)) != 0xFFFFFFFF;
    }

    public static bool IsReparsePoint(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        uint attrs = GetFileAttributes(path);
        return attrs != InvalidFileAttributes && (attrs & FileAttributeReparsePoint) != 0;
    }

    public static FileSystemIdentity? TryGetVerifiedIdentity(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        nint leafHandle = CreateFile(
            path,
            0,
            FileShareReadWrite,
            0,
            OpenExisting,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint,
            0);
        if (leafHandle == InvalidHandleValue || leafHandle == 0)
        {
            return null;
        }

        try
        {
            if (!GetFileInformationByHandle(leafHandle, out ByHandleFileInformation info))
            {
                return null;
            }

            if ((info.FileAttributes & FileAttributeReparsePoint) != 0)
            {
                return null;
            }

            var buffer = new char[1024];
            fixed (char* ptr = buffer)
            {
                uint len = GetFinalPathNameByHandle(leafHandle, ptr, (uint)buffer.Length, VolumeNameDos);
                if (len == 0 || len >= buffer.Length)
                {
                    return null;
                }

                string finalPath = NormalizeFinalDosPath(new string(buffer, 0, (int)len));
                ulong fileIndex = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
                return new FileSystemIdentity(info.VolumeSerialNumber, fileIndex, finalPath);
            }
        }
        finally
        {
            CloseHandle(leafHandle);
        }
    }

    public static string? TryGetDirectoryLockKey(string directory)
    {
        FileSystemIdentity? id = TryGetVerifiedIdentity(directory);
        return id is null ? null : $"{id.VolumeSerialNumber:X8}:{id.FileIndex:X16}";
    }

    public static string? TryResolvePhysicalDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        nint raw = CreateFile(directory, 0, FileShareReadWrite, 0, OpenExisting, FileFlagBackupSemantics, 0);
        if (raw == InvalidHandleValue || raw == 0)
        {
            return null;
        }

        using var handle = new SafeFileHandle(raw, ownsHandle: true);
        return TryGetIdentityFromOpenHandle(handle, out FileSystemIdentity? identity, out uint attributes)
            && identity is not null
            && (attributes & FileAttributeDirectory) != 0
                ? Path.TrimEndingDirectorySeparator(identity.FinalPath)
                : null;
    }

    public static bool IsRealPathConfinedToRoot(string rootDirectory, string candidatePath, bool allowEqual = false)
    {
        FileSystemIdentity? rootId = TryGetVerifiedIdentity(rootDirectory);
        FileSystemIdentity? candId = TryGetVerifiedIdentity(candidatePath);
        if (rootId is null || candId is null)
        {
            return false;
        }

        string rootNorm = rootId.FinalPath.TrimEnd('\\');
        string candNorm = candId.FinalPath.TrimEnd('\\');

        if (allowEqual && string.Equals(candNorm, rootNorm, StringComparison.OrdinalIgnoreCase))
        {
            return rootId.VolumeSerialNumber == candId.VolumeSerialNumber && rootId.FileIndex == candId.FileIndex;
        }

        return candNorm.StartsWith(rootNorm + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public static IDisposable GuardDirectory(string rootDirectory, string directoryPath) =>
        OpenDirectoryChain(rootDirectory, directoryPath);

    public static void EnsureConfinedDirectory(string rootDirectory, string directoryPath)
    {
        using DirectoryChain chain = OpenDirectoryChain(rootDirectory, directoryPath, create: true);
    }

    private sealed class DirectoryChain : IDisposable
    {
        private readonly List<SafeFileHandle> handles = [];

        public SafeFileHandle Leaf => handles[^1];

        public void Add(SafeFileHandle handle) => handles.Add(handle);

        public void Dispose()
        {
            for (int i = handles.Count - 1; i >= 0; i--)
            {
                handles[i].Dispose();
            }
        }
    }

    private static DirectoryChain OpenDirectoryChain(string rootDirectory, string directoryPath, bool create = false)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
        string relative = Path.GetRelativePath(root, target);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith("..\\", StringComparison.Ordinal))
        {
            throw new IOException($"Directory '{target}' is outside '{root}'.");
        }

        string volume = Path.GetPathRoot(target)!;
        if (volume.Length != 3 || volume[1] != ':')
        {
            throw new IOException("Updater file operations require a locally mounted drive.");
        }

        var chain = new DirectoryChain();
        try
        {
            nint raw = CreateFile(volume, ListDirectory | FileReadAttributes | Synchronize, FileShareReadWrite,
                0, OpenExisting, FileFlagBackupSemantics | FileFlagOpenReparsePoint, 0);
            if (raw == InvalidHandleValue || raw == 0)
            {
                throw OpenError(volume, (uint)Marshal.GetLastPInvokeError());
            }

            chain.Add(new SafeFileHandle(raw, ownsHandle: true));
            VerifyHandle(chain.Leaf, volume, directory: true);
            string current = volume;
            foreach (string component in target[volume.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, component);
                bool belowRoot = current.Length > root.Length && current.StartsWith(
                    Path.EndsInDirectorySeparator(root) ? root : root + "\\", StringComparison.OrdinalIgnoreCase);
                SafeFileHandle child = OpenRelative(chain.Leaf, component, ListDirectory | FileReadAttributes,
                    FileShareReadWrite, create && belowRoot ? NtOpenIf : NtOpen, NtDirectory);
                chain.Add(child);
                VerifyHandle(child, current, directory: true);
            }

            return chain;
        }
        catch
        {
            chain.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenRelative(
        SafeFileHandle parent, string name, uint access, uint share, uint disposition, uint options)
    {
        ValidateLeafFileName(name);
        fixed (char* chars = name)
        {
            ushort byteLength = checked((ushort)(name.Length * sizeof(char)));
            var unicode = new UnicodeString { Length = byteLength, MaximumLength = byteLength, Buffer = chars };
            var attributes = new ObjectAttributes
            {
                Length = (uint)sizeof(ObjectAttributes),
                RootDirectory = parent.DangerousGetHandle(),
                ObjectName = &unicode,
                Attributes = ObjCaseInsensitive | ObjDontReparse,
            };
            int status = NtCreateFile(out nint raw, access | Synchronize, &attributes, out _, 0,
                0, share, disposition, options | NtSynchronous | FileFlagOpenReparsePoint, 0, 0);
            if (status < 0)
            {
                throw OpenError(name, RtlNtStatusToDosError(status));
            }

            return new SafeFileHandle(raw, ownsHandle: true);
        }
    }

    private static Exception OpenError(string path, uint error) => error switch
    {
        2 => new FileNotFoundException($"Path '{path}' does not exist.", path),
        3 => new DirectoryNotFoundException($"Parent of '{path}' does not exist."),
        ErrorAccessDenied => new UnauthorizedAccessException($"Access denied opening '{path}'."),
        _ => new IOException($"Could not open '{path}' (Win32 error {error}).", unchecked((int)(0x80070000u | error))),
    };

    private static FileSystemIdentity VerifyHandle(SafeFileHandle handle, string path, bool directory)
    {
        if (!TryGetIdentityFromOpenHandle(handle, out FileSystemIdentity? identity, out uint attributes)
            || identity is null || (attributes & FileAttributeReparsePoint) != 0
            || ((attributes & FileAttributeDirectory) != 0) != directory
            || !string.Equals(Path.TrimEndingDirectorySeparator(identity.FinalPath),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"Unexpected file system identity for '{path}'.");
        }

        return identity;
    }

    public static FileStream OpenUpdaterLog(string directory, string fileName)
    {
        string volume = Path.GetPathRoot(directory)!;
        EnsureConfinedDirectory(volume, directory);
        using DirectoryChain parent = OpenDirectoryChain(volume, directory);
        SafeFileHandle handle = OpenRelative(parent.Leaf, fileName, GenericWrite | FileReadAttributes,
            FileShareRead, NtOpenIf, NtNonDirectory);
        try
        {
            VerifyHandle(handle, Path.Combine(directory, fileName), directory: false);
            var stream = new FileStream(handle, FileAccess.Write);
            stream.Seek(0, SeekOrigin.End);
            return stream;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static FileStream OpenVerifiedFileStreamForRead(
        string rootDirectory,
        string filePath,
        FileShare share = FileShare.Read)
    {
        SafeFileHandle handle = OpenVerifiedExistingFileHandle(
            rootDirectory,
            filePath,
            GenericRead,
            share == FileShare.None ? FileShareNone : FileShareRead,
            out _);
        return new FileStream(handle, FileAccess.Read);
    }

    public static SafeFileHandle OpenVerifiedExistingFileHandle(
        string rootDirectory,
        string filePath,
        uint desiredAccess,
        uint shareMode,
        out FileSystemIdentity identity)
    {
        string fullPath = Path.GetFullPath(filePath);
        using DirectoryChain parent = OpenDirectoryChain(rootDirectory, Path.GetDirectoryName(fullPath)!);
        SafeFileHandle handle = OpenRelative(parent.Leaf, Path.GetFileName(fullPath),
            desiredAccess, shareMode, NtOpen, NtNonDirectory);
        try
        {
            identity = VerifyHandle(handle, fullPath, directory: false);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static SafeFileHandle CreateExclusiveFileHandle(
        string rootDirectory,
        string parentDirectory,
        string fileName,
        bool writeThrough,
        out FileSystemIdentity identity)
    {
        ValidateLeafFileName(fileName);

        using DirectoryChain parent = OpenDirectoryChain(rootDirectory, parentDirectory);
        string fullPath = Path.Combine(parentDirectory, fileName);
        SafeFileHandle handle = OpenRelative(parent.Leaf, fileName, GenericRead | GenericWrite | DeleteAccess,
            FileShareNone, NtCreate, NtNonDirectory | (writeThrough ? NtWriteThrough : 0));
        try
        {
            identity = VerifyHandle(handle, fullPath, directory: false);
            return handle;
        }
        catch
        {
            TryMarkHandleForDelete(handle);
            handle.Dispose();
            throw;
        }
    }

    public static void RenameOpenHandleIntoVerifiedDirectory(
        SafeFileHandle openFileHandle,
        string destRootDirectory,
        string destParentDirectory,
        string destFileName,
        bool replaceIfExists)
    {
        ArgumentNullException.ThrowIfNull(openFileHandle);
        ValidateLeafFileName(destFileName);

        const int maxAttempts = 6;
        for (int attempt = 1; ; attempt++)
        {
            using DirectoryChain parent = OpenDirectoryChain(destRootDirectory, destParentDirectory);
            if (replaceIfExists)
            {
                try
                {
                    using SafeFileHandle existing = OpenRelative(parent.Leaf, destFileName, FileReadAttributes,
                        FileShareReadWrite, NtOpen, NtNonDirectory);
                    VerifyHandle(existing, Path.Combine(destParentDirectory, destFileName), directory: false);
                }
                catch (FileNotFoundException)
                {
                }
            }

            if (TrySetFileRenameInfo(openFileHandle, parent.Leaf, destFileName, replaceIfExists, out int win32Error))
            {
                return;
            }

            if ((win32Error is ErrorSharingViolation or ErrorLockViolation or ErrorAccessDenied) && attempt < maxAttempts)
            {
                Thread.Sleep(attempt * 150);
                continue;
            }

            if (win32Error == ErrorAccessDenied)
            {
                throw new UnauthorizedAccessException($"Access denied publishing '{destFileName}' into '{destParentDirectory}' (Win32 error {win32Error}).");
            }

            throw new IOException($"Failed to publish '{destFileName}' into '{destParentDirectory}' (Win32 error {win32Error}).");
        }
    }

    public static void WriteDurableExclusiveText(
        string rootDirectory,
        string targetDirectory,
        string fileName,
        string tempDirectory,
        string contents,
        bool replaceIfExists = true)
    {
        EnsureConfinedDirectory(rootDirectory, targetDirectory);
        EnsureConfinedDirectory(rootDirectory, tempDirectory);

        string tempName = $"nautic-tx-{Guid.NewGuid():N}.tmp";
        using SafeFileHandle tempHandle = CreateExclusiveFileHandle(
            rootDirectory,
            tempDirectory,
            tempName,
            writeThrough: true,
            out _);

        bool published = false;
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(contents);
            if (bytes.Length > 0)
            {
                RandomAccess.Write(tempHandle, bytes, 0);
            }

            if (!FlushFileBuffers(tempHandle.DangerousGetHandle()))
            {
                int flushErr = Marshal.GetLastPInvokeError();
                throw new IOException($"FlushFileBuffers failed for '{fileName}' (Win32 error {flushErr}).");
            }

            RenameOpenHandleIntoVerifiedDirectory(
                tempHandle,
                rootDirectory,
                targetDirectory,
                fileName,
                replaceIfExists);
            published = true;
        }
        finally
        {
            if (!published)
            {
                TryMarkHandleForDelete(tempHandle);
            }
        }
    }

    public static void CopyVerifiedAndPublish(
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
        EnsureConfinedDirectory(destRootDirectory, destDirectory);
        EnsureConfinedDirectory(tempRootDirectory, tempDirectory);

        using SafeFileHandle srcHandle = OpenVerifiedExistingFileHandle(
            sourceRootDirectory,
            sourceFilePath,
            GenericRead,
            FileShareRead,
            out _);

        string tempName = $"nautic-swap-{Guid.NewGuid():N}.tmp";
        using SafeFileHandle tempHandle = CreateExclusiveFileHandle(
            tempRootDirectory,
            tempDirectory,
            tempName,
            writeThrough: true,
            out _);

        bool published = false;
        try
        {
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = RandomAccess.Read(srcHandle, buffer, total)) > 0)
                {
                    long nextTotal = total + read;
                    if (expectedSize is { } limit && nextTotal > limit)
                    {
                        throw new IOException($"Source file '{Path.GetFileName(sourceFilePath)}' exceeded expected size.");
                    }

                    RandomAccess.Write(tempHandle, buffer.AsSpan(0, read), total);
                    hasher.AppendData(buffer, 0, read);
                    total = nextTotal;
                }

                string actualHash = Convert.ToHexStringLower(hasher.GetHashAndReset());
                if (expectedSize is { } expectedLen && total != expectedLen)
                {
                    throw new IOException($"Source file '{Path.GetFileName(sourceFilePath)}' size mismatch ({total} != {expectedLen}).");
                }

                if (!string.IsNullOrEmpty(expectedSha256)
                    && !string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"Source file '{Path.GetFileName(sourceFilePath)}' failed SHA-256 verification during copy.");
                }
            }

            if (!FlushFileBuffers(tempHandle.DangerousGetHandle()))
            {
                int flushErr = Marshal.GetLastPInvokeError();
                throw new IOException($"FlushFileBuffers failed for '{destFileName}' (Win32 error {flushErr}).");
            }

            RenameOpenHandleIntoVerifiedDirectory(
                tempHandle,
                destRootDirectory,
                destDirectory,
                destFileName,
                replaceIfExists);
            published = true;
        }
        finally
        {
            if (!published)
            {
                TryMarkHandleForDelete(tempHandle);
            }
        }
    }

    public static void MoveVerifiedFile(
        string sourceRootDirectory,
        string sourceFilePath,
        string destRootDirectory,
        string destDirectory,
        string destFileName,
        bool replaceIfExists,
        long? expectedSize,
        string? expectedSha256)
    {
        EnsureConfinedDirectory(destRootDirectory, destDirectory);

        const int maxAttempts = 6;
        for (int attempt = 1; ; attempt++)
        {
            SafeFileHandle? srcHandle = null;
            try
            {
                srcHandle = OpenVerifiedExistingFileHandle(
                    sourceRootDirectory,
                    sourceFilePath,
                    GenericRead | DeleteAccess,
                    FileShareNone,
                    out _);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < maxAttempts)
            {
                Thread.Sleep(attempt * 150);
                continue;
            }

            using (srcHandle)
            {
                if (expectedSize is not null || !string.IsNullOrEmpty(expectedSha256))
                {
                    VerifyOpenHandleIntegrity(srcHandle, Path.GetFileName(sourceFilePath), expectedSize, expectedSha256);
                }

                RenameOpenHandleIntoVerifiedDirectory(
                    srcHandle,
                    destRootDirectory,
                    destDirectory,
                    destFileName,
                    replaceIfExists);
                return;
            }
        }
    }

    public static bool DeleteVerifiedFile(
        string rootDirectory,
        string filePath,
        long? expectedSize,
        string? expectedSha256)
    {
        using SafeFileHandle handle = OpenVerifiedExistingFileHandle(
            rootDirectory,
            filePath,
            GenericRead | DeleteAccess,
            FileShareNone,
            out _);

        if (expectedSize is not null || !string.IsNullOrEmpty(expectedSha256))
        {
            if (!OpenHandleMatchesIntegrity(handle, expectedSize, expectedSha256))
            {
                return false;
            }
        }

        if (!TryMarkHandleForDelete(handle))
        {
            int err = Marshal.GetLastPInvokeError();
            throw new IOException($"Could not delete verified file '{filePath}' (Win32 error {err}).");
        }

        return true;
    }

    public static void ExtractStreamToExclusiveFile(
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
        EnsureConfinedDirectory(rootDirectory, targetDirectory);

        using SafeFileHandle handle = CreateExclusiveFileHandle(
            rootDirectory,
            targetDirectory,
            fileName,
            writeThrough: false,
            out _);

        bool completed = false;
        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            byte[] buffer = new byte[81920];
            long entryBytes = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long nextEntryBytes = entryBytes + read;
                long nextTotalBytes = totalBytes + read;
                if (nextEntryBytes > maxEntryBytes || nextTotalBytes > maxTotalBytes)
                {
                    throw new InvalidDataException("Archive entry or total uncompressed size exceeds safety limits.");
                }

                RandomAccess.Write(handle, buffer.AsSpan(0, read), entryBytes);
                hasher.AppendData(buffer, 0, read);
                captureBytes?.Write(buffer, 0, read);
                entryBytes = nextEntryBytes;
                totalBytes = nextTotalBytes;
            }

            writtenBytes = entryBytes;
            sha256Hex = Convert.ToHexStringLower(hasher.GetHashAndReset());
            completed = true;
        }
        finally
        {
            if (!completed)
            {
                TryMarkHandleForDelete(handle);
            }
        }
    }

    public static bool SafeDeleteDirectoryTree(string authorizedParentDir, string targetDir)
    {
        return DeleteDirectory(authorizedParentDir, targetDir, recursive: true, absentIsSuccess: true);
    }

    public static bool SafeDeleteEmptyDirectory(string authorizedParentDir, string targetDir) =>
        DeleteDirectory(authorizedParentDir, targetDir, recursive: false, absentIsSuccess: false);

    private static bool DeleteDirectory(string authorizedParentDir, string targetDir, bool recursive, bool absentIsSuccess)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDir));
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(authorizedParentDir));
        if (string.Equals(target, root, StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(target) is not { } parentPath)
        {
            return false;
        }

        bool opened = false;
        try
        {
            using DirectoryChain parent = OpenDirectoryChain(root, parentPath);
            using SafeFileHandle directory = OpenRelative(parent.Leaf, Path.GetFileName(target),
                ListDirectory | FileReadAttributes | DeleteAccess, FileShareReadWrite, NtOpen, NtDirectory);
            opened = true;
            VerifyHandle(directory, target, directory: true);
            return DeleteOpenedDirectory(directory, target, recursive);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return !opened && absentIsSuccess;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool DeleteOpenedDirectory(SafeFileHandle directory, string path, bool recursive)
    {
        if (recursive)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(path))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                using SafeFileHandle child = OpenRelative(directory, Path.GetFileName(entry),
                    DeleteAccess | FileReadAttributes | (isDirectory ? ListDirectory : FileReadData),
                    FileShareReadWrite, NtOpen, isDirectory ? NtDirectory : NtNonDirectory);
                VerifyHandle(child, entry, directory: isDirectory);
                if (!(isDirectory ? DeleteOpenedDirectory(child, entry, recursive: true) : TryMarkHandleForDelete(child)))
                {
                    return false;
                }
            }
        }

        if (!TryMarkHandleForDelete(directory))
        {
            return false;
        }

        return true;
    }

    public static long? TryGetProcessStartTimeUtcTicks(int processId)
    {
        if (processId <= 0)
        {
            return null;
        }

        nint handle = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            return GetProcessTimes(handle, out FileTime created, out _, out _, out _)
                ? created.ToUtcTicks()
                : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static bool VerifyProcessInDirectory(
        int processId,
        long? expectedStartTimeUtcTicks,
        string installDirectory,
        IReadOnlySet<string> allowedExecutables)
    {
        if (processId <= 0)
        {
            return false;
        }

        FileSystemIdentity? rootId = TryGetVerifiedIdentity(installDirectory);
        if (rootId is null)
        {
            return false;
        }

        nint handle = OpenProcess(ProcessQueryLimitedInformation | Synchronize, inheritHandle: false, (uint)processId);
        if (handle == 0)
        {
            return false;
        }

        try
        {
            if (WaitForSingleObject(handle, 0) != WaitTimeout)
            {
                return false;
            }

            if (expectedStartTimeUtcTicks is { } expectedTicks)
            {
                if (!GetProcessTimes(handle, out FileTime created, out _, out _, out _)
                    || Math.Abs(created.ToUtcTicks() - expectedTicks) > TimeSpan.FromSeconds(1).Ticks)
                {
                    return false;
                }
            }

            string? imagePath = QueryImagePathFromHandle(handle);
            return imagePath is not null && IsExecutableInsideRoot(imagePath, rootId.FinalPath, allowedExecutables);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static VerifiedProcessScan ScanVerifiedProcessesInDirectory(
        string installDirectory,
        IReadOnlySet<string> allowedExecutables,
        int excludeProcessId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);
        ArgumentNullException.ThrowIfNull(allowedExecutables);

        FileSystemIdentity? rootId = TryGetVerifiedIdentity(installDirectory);
        if (rootId is null)
        {
            return new VerifiedProcessScan([], HasInaccessibleMatchingProcess: true);
        }

        var allowedProcessNames = new HashSet<string>(
            allowedExecutables.Select(static exe => Path.GetFileNameWithoutExtension(exe)),
            StringComparer.OrdinalIgnoreCase);

        var matches = new List<VerifiedProcessInfo>();
        bool hasInaccessibleMatching = false;
        Process[] all = Process.GetProcesses();
        try
        {
            foreach (Process p in all)
            {
                if (p.Id == excludeProcessId)
                {
                    continue;
                }

                nint handle = OpenProcess(ProcessQueryLimitedInformation | Synchronize, inheritHandle: false, (uint)p.Id);
                if (handle == 0)
                {
                    try
                    {
                        if (allowedProcessNames.Contains(p.ProcessName))
                        {
                            hasInaccessibleMatching = true;
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                    }

                    continue;
                }

                try
                {
                    if (WaitForSingleObject(handle, 0) != WaitTimeout)
                    {
                        continue;
                    }

                    string? imagePath = QueryImagePathFromHandle(handle);
                    if (imagePath is null)
                    {
                        try
                        {
                            if (allowedProcessNames.Contains(p.ProcessName))
                            {
                                hasInaccessibleMatching = true;
                            }
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                        {
                        }

                        continue;
                    }

                    if (!IsExecutableInsideRoot(imagePath, rootId.FinalPath, allowedExecutables))
                    {
                        continue;
                    }

                    long? startTicks = GetProcessTimes(handle, out FileTime created, out _, out _, out _)
                        ? created.ToUtcTicks()
                        : null;

                    matches.Add(new VerifiedProcessInfo(p.Id, imagePath, startTicks));
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
        }
        finally
        {
            foreach (Process p in all)
            {
                p.Dispose();
            }
        }

        return new VerifiedProcessScan(matches, hasInaccessibleMatching);
    }

    public static IReadOnlyList<WindowInfo> ListEnabledVisibleTopLevel(int processId)
    {
        IReadOnlyList<WindowInfo> visible = Win32Windows.ListTopLevel(processId, visibleOnly: true);
        var enabled = new List<WindowInfo>(visible.Count);
        foreach (WindowInfo win in visible)
        {
            if (IsWindowEnabled(win.Handle))
            {
                enabled.Add(win);
            }
        }

        return enabled;
    }

    public static bool RequestGracefulCloseForVerifiedWindow(
        VerifiedProcessInfo process,
        nint hwnd,
        string installDirectory,
        IReadOnlySet<string> allowedExecutables,
        out int win32Error)
    {
        ArgumentNullException.ThrowIfNull(process);
        win32Error = 0;

        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd) || !IsWindowEnabled(hwnd))
        {
            return false;
        }

        FileSystemIdentity? rootId = TryGetVerifiedIdentity(installDirectory);
        if (rootId is null)
        {
            return false;
        }

        nint handle = OpenProcess(ProcessQueryLimitedInformation | Synchronize, inheritHandle: false, (uint)process.ProcessId);
        if (handle == 0)
        {
            win32Error = Marshal.GetLastPInvokeError();
            return false;
        }

        try
        {
            if (WaitForSingleObject(handle, 0) != WaitTimeout)
            {
                return false;
            }

            if (process.StartTimeUtcTicks is { } expectedTicks)
            {
                if (!GetProcessTimes(handle, out FileTime created, out _, out _, out _)
                    || Math.Abs(created.ToUtcTicks() - expectedTicks) > TimeSpan.FromSeconds(1).Ticks)
                {
                    return false;
                }
            }

            string? imagePath = QueryImagePathFromHandle(handle);
            if (imagePath is null || !IsExecutableInsideRoot(imagePath, rootId.FinalPath, allowedExecutables))
            {
                return false;
            }

            _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint ownerPid);
            if (ownerPid != (uint)process.ProcessId)
            {
                return false;
            }

            if (!PostMessage(hwnd, NativeMethods.WmClose, 0, 0))
            {
                win32Error = Marshal.GetLastPInvokeError();
                return false;
            }

            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string? QueryImagePathFromHandle(nint handle)
    {
        var buffer = new char[1024];
        uint size = (uint)buffer.Length;
        fixed (char* ptr = buffer)
        {
            if (!QueryFullProcessImageName(handle, 0, ptr, ref size) || size == 0)
            {
                return null;
            }

            return new string(buffer, 0, (int)size);
        }
    }

    private static bool IsExecutableInsideRoot(string imagePath, string rootFinalPath, IReadOnlySet<string> allowedExecutables)
    {
        string fileName = Path.GetFileName(imagePath);
        if (!allowedExecutables.Contains(fileName))
        {
            return false;
        }

        FileSystemIdentity? exeId = TryGetVerifiedIdentity(imagePath);
        string exeFinal = exeId?.FinalPath ?? NormalizeFinalDosPath(Path.GetFullPath(imagePath));
        string? exeDir = Path.GetDirectoryName(exeFinal);
        if (string.IsNullOrEmpty(exeDir))
        {
            return false;
        }

        string normRoot = rootFinalPath.TrimEnd('\\');
        string normSystem = normRoot + "\\System";
        string normExeDir = exeDir.TrimEnd('\\');

        return string.Equals(normExeDir, normRoot, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normExeDir, normSystem, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeFinalDosPath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[8..];
        }

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path[4..];
        }

        return path;
    }

    private static bool TryGetIdentityFromOpenHandle(SafeFileHandle handle, out FileSystemIdentity? identity, out uint fileAttributes)
    {
        identity = null;
        fileAttributes = 0;
        nint raw = handle.DangerousGetHandle();
        if (!GetFileInformationByHandle(raw, out ByHandleFileInformation info))
        {
            return false;
        }

        fileAttributes = info.FileAttributes;
        var buffer = new char[1024];
        fixed (char* ptr = buffer)
        {
            uint len = GetFinalPathNameByHandle(raw, ptr, (uint)buffer.Length, VolumeNameDos);
            if (len == 0 || len >= buffer.Length)
            {
                return false;
            }

            string finalPath = NormalizeFinalDosPath(new string(buffer, 0, (int)len));
            ulong fileIndex = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
            identity = new FileSystemIdentity(info.VolumeSerialNumber, fileIndex, finalPath);
            return true;
        }
    }

    private static void ValidateLeafFileName(string fileName)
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

    private static bool TrySetFileRenameInfo(
        SafeFileHandle openFileHandle,
        SafeFileHandle destinationDirectory,
        string destinationName,
        bool replaceIfExists,
        out int win32Error)
    {
        int lenOffset = nint.Size * 2;
        int nameOffset = lenOffset + sizeof(uint);
        int nameBytes = destinationName.Length * sizeof(char);
        int totalSize = Math.Max(3 * nint.Size, nameOffset + nameBytes + sizeof(char));

        byte[] buffer = new byte[totalSize];
        buffer[0] = replaceIfExists ? (byte)1 : (byte)0;
        BitConverter.TryWriteBytes(buffer.AsSpan(nint.Size, nint.Size), destinationDirectory.DangerousGetHandle().ToInt64());
        BitConverter.TryWriteBytes(buffer.AsSpan(lenOffset, 4), (uint)nameBytes);
        Encoding.Unicode.GetBytes(destinationName.AsSpan(), buffer.AsSpan(nameOffset, nameBytes));

        fixed (byte* ptr = buffer)
        {
            int status = NtSetInformationFile(openFileHandle.DangerousGetHandle(), out _, ptr,
                (uint)totalSize, NtFileRenameInformation);
            win32Error = status < 0 ? (int)RtlNtStatusToDosError(status) : 0;
            return status >= 0;
        }
    }

    private static bool TryMarkHandleForDelete(SafeFileHandle handle)
    {
        byte deleteFlag = 1;
        return SetFileInformationByHandle(handle.DangerousGetHandle(), FileDispositionInfoClass, &deleteFlag, 1);
    }

    private static void VerifyOpenHandleIntegrity(SafeFileHandle handle, string label, long? expectedSize, string? expectedSha256)
    {
        if (!OpenHandleMatchesIntegrity(handle, expectedSize, expectedSha256))
        {
            throw new IOException($"File '{label}' failed open-handle integrity verification.");
        }
    }

    private static bool OpenHandleMatchesIntegrity(SafeFileHandle handle, long? expectedSize, string? expectedSha256)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = RandomAccess.Read(handle, buffer, total)) > 0)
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
            string actualHash = Convert.ToHexStringLower(hasher.GetHashAndReset());
            if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
