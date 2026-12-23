using System.Windows;
using System.Windows.Media;

namespace Nautic.App.Theme;

internal static class HighContrastTheme
{
    internal static readonly IReadOnlyDictionary<string, Func<Brush>> Map = new Dictionary<string, Func<Brush>>(StringComparer.Ordinal)
    {
        ["WindowBrush"] = () => SystemColors.WindowBrush,
        ["SurfaceBrush"] = () => SystemColors.WindowBrush,
        ["BarBrush"] = () => SystemColors.WindowBrush,
        ["PanelBrush"] = () => SystemColors.WindowBrush,
        ["HoverBrush"] = () => SystemColors.WindowBrush,
        ["PressedBrush"] = () => SystemColors.WindowBrush,
        ["RowHoverBrush"] = () => SystemColors.WindowBrush,
        ["WarningBackgroundBrush"] = () => SystemColors.WindowBrush,
        ["CaptionBrush"] = () => SystemColors.WindowBrush,
        ["PadBodyBrush"] = () => SystemColors.WindowBrush,
        ["PadBody2Brush"] = () => SystemColors.WindowBrush,
        ["PadDarkBrush"] = () => SystemColors.WindowBrush,
        ["PadPartBrush"] = () => SystemColors.WindowBrush,
        ["PadWellBrush"] = () => SystemColors.WindowBrush,

        ["TextBrush"] = () => SystemColors.WindowTextBrush,
        ["MutedBrush"] = () => SystemColors.WindowTextBrush,
        ["CaptionTextBrush"] = () => SystemColors.WindowTextBrush,
        ["DividerBrush"] = () => SystemColors.WindowTextBrush,
        ["ControlBorderBrush"] = () => SystemColors.WindowTextBrush,
        ["ButtonBorderBrush"] = () => SystemColors.WindowTextBrush,
        ["DialogBorderBrush"] = () => SystemColors.WindowTextBrush,
        ["TabSelectedLineBrush"] = () => SystemColors.WindowTextBrush,
        ["OkBrush"] = () => SystemColors.WindowTextBrush,
        ["WarnBrush"] = () => SystemColors.WindowTextBrush,
        ["ErrorBrush"] = () => SystemColors.WindowTextBrush,
        ["PadLineBrush"] = () => SystemColors.WindowTextBrush,

        ["AccentTextBrush"] = () => SystemColors.HotTrackBrush,
        ["InputActiveRingBrush"] = () => SystemColors.HotTrackBrush,

        ["AccentBrush"] = () => SystemColors.HighlightBrush,
        ["PrimaryBrush"] = () => SystemColors.HighlightBrush,
        ["PrimaryHoverBrush"] = () => SystemColors.HighlightBrush,
        ["PrimaryPressedBrush"] = () => SystemColors.HighlightBrush,
        ["TabSelectedBrush"] = () => SystemColors.HighlightBrush,
        ["SelectedMarkBrush"] = () => SystemColors.HighlightBrush,
        ["RowSelectedBrush"] = () => SystemColors.HighlightBrush,
        ["InputActiveBrush"] = () => SystemColors.HighlightBrush,
        ["OnPrimaryBrush"] = () => SystemColors.HighlightTextBrush,
        ["TabSelectedTextBrush"] = () => SystemColors.HighlightTextBrush,
        ["OnSelectedBrush"] = () => SystemColors.HighlightTextBrush,
    };

    public static void Apply(ResourceDictionary palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        foreach ((string key, Func<Brush> brush) in Map)
        {
            palette[key] = brush();
        }
    }
}
