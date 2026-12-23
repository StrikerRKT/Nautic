using System.Globalization;
using System.Text;
using System.Text.Json;
using Nautic.Core.Storage;

namespace Nautic.Core.Settings;

public enum SettingsOrigin
{
    FirstRun,

    Loaded,

    Recovered,

    Unavailable,
}

public sealed record SettingsLoadResult(AppSettings Settings, SettingsOrigin Origin, IReadOnlyList<SettingsIssue> Issues, bool ReadOnly)
{
    public bool NeedsSetup => Settings.Paths.Dolphin is null || Settings.Paths.Ipl is null;
}

public sealed class SettingsStore(string filePath, SettingsPathContext pathContext, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private volatile bool _unavailable;

    public string FilePath { get; } = Path.GetFullPath(filePath);

    public SettingsPathContext PathContext { get; } = pathContext;

    public static SettingsStore For(DataDirectories directories, string applicationDirectory, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(directories);
        return new SettingsStore(directories.Settings, new SettingsPathContext(Path.GetFullPath(applicationDirectory), directories.IsPortable), time);
    }

    public static InterfaceLanguage TryReadLanguageReadOnly(string settingsPath)
    {
        if (string.IsNullOrWhiteSpace(settingsPath))
        {
            return InterfaceLanguage.System;
        }

        try
        {
            if (!File.Exists(settingsPath))
            {
                return InterfaceLanguage.System;
            }

            using var stream = new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using JsonDocument doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("interface", out JsonElement iface)
                && iface.ValueKind == JsonValueKind.Object
                && iface.TryGetProperty("language", out JsonElement lang)
                && lang.ValueKind == JsonValueKind.String)
            {
                string? raw = lang.GetString();
                if (string.Equals(raw, "en", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(raw, "english", StringComparison.OrdinalIgnoreCase))
                {
                    return InterfaceLanguage.English;
                }

                if (string.Equals(raw, "es", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(raw, "spanish", StringComparison.OrdinalIgnoreCase))
                {
                    return InterfaceLanguage.Spanish;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return InterfaceLanguage.System;
    }

    public SettingsLoadResult Load()
    {
        var issues = new List<SettingsIssue>();
        _unavailable = false;
        if (!File.Exists(FilePath))
        {
            return new SettingsLoadResult(AppSettings.Defaults, SettingsOrigin.FirstRun, issues, ReadOnly: false);
        }

        string text;
        try
        {
            text = File.ReadAllText(FilePath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unavailable(issues, $"The settings file could not be opened ({ex.Message}); defaults are shown read only and the file is not changed.");
        }

        AppSettings settings;
        int version;
        try
        {
            settings = SettingsFile.Read(text, PathContext, issues, out version);
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            string aside;
            try
            {
                aside = SetAside();
            }
            catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
            {
                return Unavailable(issues, $"The settings could not be read ({ex.Message}) and the file could not be set aside ({moveError.Message}); defaults are shown read only and the file is not changed.");
            }

            issues.Add(new SettingsIssue(SettingsIssueKind.Unreadable, $"The settings could not be read ({ex.Message}); defaults are used and the old file was kept as {Path.GetFileName(aside)}."));
            return new SettingsLoadResult(ExistingDefaults, SettingsOrigin.Recovered, issues, ReadOnly: false);
        }

        issues.AddRange(CheckPaths(settings.Paths));
        return new SettingsLoadResult(settings, SettingsOrigin.Loaded, issues, ReadOnly: version > SettingsFile.CurrentVersion);
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_unavailable)
        {
            throw new InvalidOperationException("The settings file could not be opened when Nautic started and is not overwritten.");
        }

        if (File.Exists(FilePath) && StoredVersion() > SettingsFile.CurrentVersion)
        {
            throw new InvalidOperationException("The settings file was written by a newer Nautic and is not overwritten.");
        }

        AtomicFile.WriteAllText(FilePath, SettingsFile.Write(settings, PathContext));
    }

    public static IReadOnlyList<SettingsIssue> CheckPaths(PathSettings paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var issues = new List<SettingsIssue>();
        void Check(string? path, string field, string what, bool file, bool folder)
        {
            if (path is not null && !((file && File.Exists(path)) || (folder && Directory.Exists(path))))
            {
                issues.Add(new SettingsIssue(SettingsIssueKind.MissingPath, $"{what} not found: {path}", field));
            }
        }

        Check(paths.Dolphin, "paths.dolphin", "Dolphin", file: true, folder: true);
        Check(paths.DolphinUserDirectory, "paths.dolphinUserDirectory", "Dolphin user folder", file: false, folder: true);
        Check(paths.Ipl, "paths.ipl", "IPL", file: true, folder: false);
        Check(paths.Games, "paths.games", "Games folder", file: false, folder: true);
        Check(paths.GeneratedData, "paths.generatedData", "Generated data folder", file: false, folder: true);
        return issues;
    }

    private SettingsLoadResult Unavailable(List<SettingsIssue> issues, string message)
    {
        _unavailable = true;
        issues.Add(new SettingsIssue(SettingsIssueKind.Unavailable, message));
        return new SettingsLoadResult(ExistingDefaults, SettingsOrigin.Unavailable, issues, ReadOnly: true);
    }

    private static AppSettings ExistingDefaults { get; } = AppSettings.Defaults with
    {
        Interface = new InterfaceSettings { Language = InterfaceLanguage.System },
        Menu = new MenuSettings { Organization = MenuOrganization.Flat },
    };

    private int StoredVersion()
    {
        try
        {
            return SettingsFile.ReadVersion(File.ReadAllText(FilePath, Encoding.UTF8));
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private string SetAside()
    {
        string stamp = _time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string folder = Path.GetDirectoryName(FilePath)!;
        string name = Path.GetFileNameWithoutExtension(FilePath);
        string target = Path.Combine(folder, $"{name}.invalid-{stamp}.json");
        for (int n = 2; File.Exists(target); n++)
        {
            target = Path.Combine(folder, $"{name}.invalid-{stamp}-{n}.json");
        }

        File.Move(FilePath, target);
        return target;
    }
}
