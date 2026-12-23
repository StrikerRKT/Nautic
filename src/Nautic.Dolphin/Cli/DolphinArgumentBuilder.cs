using System.Globalization;
using Nautic.Core.GameCube;
using Nautic.Core.Session;

namespace Nautic.Dolphin.Cli;

public static class DolphinArgumentBuilder
{
    public const int SlotBGecko = 7;

    public static IReadOnlyList<string> Menu(string patchedDol, MenuLocale locale, RenderWindowPlacement? placement, bool forceFullscreen, string? userDirectory = null, IReadOnlyList<string>? extraConfig = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(patchedDol);
        if (!Enum.IsDefined(locale.FallbackRegion))
        {
            throw new ArgumentOutOfRangeException(nameof(locale));
        }

        var args = Start(userDirectory);
        Config(args, "Dolphin.Core.SlotB", Int(SlotBGecko));
        Config(args, "Dolphin.Core.SkipIPL", "True");
        Config(args, "Dolphin.Core.FallbackRegion", Int((int)locale.FallbackRegion));
        AddLanguage(args, locale.SelectedLanguage);
        Config(args, "Dolphin.Core.OverrideRegionSettings", "True");
        Config(args, "Dolphin.Interface.ConfirmStop", "False");
        Config(args, "Dolphin.Interface.OnScreenDisplayMessages", "False");
        AddGeometry(args, placement, forceFullscreen);
        AddExtra(args, extraConfig);
        args.Add("-e");
        args.Add(patchedDol);
        return args;
    }

    public static IReadOnlyList<string> Game(string gamePath, int? gcLanguage, RenderWindowPlacement? placement, bool forceFullscreen, string? userDirectory = null, IReadOnlyList<string>? extraConfig = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamePath);

        var args = Start(userDirectory);
        Config(args, "Dolphin.Core.SkipIPL", "True");
        AddLanguage(args, gcLanguage);
        Config(args, "Dolphin.Interface.ConfirmStop", "False");
        AddGeometry(args, placement, forceFullscreen);
        AddExtra(args, extraConfig);
        args.Add("-e");
        args.Add(gamePath);
        return args;
    }

    public static IReadOnlyList<string> Open(string? userDirectory)
    {
        if (userDirectory is null)
        {
            return [];
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(userDirectory);
        return ["-u", userDirectory];
    }

    public static IReadOnlyList<string> Geometry(RenderWindowPlacement? placement, bool forceFullscreen)
    {
        var args = new List<string>();
        AddGeometry(args, placement, forceFullscreen);
        return args;
    }

    private static List<string> Start(string? userDirectory)
    {
        var args = new List<string>();
        if (userDirectory is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(userDirectory);
            args.Add("-u");
            args.Add(userDirectory);
        }

        args.Add("-b");
        return args;
    }

    private static void AddGeometry(List<string> args, RenderWindowPlacement? placement, bool forceFullscreen)
    {
        if (forceFullscreen || placement?.Fullscreen == true)
        {
            Config(args, "Dolphin.Display.Fullscreen", "True");
            return;
        }

        if (placement is null)
        {
            return;
        }

        Config(args, "Dolphin.Display.Fullscreen", "False");
        Config(args, "Dolphin.Display.RenderWindowXPos", Int(placement.X));
        Config(args, "Dolphin.Display.RenderWindowYPos", Int(placement.Y));
        Config(args, "Dolphin.Display.RenderWindowWidth", Int(placement.Width));
        Config(args, "Dolphin.Display.RenderWindowHeight", Int(placement.Height));
    }

    public static bool IsConfigOverride(string value) =>
        value is not null && System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z]+\.[A-Za-z0-9]+\.[A-Za-z0-9]+=[^\r\n]*$");

    private static void AddExtra(List<string> args, IReadOnlyList<string>? extraConfig)
    {
        foreach (string entry in extraConfig ?? [])
        {
            if (!IsConfigOverride(entry))
            {
                throw new ArgumentException($"'{entry}' is not System.Section.Key=Value.", nameof(extraConfig));
            }

            args.Add("-C");
            args.Add(entry);
        }
    }

    private static void Config(List<string> args, string key, string value)
    {
        args.Add("-C");
        args.Add($"{key}={value}");
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static void AddLanguage(List<string> args, int? language)
    {
        if (language is not { } value)
        {
            return;
        }

        if (!Enum.IsDefined((BannerLanguage)value))
        {
            throw new ArgumentOutOfRangeException(nameof(language), "GameCube language must be 0-5.");
        }

        Config(args, "Dolphin.Core.SelectedLanguage", Int(value));
    }
}
