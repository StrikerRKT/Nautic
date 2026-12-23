using Nautic.Core.GameCube;
using Nautic.Core.Input;

namespace Nautic.Core.Settings;

public sealed record AppSettings
{
    public PathSettings Paths { get; init; } = new();

    public BootSettings Boot { get; init; } = new();

    public InterfaceSettings Interface { get; init; } = new();

    public InGameResetConfiguration InGameReset { get; init; } = new();

    public AppearanceSettings Appearance { get; init; } = new();

    public MenuSettings Menu { get; init; } = new();

    public static AppSettings Defaults { get; } = new();
}

public sealed record PathSettings
{
    public string? Dolphin { get; init; }

    public string? DolphinUserDirectory { get; init; }

    public DolphinProfileMode DolphinProfile { get; init; } = DolphinProfileMode.Automatic;

    public string? Ipl { get; init; }

    public string? Games { get; init; }

    public string? GeneratedData { get; init; }
}

public enum MenuOrganization
{
    Flat,

    Physical,

    Custom,
}

public sealed record MenuSettings
{
    public MenuOrganization Organization { get; init; } = MenuOrganization.Physical;

    public bool FollowsDirectories => Organization == MenuOrganization.Physical;

    public string? CubeLogo { get; init; }

    public string? CubeLogoText { get; init; }

    public RgbColor? CubeLogoColor { get; init; }
}

public sealed record BootSettings
{
    public bool ReturnToMenu { get; init; } = true;

    public GcRegion? BiosRegion { get; init; }
}

public enum DolphinProfileMode
{
    Automatic,

    Custom,

    Isolated,
}

public enum InterfaceLanguage
{
    System,
    English,
    Spanish,
}

public sealed record InterfaceSettings
{
    public InterfaceLanguage Language { get; init; } = InterfaceLanguage.English;
}
