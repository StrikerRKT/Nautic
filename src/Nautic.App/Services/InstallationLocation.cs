using Nautic.Core.Storage;
using Nautic.Platform.Windows;

namespace Nautic.App.Services;

internal static class InstallationLocation
{
    public static string Directory { get; } =
        UpdaterWin32.TryResolvePhysicalDirectory(DataDirectories.ApplicationDirectory) ?? DataDirectories.ApplicationDirectory;
}
