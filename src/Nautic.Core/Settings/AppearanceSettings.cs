using System.Globalization;
using System.Text;
using Nautic.Core.GameCube;

namespace Nautic.Core.Settings;

public sealed record AppearanceSettings
{
    public string? Title { get; init; }

    public MenuGridLayout Layout { get; init; } = MenuGridLayout.SmallBanners;

    public MenuColor? ThemeColor { get; init; }

    public RgbColor? BootCubeColor { get; init; }

    public MenuColor? GridCubeColor { get; init; }

    public RgbColor? PanelColor { get; init; }

    public bool ScrollLongTitles { get; init; } = true;

    public TitleScrollSpeed ScrollSpeed { get; init; } = TitleScrollSpeed.Normal;

    public static AppearanceSettings Original { get; } = new();

    public bool IsOriginal => Normalized() == Original;

    public AppearanceSettings Normalized() => this with { Title = string.IsNullOrWhiteSpace(Title) ? null : Title.Trim() };
}

public enum MenuGridLayout
{
    SmallBanners,

    Banners,

    SquareIcons,
}

public enum TitleScrollSpeed
{
    Slow,
    Normal,
    Fast,
}

public enum CubePalette
{
    Blue,
    Green,
    Yellow,
    Orange,
    Red,
    Purple,
}

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public int Value => (R << 16) | (G << 8) | B;

    public static RgbColor FromValue(int value) => new((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    public static bool TryParse(string? text, out RgbColor color)
    {
        color = default;
        string t = (text ?? string.Empty).Trim();
        if (t.StartsWith('#'))
        {
            t = t[1..];
        }

        if (t.Length != 6 || !int.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value))
        {
            return false;
        }

        color = FromValue(value);
        return true;
    }

    public override string ToString() => "#" + Value.ToString("X6", CultureInfo.InvariantCulture);
}

public readonly record struct MenuColor
{
    private MenuColor(CubePalette? palette, RgbColor? rgb)
    {
        Palette = palette;
        Rgb = rgb;
    }

    public CubePalette? Palette { get; }

    public RgbColor? Rgb { get; }

    public static MenuColor FromPalette(CubePalette palette) => new(palette, null);

    public static MenuColor FromRgb(RgbColor rgb) => new(null, rgb);
}

public static class CubePalettes
{
    public const double EmptyCubeShare = 0.53;

    public static RgbColor OriginalEmptyCube { get; } = RgbColor.FromValue(0x50006A);

    public static RgbColor EmptyCube(CubePalette palette) => RgbColor.FromValue(palette switch
    {
        CubePalette.Blue => 0x00236A,
        CubePalette.Green => 0x022602,
        CubePalette.Yellow => 0x313C00,
        CubePalette.Orange => 0x583500,
        CubePalette.Red => 0x582300,
        _ => 0x50006A,
    });

    public static RgbColor Color(CubePalette palette)
    {
        var e = EmptyCube(palette);
        static byte Up(byte v) => (byte)Math.Min(255, (int)Math.Round(v / EmptyCubeShare));
        return new RgbColor(Up(e.R), Up(e.G), Up(e.B));
    }
}

public static class MenuTitleRules
{
    public const int MaximumLength = 24;

    public const string FirmwareDefault = "DOLPHIN";

    public const int MaximumBytes = 47;

    public static bool UsesShiftJis(string? title) => (title ?? string.Empty).EnumerateRunes().Any(r => !IsWestern(r));

    public static string? FirstUnsupported(string? title)
    {
        bool japanese = UsesShiftJis(title);
        foreach (var rune in (title ?? string.Empty).EnumerateRunes())
        {
            if (!(japanese ? IsJapanese(rune) : IsWestern(rune)))
            {
                return rune.ToString();
            }
        }

        return null;
    }

    public static int Width(string? title)
    {
        string trimmed = (title ?? string.Empty).Trim();
        return UsesShiftJis(trimmed) && GcText.TryEncodeShiftJis(trimmed) is { } bytes ? bytes.Length : trimmed.Length;
    }

    public static bool IsValid(string? title) => FirstUnsupported(title) is null && Width(title) <= MaximumLength;

    public static (byte[] Bytes, bool ShiftJis) Encode(string title)
    {
        if (!IsValid(title))
        {
            throw new ArgumentException($"The menu title cannot be shown by the menu: '{title}'.", nameof(title));
        }

        string trimmed = title.Trim();
        bool japanese = UsesShiftJis(trimmed);
        byte[] bytes = japanese ? GcText.TryEncodeShiftJis(trimmed)! : Cp1252.Encode(trimmed);
        return bytes.Length <= MaximumBytes ? (bytes, japanese) : throw new ArgumentException("The menu title is too long.", nameof(title));
    }

    private static bool IsWestern(Rune rune) =>
        rune.Value != '\\' && !Rune.IsControl(rune) && Cp1252.CanEncode(rune.Value);

    private static bool IsJapanese(Rune rune) =>
        rune.Value != '\\' && !Rune.IsControl(rune) && (rune.IsAscii || GcText.TryEncodeShiftJis(rune.ToString()) is not null);
}
