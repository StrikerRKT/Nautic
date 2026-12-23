namespace Nautic.Dolphin.Installation;

public readonly record struct FileStamp(long Length, long LastWriteUtcTicks)
{
    public static FileStamp? Of(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks) : null;
    }
}

public enum InstallationProblem
{
    ExecutableMissing,
    DolphinToolMissing,
}

public enum InstallationChange
{
    Unchanged,

    Changed,

    Missing,
}

public sealed record DolphinInstallation(string Directory, string ExecutablePath, string DolphinToolPath, bool IsPortable, FileStamp ExecutableStamp, FileStamp DolphinToolStamp)
{
    public const string ExecutableName = "Dolphin.exe";
    public const string DolphinToolName = "DolphinTool.exe";
    public const string PortableMarker = "portable.txt";

    public static InstallationInspection Inspect(string folderOrExecutable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderOrExecutable);
        string full = Path.GetFullPath(folderOrExecutable.Trim().Trim('"'));
        string exe = System.IO.Directory.Exists(full) ? Path.Combine(full, ExecutableName) : full;
        string directory = Path.GetDirectoryName(exe) ?? full;
        string tool = Path.Combine(directory, DolphinToolName);

        var problems = new List<InstallationProblem>();
        var exeStamp = File.Exists(exe) && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? FileStamp.Of(exe) : null;
        if (exeStamp is null)
        {
            problems.Add(InstallationProblem.ExecutableMissing);
        }

        var toolStamp = FileStamp.Of(tool);
        if (toolStamp is null)
        {
            problems.Add(InstallationProblem.DolphinToolMissing);
        }

        var installation = problems.Count == 0
            ? new DolphinInstallation(directory, exe, tool, File.Exists(Path.Combine(directory, PortableMarker)), exeStamp!.Value, toolStamp!.Value)
            : null;
        return new InstallationInspection(full, installation, problems);
    }

    public InstallationChange CheckForChanges()
    {
        var exe = FileStamp.Of(ExecutablePath);
        var tool = FileStamp.Of(DolphinToolPath);
        if (exe is null || tool is null)
        {
            return InstallationChange.Missing;
        }

        return exe == ExecutableStamp && tool == DolphinToolStamp
            && File.Exists(Path.Combine(Directory, PortableMarker)) == IsPortable
            ? InstallationChange.Unchanged
            : InstallationChange.Changed;
    }
}

public sealed record InstallationInspection(string Path, DolphinInstallation? Installation, IReadOnlyList<InstallationProblem> Problems)
{
    public bool IsValid => Installation is not null;
}
