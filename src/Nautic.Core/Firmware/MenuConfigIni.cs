using System.Globalization;
using System.Text;
using Nautic.Core.GameCube;
using Nautic.Core.Settings;

namespace Nautic.Core.Firmware;

public static class MenuConfigIni
{
    public const int DefaultScrollStepFrames = 10;

    public static byte[]? Build(AppearanceSettings appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        var a = appearance.Normalized();
        if (a.IsOriginal)
        {
            return null;
        }

        var text = new StringBuilder("; Nautic menu appearance\n[cubeboot]\n");
        void Line(string key, string value) => text.Append(key).Append(" = ").Append(value).Append('\n');
        byte[]? japaneseTitle = null;

        if (a.Title is { } title)
        {
            if (!MenuTitleRules.IsValid(title))
            {
                throw new ArgumentException($"The menu title cannot be shown by the menu: '{title}'.", nameof(appearance));
            }

            if (MenuTitleRules.UsesShiftJis(title))
            {
                japaneseTitle = JapaneseTitle(MenuTitleRules.Encode(title).Bytes);
            }
            else
            {
                Line("header_title", "\"" + title.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"");
            }
        }

        if (a.Layout != MenuGridLayout.SmallBanners)
        {
            Line("menu_grid_type", a.Layout == MenuGridLayout.Banners ? "banners" : "square_icons");
        }

        var themePalette = a.ThemeColor?.Palette;
        var themeRgb = a.ThemeColor?.Rgb;
        bool perElement = themePalette is not null || (themeRgb is not null && a.GridCubeColor?.Palette is not null);
        RgbColor? themeColor = themeRgb ?? (themePalette is { } tp ? CubePalettes.Color(tp) : null);
        if (themeRgb is { } theme && !perElement)
        {
            Line("theme_color", Hex(theme));
        }

        RgbColor? boot = a.BootCubeColor ?? (perElement ? themeColor : null);
        if (boot is { } b)
        {
            Line("cube_color", Hex(b.Value == 0 ? new RgbColor(1, 1, 1) : b));
        }

        MenuColor? grid = a.GridCubeColor ?? (themePalette is { } gp ? MenuColor.FromPalette(gp) : null);
        if (grid is { } g)
        {
            Line("menu_cube_color", g.Palette is { } palette ? palette.ToString().ToLowerInvariant() : Hex(g.Rgb!.Value));
        }

        RgbColor? panel = a.PanelColor ?? (perElement ? themeColor : null);
        if (panel is { } p)
        {
            Line("menu_box_color", Hex(p));
        }

        if (!a.ScrollLongTitles)
        {
            Line("text_scroll", "off");
        }
        else if (a.ScrollSpeed != TitleScrollSpeed.Normal)
        {
            Line("big_titles_scroll_speed", StepFrames(a.ScrollSpeed).ToString(CultureInfo.InvariantCulture));
        }

        byte[] ini = Cp1252.Encode(text.ToString());
        return japaneseTitle is null ? ini : [.. ini, .. japaneseTitle];
    }

    public static int StepFrames(TitleScrollSpeed speed) => speed switch
    {
        TitleScrollSpeed.Slow => 20,
        TitleScrollSpeed.Fast => 5,
        _ => DefaultScrollStepFrames,
    };

    private static byte[] JapaneseTitle(byte[] title)
    {
        var line = new List<byte>(title.Length * 2);
        line.AddRange("header_title = \""u8.ToArray());
        foreach (byte b in title)
        {
            if (b is (byte)'"' or 0x5C)
            {
                line.Add(0x5C);
            }

            line.Add(b);
        }

        line.AddRange("\"\nheader_title_sjis = on\n"u8.ToArray());
        return [.. line];
    }

    private static string Hex(RgbColor color) => color.Value.ToString("x6", CultureInfo.InvariantCulture);
}
