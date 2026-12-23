using System.Text.RegularExpressions;
using Nautic.Core.Storage;

namespace Nautic.Dolphin.Tools;

public static partial class CacheFiles
{
    public static readonly TimeSpan BannerMinimumAge = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan TemporaryMinimumAge = TimeSpan.FromHours(1);

    [GeneratedRegex(@"^[A-Za-z0-9]{1,6}_r\d+_[0-9A-F]{16}\.(bnr|none)$", RegexOptions.CultureInvariant)]
    public static partial Regex BannerFileName();

    [GeneratedRegex(@"^bnr-[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex ExtractionFolderName();

    [GeneratedRegex(@"^[A-Za-z0-9]{1,6}_r\d+_[0-9A-F]{16}\.(bnr|none)\.tmp$", RegexOptions.CultureInvariant)]
    private static partial Regex BannerTemporaryName();

    public static int SweepTemporaries(DataDirectories data, DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        var now = nowUtc ?? DateTime.UtcNow;
        int removed = 0;
        if (IsPlainDirectory(data.Scratch))
        {
            foreach (var folder in PlainEntries(data.Scratch).OfType<DirectoryInfo>())
            {
                if (ExtractionFolderName().IsMatch(folder.Name) && IsOlderThan(folder, TemporaryMinimumAge, now) && TryDeleteTree(folder))
                {
                    removed++;
                }
            }
        }

        if (IsPlainDirectory(data.BannerCache))
        {
            removed += DeleteOld(PlainFiles(data.BannerCache).Where(f => BannerTemporaryName().IsMatch(f.Name)), now);
        }

        var fixedNames = new[] { data.HeaderCache, data.DolphinValidationCache, data.PatchedDol, data.Manifest }
            .Select(p => p + ".tmp")
            .Where(File.Exists)
            .Select(p => new FileInfo(p))
            .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint) && IsPlainDirectory(f.DirectoryName!));
        removed += DeleteOld(fixedNames, now);
        return removed;
    }

    public static bool IsPlainDirectory(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static IEnumerable<FileInfo> PlainFiles(string directory) => PlainEntries(directory).OfType<FileInfo>();

    public static bool IsOlderThan(FileSystemInfo item, TimeSpan age, DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        var now = nowUtc ?? DateTime.UtcNow;
        try
        {
            item.Refresh();
            var newest = item.LastWriteTimeUtc > item.CreationTimeUtc ? item.LastWriteTimeUtc : item.CreationTimeUtc;
            return item.Exists && now - newest >= age;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool TryDelete(FileInfo file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            if (file.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                return false;
            }

            file.Delete();
            file.Refresh();
            return !file.Exists;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int DeleteOld(IEnumerable<FileInfo> files, DateTime now) =>
        files.Count(f => IsOlderThan(f, TemporaryMinimumAge, now) && TryDelete(f));

    private static IEnumerable<FileSystemInfo> PlainEntries(string directory)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return [.. new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool TryDeleteTree(DirectoryInfo folder)
    {
        try
        {
            var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 };
            if (folder.EnumerateFileSystemInfos("*", all).Any(e => e.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                return false;
            }

            folder.Delete(recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
