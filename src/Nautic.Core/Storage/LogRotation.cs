using System.Text.RegularExpressions;

namespace Nautic.Core.Storage;

public static partial class LogRotation
{
    public const int SessionLogs = 30;
    public const int CrashLogs = 10;

    [GeneratedRegex(@"^session-\d{8}-\d{6}\.log$", RegexOptions.CultureInvariant)]
    private static partial Regex SessionName();

    [GeneratedRegex(@"^crash-\d{8}-\d{6}-\d{3}-\d+\.log$", RegexOptions.CultureInvariant)]
    private static partial Regex CrashName();

    public static int RotateSessionLogs(string folder, string logName, string activeLog) =>
        logName == "session" ? Rotate(folder, SessionName(), SessionLogs, activeLog) : 0;

    public static int RotateCrashLogs(string folder, string activeLog) => Rotate(folder, CrashName(), CrashLogs, activeLog);

    private static int Rotate(string folder, Regex name, int keep, string activeLog)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return 0;
            }

            string active = Path.GetFullPath(activeLog);
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var old = directory.EnumerateFiles("*.log", options)
                .Where(f => name.IsMatch(f.Name))
                .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                .Skip(keep)
                .Where(f => !string.Equals(f.FullName, active, StringComparison.OrdinalIgnoreCase))
                .ToList();
            return old.Count(TryDelete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return 0;
        }
    }

    private static bool TryDelete(FileInfo file)
    {
        try
        {
            if (file.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                return false;
            }

            file.Delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
