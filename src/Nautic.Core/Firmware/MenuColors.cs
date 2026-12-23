using Nautic.Core.Settings;

namespace Nautic.Core.Firmware;

public sealed record MenuColors(RgbColor? BootCube, MenuColor? GridCubes, RgbColor? Panel)
{
    public static MenuColors Of(AppearanceSettings appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        var a = appearance.Normalized();
        RgbColor? theme = a.ThemeColor?.Rgb ?? (a.ThemeColor?.Palette is { } p ? CubePalettes.Color(p) : null);
        return new MenuColors(
            a.BootCubeColor ?? theme,
            a.GridCubeColor ?? a.ThemeColor,
            a.PanelColor ?? theme);
    }
}
