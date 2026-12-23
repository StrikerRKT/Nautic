using System.Diagnostics;

namespace Nautic.Dolphin.Configuration;

public sealed record GameFolderSnapshot(string IniPath, bool FileExists, GameFolderList Folders, string Fingerprint);

public sealed record GameFolderSaveResult(IniSaveStatus Status, GameFolderSnapshot? Current, string? Error = null)
{
}

public interface IDolphinActivity
{
    bool IsDolphinRunning();
}

public sealed class RunningDolphinProcesses : IDolphinActivity
{
    public bool IsDolphinRunning() => Count() > 0;

    public static int Count()
    {
        Process[] processes = Process.GetProcessesByName("Dolphin");
        foreach (Process process in processes)
        {
            process.Dispose();
        }

        return processes.Length;
    }

    public static IReadOnlyList<(int Id, string? Executable)> List()
    {
        var result = new List<(int, string?)>();
        foreach (Process process in Process.GetProcessesByName("Dolphin"))
        {
            using (process)
            {
                string? executable = null;
                try
                {
                    executable = process.MainModule?.FileName;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                }

                result.Add((process.Id, executable));
            }
        }

        return result;
    }
}

public sealed class GameFolderStore(string profileDirectory, string backupDirectory, IDolphinActivity activity, TimeProvider? time = null)
{
    public const string ConfigFolder = DolphinIniStore.ConfigFolder;
    public const string IniFileName = DolphinIniStore.IniFileName;
    public const int BackupsKept = DolphinIniStore.BackupsKept;
    public const string UnsupportedFormat = DolphinIniStore.UnsupportedFormat;

    private readonly DolphinIniStore _ini = new(profileDirectory, backupDirectory, activity, time);

    public string IniPath => _ini.IniPath;

    public GameFolderSnapshot Read() => Snapshot(_ini.Read());

    public GameFolderSaveResult Save(GameFolderSnapshot basis, GameFolderList desired)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(desired);
        var result = _ini.Save(basis.Fingerprint, ini => GameFolders.Apply(ini, desired), ini => GameFolders.Read(ini).SameAs(desired));
        return result.Status switch
        {
            IniSaveStatus.DolphinRunning => new GameFolderSaveResult(result.Status, basis),
            _ => new GameFolderSaveResult(result.Status, Snapshot(result.Current), result.Error),
        };
    }

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(state))]
    private static GameFolderSnapshot? Snapshot(DolphinIniState? state) => state is null
        ? null
        : new(state.IniPath, state.FileExists, state.FileExists ? GameFolders.Read(state.Document()) : GameFolderList.None, state.Fingerprint);
}
