using System.Diagnostics;

namespace Nautic.Dolphin.Installation;

public sealed record DolphinSearchContext(IReadOnlyList<string> CandidateDirectories)
{
    private static readonly string[] FolderNames = ["Dolphin", "Dolphin-x64", "Dolphin Emulator"];

    public static DolphinSearchContext FromSystem()
    {
        var roots = new List<string>();
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86,
                 })
        {
            AddIfSet(roots, Environment.GetFolderPath(folder));
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            roots.Add(Path.Combine(localAppData, "Programs"));
        }

        foreach (var drive in SafeFixedDrives())
        {
            roots.Add(drive);
        }

        var candidates = roots.SelectMany(r => FolderNames.Select(n => Path.Combine(r, n))).ToList();

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
        {
            candidates.Add(Path.Combine(profile, "scoop", "apps", "dolphin", "current"));
        }

        candidates.InsertRange(0, RunningDolphinDirectories());
        return new DolphinSearchContext(candidates);
    }

    private static void AddIfSet(List<string> list, string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            list.Add(value);
        }
    }

    private static List<string> SafeFixedDrives()
    {
        try
        {
            return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName).ToList();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static List<string> RunningDolphinDirectories()
    {
        var result = new List<string>();
        foreach (var process in Process.GetProcessesByName("Dolphin"))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } file && Path.GetDirectoryName(file) is { } dir)
                    {
                        result.Add(dir);
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                }
            }
        }

        return result;
    }
}

public static class DolphinLocator
{
    public static IReadOnlyList<DolphinInstallation> Find(DolphinSearchContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<DolphinInstallation>();
        foreach (string candidate in context.CandidateDirectories)
        {
            string full;
            try
            {
                full = Path.GetFullPath(candidate);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!seen.Add(full.TrimEnd(Path.DirectorySeparatorChar)) || !Directory.Exists(full))
            {
                continue;
            }

            if (DolphinInstallation.Inspect(full).Installation is { } installation)
            {
                found.Add(installation);
            }
        }

        return found;
    }
}
