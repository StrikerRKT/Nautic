using System.Globalization;

namespace Nautic.Dolphin.Configuration;

public sealed record GameFolderList(IReadOnlyList<string> Paths, bool Recursive)
{
    public static GameFolderList None { get; } = new([], false);

    public bool Contains(string path) => Paths.Any(p => GameFolders.SamePath(p, path));

    public GameFolderList With(string path) => Contains(path) ? this : this with { Paths = [.. Paths, path] };

    public GameFolderList Without(string path) => this with { Paths = [.. Paths.Where(p => !GameFolders.SamePath(p, path))] };

    public bool SameAs(GameFolderList other) =>
        other is not null && Recursive == other.Recursive && Paths.Count == other.Paths.Count
        && Paths.Zip(other.Paths).All(pair => GameFolders.SamePath(pair.First, pair.Second));
}

public static class GameFolders
{
    public const string Section = "General";
    public const string CountKey = "ISOPaths";
    public const string PathKeyPrefix = "ISOPath";
    public const string RecursiveKey = "RecursiveISOPaths";

    public static GameFolderList Read(IniDocument ini)
    {
        ArgumentNullException.ThrowIfNull(ini);
        int count = ReadCount(ini);
        var paths = new List<string>();
        for (int i = 0; i < count; i++)
        {
            string? path = ini.Get(Section, PathKeyPrefix + i.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(path))
            {
                paths.Add(path);
            }
        }

        return new GameFolderList(paths, ParseBool(ini.Get(Section, RecursiveKey)));
    }

    public static void Apply(IniDocument ini, GameFolderList folders)
    {
        ArgumentNullException.ThrowIfNull(ini);
        ArgumentNullException.ThrowIfNull(folders);
        int oldCount = ReadCount(ini);
        for (int i = 0; i < folders.Paths.Count; i++)
        {
            ini.Set(Section, PathKeyPrefix + i.ToString(CultureInfo.InvariantCulture), folders.Paths[i]);
        }

        for (int i = folders.Paths.Count; i < oldCount; i++)
        {
            ini.Set(Section, PathKeyPrefix + i.ToString(CultureInfo.InvariantCulture), string.Empty);
        }

        ini.Set(Section, CountKey, folders.Paths.Count.ToString(CultureInfo.InvariantCulture));
        if (ParseBool(ini.Get(Section, RecursiveKey)) != folders.Recursive)
        {
            ini.Set(Section, RecursiveKey, folders.Recursive ? "True" : "False");
        }
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path)
    {
        string unified = path.Trim().Replace('/', '\\');
        try
        {
            unified = Path.GetFullPath(unified);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        return unified.Length > 3 ? unified.TrimEnd('\\') : unified;
    }

    private static int ReadCount(IniDocument ini) =>
        int.TryParse(ini.Get(Section, CountKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count > 0 ? count : 0;

    private static bool ParseBool(string? value) =>
        value is not null && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1");
}
