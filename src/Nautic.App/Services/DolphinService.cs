using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Nautic.Core.GameCube;
using Nautic.Core.Settings;
using Nautic.Core.Storage;
using Nautic.Dolphin.Cli;
using Nautic.Dolphin.Configuration;
using Nautic.Dolphin.Installation;
using Nautic.Dolphin.Processes;
using Nautic.Dolphin.Session;
using Nautic.Platform.Windows;
using Nautic.Presentation.Services;

namespace Nautic.App.Services;

internal sealed class DolphinService(DataDirectories data, IDolphinRegistry registry, UserFolders folders, IProcessRunner runner, IDolphinActivity activity) : IDolphinService
{
    public DolphinEnvironment Inspect(string? dolphinPath, DolphinProfileMode mode, string? customProfile)
    {
        if (string.IsNullOrWhiteSpace(dolphinPath))
        {
            return DolphinEnvironment.NotSet;
        }

        string executable;
        try
        {
            string full = Path.GetFullPath(dolphinPath.Trim().Trim('"'));
            executable = Directory.Exists(full) ? Path.Combine(full, DolphinInstallation.ExecutableName) : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return DolphinEnvironment.NotSet with { Status = DolphinStatus.NotFound };
        }

        switch (PathAvailability.OfFile(executable))
        {
            case PathState.DriveUnavailable:
                return DolphinEnvironment.NotSet with { Status = DolphinStatus.DriveUnavailable, ExecutablePath = executable };
            case PathState.Missing:
                return DolphinEnvironment.NotSet with { Status = DolphinStatus.NotFound, ExecutablePath = executable };
        }

        if (!string.Equals(Path.GetFileName(executable), DolphinInstallation.ExecutableName, StringComparison.OrdinalIgnoreCase))
        {
            return DolphinEnvironment.NotSet with { Status = DolphinStatus.NotDolphin, ExecutablePath = executable };
        }

        var inspection = DolphinInstallation.Inspect(executable);
        string directory = Path.GetDirectoryName(executable)!;
        string tool = Path.Combine(directory, DolphinInstallation.DolphinToolName);
        if (mode == DolphinProfileMode.Isolated)
        {
            Directory.CreateDirectory(data.IsolatedDolphinProfile);
        }

        var profile = UserDirectoryResolver.ResolveProfile(directory, mode, customProfile, data.IsolatedDolphinProfile, registry, folders);
        return new DolphinEnvironment(
            inspection.IsValid ? DolphinStatus.Valid : DolphinStatus.DolphinToolMissing,
            executable,
            File.Exists(tool) ? tool : null,
            profile.Path,
            profile.Source switch
            {
                UserDirectorySource.PortableOrLocalUserConfig => ProfileOrigin.Portable,
                UserDirectorySource.RegistryUserConfigPath => ProfileOrigin.Registry,
                UserDirectorySource.LegacyDocuments => ProfileOrigin.Documents,
                UserDirectorySource.RoamingAppData => ProfileOrigin.AppData,
                UserDirectorySource.Custom => ProfileOrigin.Custom,
                UserDirectorySource.Isolated => ProfileOrigin.Isolated,
                _ => ProfileOrigin.ExecutableFolder,
            },
            Directory.Exists(profile.Path));
    }

    public BiosFile FindBios(DolphinEnvironment environment, GcRegion region)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (!environment.HasProfile)
        {
            return BiosFile.None;
        }

        var candidate = IplLocator.FindForRegion(
            new DolphinUserDirectory(environment.ProfileDirectory!, UserDirectorySource.Custom),
            Path.GetDirectoryName(environment.ExecutablePath),
            region);
        return candidate is null ? BiosFile.None : ToBios(candidate, region);
    }

    public BiosFile CheckBios(string path, GcRegion region)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return PathAvailability.OfFile(path) switch
        {
            PathState.DriveUnavailable => new BiosFile(path, BiosStatus.DriveUnavailable),
            PathState.Missing => new BiosFile(path, BiosStatus.NotFound),
            _ => ToBios(IplLocator.Inspect(path), region),
        };
    }

    public async Task<DolphinVersionInfo> ProbeAsync(string executablePath, CancellationToken cancellationToken)
    {
        var installation = DolphinInstallation.Inspect(executablePath).Installation;
        if (installation is null)
        {
            return new DolphinVersionInfo(null, Tested: false, Supported: false);
        }

        var capabilities = (await DolphinValidationCache.For(data.DolphinValidationCache)
            .GetAsync(installation, runner, cancellationToken).ConfigureAwait(false)).Capabilities;
        return new DolphinVersionInfo(capabilities.Version?.Text, capabilities.Compatibility == DolphinCompatibility.Tested, capabilities.CanRun);
    }

    public Task<IReadOnlyList<string>> FindInstallationsAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(
            () => [.. DolphinLocator.Find(SearchContext()).Select(i => i.ExecutablePath)],
            cancellationToken);

    private static DolphinSearchContext SearchContext() => DolphinSearchContext.FromSystem();

    public DolphinOpenResult Open(DolphinEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.Status != DolphinStatus.Valid || environment.ExecutablePath is not { } executable || !File.Exists(executable))
        {
            return new DolphinOpenResult(DolphinOpenStatus.NotAvailable);
        }

        var running = RunningDolphinProcesses.List();
        var same = running.Where(p => p.Executable is { } path && SamePath(path, executable)).ToList();
        if (same.Count > 0)
        {
            foreach (var (id, _) in same)
            {
                var windows = Win32Windows.ListTopLevel(id);
                int index = DolphinWindows.SelectMainWindow([.. windows.Select(w => w.Title)]);
                if (index >= 0 && Win32Windows.BringToForeground(windows[index].Handle))
                {
                    return new DolphinOpenResult(DolphinOpenStatus.BroughtForward, Exited: ExitOf(id));
                }
            }

            return new DolphinOpenResult(DolphinOpenStatus.AlreadyOpen, Exited: ExitOf(same[0].Id));
        }

        if (running.Count > 0)
        {
            return new DolphinOpenResult(DolphinOpenStatus.OtherDolphinOpen);
        }

        string? profile = environment.ProfileOrigin is ProfileOrigin.Custom or ProfileOrigin.Isolated ? environment.ProfileDirectory : null;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        foreach (string argument in DolphinArgumentBuilder.Open(profile))
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            var process = Process.Start(start) ?? throw new InvalidOperationException("Dolphin did not start.");
            return new DolphinOpenResult(DolphinOpenStatus.Started, Exited: WaitAndRelease(process));
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return new DolphinOpenResult(DolphinOpenStatus.Failed, ex.Message);
        }
    }

    private static Task? ExitOf(int id)
    {
        try
        {
            return WaitAndRelease(Process.GetProcessById(id));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static async Task WaitAndRelease(Process process)
    {
        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public SharedPreferences ReadPreferences(string profileDirectory) => ToShared(profileDirectory, PreferencesStore(profileDirectory).Read());

    public PreferenceSaveResult SavePreferences(string profileDirectory, SharedPreferences basis, SharedPreferences desired)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(desired);
        var store = PreferencesStore(profileDirectory);

        if (!string.Equals(Path.GetFullPath(basis.ProfileDirectory), Path.GetFullPath(profileDirectory), StringComparison.OrdinalIgnoreCase))
        {
            return new PreferenceSaveResult(SharedSaveStatus.ChangedOnDisk, ReadPreferences(profileDirectory));
        }

        var result = store.Save(
            new DolphinPreferencesSnapshot(store.IniPath, new DolphinPreferences(basis.Fullscreen, basis.GcLanguage), basis.Token),
            new DolphinPreferences(desired.Fullscreen, desired.GcLanguage));
        return new PreferenceSaveResult(
            result.Status switch
            {
                IniSaveStatus.Saved => SharedSaveStatus.Saved,
                IniSaveStatus.Unchanged => SharedSaveStatus.Unchanged,
                IniSaveStatus.DolphinRunning => SharedSaveStatus.DolphinRunning,
                IniSaveStatus.ChangedOnDisk => SharedSaveStatus.ChangedOnDisk,
                IniSaveStatus.ProfileMissing => SharedSaveStatus.ProfileMissing,
                IniSaveStatus.UnsupportedFormat => SharedSaveStatus.UnsupportedFormat,
                _ => SharedSaveStatus.Failed,
            },
            result.Current is null ? null : ToShared(profileDirectory, result.Current),
            result.Error);
    }

    private DolphinPreferencesStore PreferencesStore(string profileDirectory) => new(profileDirectory, data.DolphinIniBackups, activity);

    private static SharedPreferences ToShared(string profileDirectory, DolphinPreferencesSnapshot snapshot) =>
        new(profileDirectory, snapshot.Preferences.Fullscreen, snapshot.Preferences.GcLanguage, snapshot.Fingerprint);

    private static BiosFile ToBios(IplCandidate candidate, GcRegion region) => new(
        candidate.Path,
        candidate.Problem switch
        {
            IplProblem.Missing => BiosStatus.NotFound,
            IplProblem.WrongSize => BiosStatus.WrongSize,
            IplProblem.Unreadable => BiosStatus.Unreadable,
            _ when IplLocator.ContradictsRegion(candidate, region) => BiosStatus.WrongRegion,
            _ => BiosStatus.Valid,
        });
}
