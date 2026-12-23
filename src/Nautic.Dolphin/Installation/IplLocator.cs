using Nautic.Core.GameCube;

namespace Nautic.Dolphin.Installation;

public enum IplProblem
{
    None,
    Missing,
    WrongSize,
    Unreadable,
}

public sealed record IplCandidate(string Path, IplProblem Problem, IplInfo? Info)
{
    public bool IsValid => Problem == IplProblem.None;
}

public static class IplLocator
{
    public const string FileName = "IPL.bin";

    public static IReadOnlyList<string> RegionFolders(GcRegion region) => region switch
    {
        GcRegion.NtscU => ["USA"],
        GcRegion.Pal => ["EUR"],
        _ => ["JAP", "JPN"],
    };

    public static IplCandidate? FindForRegion(DolphinUserDirectory userDirectory, string? dolphinDirectory, GcRegion region)
    {
        ArgumentNullException.ThrowIfNull(userDirectory);
        var roots = new List<string> { userDirectory.GcDirectory };
        if (!string.IsNullOrEmpty(dolphinDirectory))
        {
            roots.Add(Path.Combine(dolphinDirectory, "Sys", "GC"));
        }

        foreach (string root in roots)
        {
            foreach (string folder in RegionFolders(region))
            {
                string candidate = Path.Combine(root, folder, FileName);
                if (File.Exists(candidate))
                {
                    return Inspect(candidate);
                }
            }
        }

        return null;
    }

    public static bool ContradictsRegion(IplCandidate candidate, GcRegion region)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return candidate.Info is { } info && (info.Region == GcRegion.Pal) != (region == GcRegion.Pal);
    }

    public static IplCandidate Inspect(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return new IplCandidate(path, IplProblem.Missing, null);
            }

            if (!IplDump.HasValidSize(info.Length))
            {
                return new IplCandidate(path, IplProblem.WrongSize, null);
            }

            return new IplCandidate(info.FullName, IplProblem.None, IplDump.Detect(File.ReadAllBytes(info.FullName), info.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new IplCandidate(path, IplProblem.Unreadable, null);
        }
    }
}
