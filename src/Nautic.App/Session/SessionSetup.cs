using System.IO;
using Nautic.Core.Firmware;
using Nautic.Core.GameCube;
using Nautic.Core.Input;
using Nautic.Core.Settings;
using Nautic.Core.Storage;

namespace Nautic.App.Session;

internal sealed record SessionSetup
{
    public required string Dolphin { get; init; }

    public required string Ipl { get; init; }

    public required DataDirectories Data { get; init; }

    public string LogName { get; init; } = "session";

    public string? UserDirectory { get; init; }

    public string? ConfigIni { get; init; }

    public AppearanceSettings Appearance { get; init; } = AppearanceSettings.Original;

    public BuildPurpose Purpose { get; init; } = BuildPurpose.Production;

    public int? Language { get; init; }

    public bool Fullscreen { get; init; }

    public bool ReturnToMenu { get; init; } = true;

    public MenuSettings Menu { get; init; } = new();

    public string NamesLanguage { get; init; } = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    public bool Curtain { get; init; } = true;

    public IReadOnlyList<string> DolphinConfig { get; init; } = [];

    public bool StopKeyAnticipation { get; init; }

    public InGameResetConfiguration InGameReset { get; init; } = new();

    public bool Debug { get; init; }

    public bool Rebuild { get; init; }

    public string ExitHoldText { get; init; } = "Keep holding to exit · release to cancel";

    public static SessionSetup FromSettings(AppSettings settings, DataDirectories data)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(data);
        string dolphin = settings.Paths.Dolphin ?? throw new ArgumentException("Dolphin is not set in the saved settings.");
        string ipl = settings.Paths.Ipl ?? throw new ArgumentException("The BIOS is not set in the saved settings.");
        string? userDirectory = settings.Paths.DolphinProfile switch
        {
            DolphinProfileMode.Custom => settings.Paths.DolphinUserDirectory,
            DolphinProfileMode.Isolated => data.IsolatedDolphinProfile,
            _ => null,
        };

        return new SessionSetup
        {
            Dolphin = dolphin,
            Ipl = ipl,
            Data = data,
            UserDirectory = userDirectory is null ? null : Path.GetFullPath(userDirectory),
            ReturnToMenu = settings.Boot.ReturnToMenu,
            Menu = settings.Menu,

            InGameReset = settings.InGameReset with { OnlyDevice = null },
            Appearance = settings.Appearance,
            StopKeyAnticipation = true,
        };
    }
}
