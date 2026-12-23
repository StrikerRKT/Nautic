namespace Nautic.Core.GameCube;

public readonly record struct MenuLocale(GcRegion FallbackRegion, int? SelectedLanguage)
{
    public static MenuLocale Resolve(IplInfo ipl)
    {
        ArgumentNullException.ThrowIfNull(ipl);
        return ipl.IsMpal ? new MenuLocale(GcRegion.Pal, 0) : new MenuLocale(ipl.Region, null);
    }
}
