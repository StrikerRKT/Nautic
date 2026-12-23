namespace Nautic.Core.Storage;

public enum PathState
{
    Available,

    DriveUnavailable,

    Missing,
}

public static class PathAvailability
{
    public static PathState OfFile(string path) => Check(path, File.Exists);

    public static PathState OfDirectory(string path) => Check(path, Directory.Exists);

    private static PathState Check(string path, Func<string, bool> exists)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (exists(path))
        {
            return PathState.Available;
        }

        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) || Directory.Exists(root) ? PathState.Missing : PathState.DriveUnavailable;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return PathState.Missing;
        }
    }
}
