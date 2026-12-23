namespace Nautic.Core.Storage;

public sealed record DataDirectories(string Root, bool IsPortable)
{
    public string GeneratedRoot { get; init; } = Root;

    public const string PortableMarker = "portable.txt";
    public const string AppFolderName = "Nautic";

    public string Settings => Path.Combine(Root, "settings.json");

    public string Cache => Path.Combine(GeneratedRoot, "cache");

    public string HeaderCache => Path.Combine(Cache, "headers.json");

    public string BannerCache => Path.Combine(Cache, "banners");

    public string DolphinValidationCache => Path.Combine(Cache, "dolphin.json");

    public string Scratch => Path.Combine(Cache, "tmp");

    public string Build => Path.Combine(GeneratedRoot, "build");

    public string PatchedDol => Path.Combine(Build, "nautic_menu.dol");

    public string Manifest => Path.Combine(Build, "games_manifest.json");

    public string Logs => Path.Combine(GeneratedRoot, "logs");

    public string DolphinIniBackups => Path.Combine(Root, "backups", "dolphin-ini");

    public string IsolatedDolphinProfile => Path.Combine(Root, "dolphin-profile");

    public string Logos => Path.Combine(Root, "logos");

    public string LastSelection => Path.Combine(Root, "last-selection.json");

    public string LibraryOrganization => Path.Combine(Root, "library-organization.json");

    public string UpdateState => Path.Combine(Root, "update-state.json");

    public string UpdaterLog => Path.Combine(Logs, "updater.log");

    public static DataDirectories Resolve(string applicationDirectory, string? localApplicationData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);
        if (File.Exists(Path.Combine(applicationDirectory, PortableMarker)))
        {
            return new DataDirectories(Path.GetFullPath(Path.Combine(applicationDirectory, "Data")), IsPortable: true);
        }

        if (string.IsNullOrWhiteSpace(localApplicationData))
        {
            throw new InvalidOperationException("No local application data folder is available; create portable.txt to use portable mode.");
        }

        return new DataDirectories(Path.GetFullPath(Path.Combine(localApplicationData, AppFolderName)), IsPortable: false);
    }

    public static string ApplicationDirectory { get; } =
        Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } folder ? folder : AppContext.BaseDirectory;

    public static DataDirectories ResolveForCurrentProcess() =>
        Resolve(ApplicationDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public void EnsureCreated()
    {
        foreach (string dir in new[] { Root, GeneratedRoot, Cache, BannerCache, Scratch, Build, Logs })
        {
            Directory.CreateDirectory(dir);
        }
    }
}
