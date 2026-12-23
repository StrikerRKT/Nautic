using Nautic.Core.Settings;
using Microsoft.Win32;

namespace Nautic.Dolphin.Installation;

public interface IDolphinRegistry
{
    int? LocalUserConfig { get; }

    string? UserConfigPath { get; }
}

public sealed class WindowsDolphinRegistry : IDolphinRegistry
{
    private const string KeyPath = @"Software\Dolphin Emulator";

    public int? LocalUserConfig => Read("LocalUserConfig") is int value ? value : null;

    public string? UserConfigPath => Read("UserConfigPath") as string;

    private static object? Read(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
        return key?.GetValue(name);
    }
}

public sealed record UserFolders(string? RoamingAppData, string? Documents)
{
    public static UserFolders FromSystem() => new(
        NullIfEmpty(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
        NullIfEmpty(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));

    private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;
}

public enum UserDirectorySource
{
    PortableOrLocalUserConfig,
    RegistryUserConfigPath,
    LegacyDocuments,
    RoamingAppData,
    ExecutableFallback,

    Custom,

    Isolated,
}

public sealed record DolphinUserDirectory(string Path, UserDirectorySource Source)
{
    public string GcDirectory => System.IO.Path.Combine(Path, "GC");
}

public static class UserDirectoryResolver
{
    public const string NormalUserDir = "Dolphin Emulator";
    public const string PortableUserDir = "User";

    public static DolphinUserDirectory Resolve(DolphinInstallation installation, IDolphinRegistry registry, UserFolders folders)
    {
        ArgumentNullException.ThrowIfNull(installation);
        return Resolve(installation.Directory, installation.IsPortable, registry, folders);
    }

    public static DolphinUserDirectory ResolveProfile(
        string dolphinDirectory, DolphinProfileMode mode, string? customDirectory, string isolatedDirectory, IDolphinRegistry registry, UserFolders folders)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dolphinDirectory);
        return mode switch
        {
            DolphinProfileMode.Custom when !string.IsNullOrWhiteSpace(customDirectory) => new DolphinUserDirectory(customDirectory, UserDirectorySource.Custom),
            DolphinProfileMode.Isolated => new DolphinUserDirectory(isolatedDirectory, UserDirectorySource.Isolated),
            _ => Resolve(dolphinDirectory, File.Exists(Path.Combine(dolphinDirectory, DolphinInstallation.PortableMarker)), registry, folders),
        };
    }

    private static DolphinUserDirectory Resolve(string dolphinDirectory, bool portable, IDolphinRegistry registry, UserFolders folders)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(folders);

        string exeUser = Path.Combine(dolphinDirectory, PortableUserDir);
        if ((registry.LocalUserConfig ?? 0) != 0 || portable)
        {
            return new DolphinUserDirectory(exeUser, UserDirectorySource.PortableOrLocalUserConfig);
        }

        string? configured = registry.UserConfigPath?.TrimEnd('\0');
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return new DolphinUserDirectory(configured, UserDirectorySource.RegistryUserConfigPath);
        }

        if (folders.Documents is { } documents && Directory.Exists(Path.Combine(documents, NormalUserDir)))
        {
            return new DolphinUserDirectory(Path.Combine(documents, NormalUserDir), UserDirectorySource.LegacyDocuments);
        }

        if (folders.RoamingAppData is { } appData)
        {
            return new DolphinUserDirectory(Path.Combine(appData, NormalUserDir), UserDirectorySource.RoamingAppData);
        }

        return new DolphinUserDirectory(exeUser, UserDirectorySource.ExecutableFallback);
    }
}
