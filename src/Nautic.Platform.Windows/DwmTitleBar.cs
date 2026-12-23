using System.Runtime.InteropServices;

namespace Nautic.Platform.Windows;

public static partial class DwmTitleBar
{
    private const int UseImmersiveDarkMode = 20;
    private const int UseImmersiveDarkModeBefore20H1 = 19;

    private const int CaptionColor = 35;
    private const int TextColor = 36;

    private const int DefaultColor = unchecked((int)0xFFFFFFFF);

    public static bool Apply(nint window, bool dark, int? captionRgb = null, int? textRgb = null)
    {
        if (window == 0)
        {
            return false;
        }

        int enabled = dark ? 1 : 0;
        bool applied = DwmSetWindowAttribute(window, UseImmersiveDarkMode, ref enabled, sizeof(int)) == 0
            || DwmSetWindowAttribute(window, UseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int)) == 0;
        int caption = captionRgb is int c ? ToColorRef(c) : DefaultColor;
        int text = textRgb is int t ? ToColorRef(t) : DefaultColor;
        _ = DwmSetWindowAttribute(window, CaptionColor, ref caption, sizeof(int));
        _ = DwmSetWindowAttribute(window, TextColor, ref text, sizeof(int));
        return applied;
    }

    internal static int ToColorRef(int rgb) =>
        ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
