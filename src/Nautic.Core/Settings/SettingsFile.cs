using System.Text.Json;
using System.Text.Json.Serialization;
using Nautic.Core.GameCube;
using Nautic.Core.Input;

namespace Nautic.Core.Settings;

public enum SettingsIssueKind
{
    Unreadable,

    NewerVersion,

    InvalidValue,

    MissingPath,

    Migrated,

    Unavailable,
}

public sealed record SettingsIssue(SettingsIssueKind Kind, string Message, string? Field = null);

public static class SettingsFile
{
    public const int CurrentVersion = 8;

    public static string Write(AppSettings settings, SettingsPathContext paths)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(paths);
        var reset = settings.InGameReset;
        var file = new FileV1
        {
            Version = CurrentVersion,
            Paths = new PathsV1
            {
                Dolphin = paths.ToStored(settings.Paths.Dolphin),
                DolphinUserDirectory = paths.ToStored(settings.Paths.DolphinUserDirectory),
                DolphinProfile = ToCamel(settings.Paths.DolphinProfile.ToString()),
                Ipl = paths.ToStored(settings.Paths.Ipl),
                Games = paths.ToStored(settings.Paths.Games),
                GeneratedData = paths.ToStored(settings.Paths.GeneratedData),
            },
            Boot = new BootV1
            {
                ReturnToMenu = settings.Boot.ReturnToMenu,
                BiosRegion = settings.Boot.BiosRegion is { } region ? ToCamel(region.ToString()) : null,
            },
            Interface = new InterfaceV1 { Language = ToCamel(settings.Interface.Language.ToString()) },
            Appearance = ToFile(settings.Appearance),
            Menu = new MenuV1
            {
                Organization = ToCamel(settings.Menu.Organization.ToString()),
                ShowFolders = settings.Menu.Organization == MenuOrganization.Physical,
                CubeLogo = settings.Menu.CubeLogo,
                CubeLogoText = settings.Menu.CubeLogo is null ? null : settings.Menu.CubeLogoText,
                CubeLogoColor = settings.Menu.CubeLogo is null ? null : settings.Menu.CubeLogoColor?.ToString(),
            },
            InGameReset = new InGameResetV1
            {
                Enabled = reset.Enabled,
                HoldMilliseconds = (int)reset.Hold.TotalMilliseconds,
                OnlyDevice = reset.OnlyDevice is { } only ? ToFile(only) : null,
                Analog = ToFile(reset.Analog),
                Exit = new ExitV1 { Mode = ToFile(reset.ExitMode), HoldMilliseconds = (int)reset.ExitHold.TotalMilliseconds },
                Profiles = [.. reset.Profiles.Select(p => new ProfileV1
                {
                    Device = ToFile(p.Device),
                    Name = p.Name,
                    Enabled = p.Enabled,
                    Combination = [.. p.Combination.Select(c => c.Value)],
                    HoldMilliseconds = p.Hold is { } h ? (int)h.TotalMilliseconds : null,
                    Analog = p.Analog is { } a ? ToFile(a) : null,
                    Exit = p.Exit is { } e ? new ExitV1
                    {
                        Mode = ToFile(e.Mode),
                        HoldMilliseconds = e.Hold is { } eh ? (int)eh.TotalMilliseconds : null,
                        Combination = e.Combination is { } ec ? [.. ec.Select(c => c.Value)] : null,
                    } : null,
                })],
            },
        };
        return JsonSerializer.Serialize(file, SettingsJsonContext.Default.FileV1);
    }

    public static AppSettings Read(string json, SettingsPathContext paths, List<SettingsIssue> issues, out int version)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(issues);
        version = ReadVersion(json);
        if (version < 1)
        {
            throw new JsonException("Not a Nautic settings file (no valid \"version\").");
        }

        if (version > CurrentVersion)
        {
            issues.Add(new SettingsIssue(SettingsIssueKind.NewerVersion, $"The settings were saved by a newer Nautic (format {version}); they are used read-only."));
        }

        var file = Migrate(json, version, issues);
        return FromFile(file, paths, issues);
    }

    public static int ReadVersion(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("version", out var v)
            && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt32(out int version) ? version : 0;
    }

    private static FileV1 Migrate(string json, int version, List<SettingsIssue> issues)
    {
        var file = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.FileV1) ?? throw new JsonException("Empty settings.");
        if (version < 2)
        {
            foreach (var (profile, i) in (file.InGameReset?.Profiles ?? []).Select((p, i) => (p, i)))
            {
                if (profile?.Combination is { } combination && profile.Analog is null
                    && string.Equals(profile.Device?.Provider, "HID", StringComparison.OrdinalIgnoreCase)
                    && combination.Any(c => c?.TrimStart().StartsWith("axis:", StringComparison.Ordinal) == true))
                {
                    profile.Analog = new AnalogV1 { Enabled = true };
                    issues.Add(new SettingsIssue(
                        SettingsIssueKind.Migrated,
                        $"inGameReset.profiles[{i}] ({profile.Name}) uses analog axes: analog inputs were enabled for this profile (threshold {AnalogInputSettings.DefaultThreshold:P0}, dead zone {AnalogInputSettings.DefaultDeadzone:P0}).",
                        $"inGameReset.profiles[{i}].analog"));
                }
            }
        }

        return file;
    }

    private static AppSettings FromFile(FileV1 file, SettingsPathContext paths, List<SettingsIssue> issues)
    {
        var defaults = AppSettings.Defaults;
        var p = file.Paths ?? new PathsV1();
        var boot = file.Boot ?? new BootV1();
        var ui = file.Interface ?? new InterfaceV1();
        string? userDirectory = paths.Resolve(p.DolphinUserDirectory);
        var profile = p.DolphinProfile is null
            ? (userDirectory is null ? DolphinProfileMode.Automatic : DolphinProfileMode.Custom)
            : ParseEnum(p.DolphinProfile, DolphinProfileMode.Automatic, "paths.dolphinProfile", issues);
        if (profile == DolphinProfileMode.Custom && userDirectory is null)
        {
            issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, "paths.dolphinProfile is 'custom' without paths.dolphinUserDirectory; the automatic profile is used.", "paths.dolphinProfile"));
            profile = DolphinProfileMode.Automatic;
        }

        return new AppSettings
        {
            Paths = new PathSettings
            {
                Dolphin = paths.Resolve(p.Dolphin),
                DolphinUserDirectory = profile == DolphinProfileMode.Custom ? userDirectory : null,
                DolphinProfile = profile,
                Ipl = paths.Resolve(p.Ipl),
                Games = paths.Resolve(p.Games),
                GeneratedData = paths.Resolve(p.GeneratedData),
            },
            Boot = new BootSettings
            {
                ReturnToMenu = boot.ReturnToMenu ?? defaults.Boot.ReturnToMenu,
                BiosRegion = ParseOptionalEnum<GcRegion>(boot.BiosRegion, "boot.biosRegion", issues),
            },
            Interface = new InterfaceSettings
            {
                Language = ParseEnum(ui.Language, InterfaceLanguage.System, "interface.language", issues),
            },
            InGameReset = ReadInGameReset(file.InGameReset ?? new InGameResetV1(), issues),
            Appearance = ReadAppearance(file.Appearance ?? new AppearanceV1(), issues),
            Menu = new MenuSettings
            {
                Organization = file.Menu?.Organization is { } organization
                    ? ParseEnum(organization, defaults.Menu.Organization, "menu.organization", issues)
                    : file.Menu?.ShowFolders == true ? MenuOrganization.Physical : MenuOrganization.Flat,
                CubeLogo = IsPlainFileName(file.Menu?.CubeLogo) ? file.Menu!.CubeLogo : null,
                CubeLogoText = IsPlainFileName(file.Menu?.CubeLogo) && !string.IsNullOrWhiteSpace(file.Menu!.CubeLogoText) ? file.Menu.CubeLogoText : null,
                CubeLogoColor = IsPlainFileName(file.Menu?.CubeLogo) ? ReadColor(file.Menu!.CubeLogoColor, "menu.cubeLogoColor", issues) : null,
            },
        };
    }

    private static AppearanceV1 ToFile(AppearanceSettings appearance)
    {
        var a = appearance.Normalized();
        return new AppearanceV1
        {
            Title = a.Title,
            Layout = ToCamel(a.Layout.ToString()),
            ThemeColor = ToFile(a.ThemeColor),
            BootCubeColor = a.BootCubeColor?.ToString(),
            GridCubeColor = ToFile(a.GridCubeColor),
            PanelColor = a.PanelColor?.ToString(),
            ScrollLongTitles = a.ScrollLongTitles,
            ScrollSpeed = ToCamel(a.ScrollSpeed.ToString()),
        };
    }

    private static AppearanceSettings ReadAppearance(AppearanceV1 file, List<SettingsIssue> issues)
    {
        var defaults = AppearanceSettings.Original;
        string? title = string.IsNullOrWhiteSpace(file.Title) ? null : file.Title.Trim();
        if (title is not null && !MenuTitleRules.IsValid(title))
        {
            issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, "appearance.title cannot be shown by the menu; the original title is used.", "appearance.title"));
            title = null;
        }

        return new AppearanceSettings
        {
            Title = title,
            Layout = file.Layout is null ? defaults.Layout : ParseEnum(file.Layout, defaults.Layout, "appearance.layout", issues),
            ThemeColor = ReadMenuColor(file.ThemeColor, "appearance.themeColor", issues),
            BootCubeColor = ReadColor(file.BootCubeColor, "appearance.bootCubeColor", issues),
            GridCubeColor = ReadMenuColor(file.GridCubeColor, "appearance.gridCubeColor", issues),
            PanelColor = ReadColor(file.PanelColor, "appearance.panelColor", issues),
            ScrollLongTitles = file.ScrollLongTitles ?? defaults.ScrollLongTitles,
            ScrollSpeed = file.ScrollSpeed is null ? defaults.ScrollSpeed : ParseEnum(file.ScrollSpeed, defaults.ScrollSpeed, "appearance.scrollSpeed", issues),
        };
    }

    private static string? ToFile(MenuColor? color) =>
        color is not { } c ? null : c.Palette is { } palette ? ToCamel(palette.ToString()) : c.Rgb!.Value.ToString();

    private static MenuColor? ReadMenuColor(string? text, string where, List<SettingsIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (RgbColor.TryParse(text, out var rgb))
        {
            return MenuColor.FromRgb(rgb);
        }

        if (char.IsAsciiLetter(text.Trim()[0]) && Enum.TryParse<CubePalette>(text, ignoreCase: true, out var palette) && Enum.IsDefined(palette))
        {
            return MenuColor.FromPalette(palette);
        }

        issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where} = '{text}' is not valid; the original colour is used.", where));
        return null;
    }

    private static RgbColor? ReadColor(string? text, string where, List<SettingsIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (RgbColor.TryParse(text, out var color))
        {
            return color;
        }

        issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where} = '{text}' is not valid; the original colour is used.", where));
        return null;
    }

    private static InGameResetConfiguration ReadInGameReset(InGameResetV1 file, List<SettingsIssue> issues)
    {
        var defaults = new InGameResetConfiguration();
        var hold = ReadHold(file.HoldMilliseconds, "inGameReset.holdMilliseconds", issues) ?? defaults.Hold;
        DeviceMatch? only = null;
        if (file.OnlyDevice is not null)
        {
            only = ReadMatch(file.OnlyDevice);
            if (only is null)
            {
                issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, "inGameReset.onlyDevice is invalid; any controller may reset."));
            }
        }

        var profiles = new List<ControllerProfile>();
        foreach (var (entry, i) in (file.Profiles ?? []).Select((e, i) => (e, i)))
        {
            string where = $"inGameReset.profiles[{i}]";
            var match = entry?.Device is null ? null : ReadMatch(entry.Device);
            IReadOnlyList<InputControlId> combination = [.. (entry?.Combination ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => new InputControlId(c))];
            if (entry is null || match is null)
            {
                issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where} has no valid device; dropped."));
                continue;
            }

            if (CombinationEditor.Problem(combination) is { } problem)
            {
                issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where} ({entry.Name}): {problem}; dropped."));
                continue;
            }

            if (profiles.Any(existing => existing.Device == match))
            {
                issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where} ({entry.Name}) repeats the device of an earlier profile; dropped."));
                continue;
            }

            profiles.Add(new ControllerProfile
            {
                Device = match,
                Name = entry.Name ?? string.Empty,
                Enabled = entry.Enabled ?? true,
                Combination = combination,
                Hold = ReadHold(entry.HoldMilliseconds, $"{where}.holdMilliseconds", issues),
                Analog = entry.Analog is { } analog ? ReadAnalog(analog, $"{where}.analog", issues) : null,
                Exit = entry.Exit is { } exit ? ReadProfileExit(exit, $"{where}.exit", entry.Name, issues) : null,
            });
        }

        var exitMode = file.Exit?.Mode is null ? SessionExitMode.Off : ReadExitMode(file.Exit.Mode, "inGameReset.exit.mode", issues);
        if (exitMode == SessionExitMode.Own)
        {
            issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, "inGameReset.exit.mode 'own' needs a combination per controller (profiles); the exit stays off.", "inGameReset.exit.mode"));
            exitMode = SessionExitMode.Off;
        }

        return new InGameResetConfiguration
        {
            ExitMode = exitMode,
            ExitHold = ReadHold(file.Exit?.HoldMilliseconds, "inGameReset.exit.holdMilliseconds", issues) ?? defaults.ExitHold,
            Enabled = file.Enabled ?? defaults.Enabled,
            Hold = hold,
            OnlyDevice = only,
            Profiles = profiles,
            Analog = file.Analog is { } globalAnalog ? ReadAnalog(globalAnalog, "inGameReset.analog", issues) : defaults.Analog,
        };
    }

    private static SessionExitMode ReadExitMode(string? text, string where, List<SettingsIssue> issues)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "off":
                return SessionExitMode.Off;
            case "sameasreset":
                return SessionExitMode.SameAsReset;
            case "own":
                return SessionExitMode.Own;
            default:
                issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where} '{text}' is not off, sameAsReset or own; the exit stays off.", where));
                return SessionExitMode.Off;
        }
    }

    private static string ToFile(SessionExitMode mode) => mode switch
    {
        SessionExitMode.SameAsReset => "sameAsReset",
        SessionExitMode.Own => "own",
        _ => "off",
    };

    private static SessionExitSettings ReadProfileExit(ExitV1 file, string where, string? name, List<SettingsIssue> issues)
    {
        var mode = ReadExitMode(file.Mode ?? "off", $"{where}.mode", issues);
        IReadOnlyList<InputControlId>? combination = file.Combination is { } c
            ? [.. c.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => new InputControlId(x))]
            : null;
        if (mode == SessionExitMode.Own && CombinationEditor.Problem(combination ?? []) is { } problem)
        {
            issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where} ({name}): {problem}; the exit is off for this controller.", $"{where}.combination"));
            mode = SessionExitMode.Off;
        }

        return new SessionExitSettings { Mode = mode, Combination = combination, Hold = ReadHold(file.HoldMilliseconds, $"{where}.holdMilliseconds", issues) };
    }

    private static AnalogInputSettings ReadAnalog(AnalogV1 file, string where, List<SettingsIssue> issues)
    {
        double Percent(int? value, string name, double fallback, double min, double max)
        {
            if (value is not { } v)
            {
                return fallback;
            }

            double fraction = v / 100.0;
            if (fraction >= min && fraction <= max)
            {
                return fraction;
            }

            issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where}.{name} = {v} is outside {min * 100:0}-{max * 100:0}; the default is used.", $"{where}.{name}"));
            return fallback;
        }

        return new AnalogInputSettings
        {
            Enabled = file.Enabled ?? false,
            Threshold = Percent(file.ThresholdPercent, "thresholdPercent", AnalogInputSettings.DefaultThreshold, AnalogInputSettings.MinimumThreshold, AnalogInputSettings.MaximumThreshold),
            Deadzone = Percent(file.DeadzonePercent, "deadzonePercent", AnalogInputSettings.DefaultDeadzone, 0, AnalogInputSettings.MaximumDeadzone),
            Hysteresis = Percent(file.HysteresisPercent, "hysteresisPercent", AnalogInputSettings.DefaultHysteresis, 0, AnalogInputSettings.MaximumHysteresis),
        };
    }

    private static AnalogV1 ToFile(AnalogInputSettings a) => new()
    {
        Enabled = a.Enabled,
        ThresholdPercent = (int)Math.Round(a.Threshold * 100),
        DeadzonePercent = (int)Math.Round(a.Deadzone * 100),
        HysteresisPercent = (int)Math.Round(a.Hysteresis * 100),
    };

    private static TimeSpan? ReadHold(int? milliseconds, string where, List<SettingsIssue> issues)
    {
        if (milliseconds is not { } ms)
        {
            return null;
        }

        var hold = TimeSpan.FromMilliseconds(ms);
        if (InGameResetConfiguration.IsValidHold(hold))
        {
            return hold;
        }

        issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where} = {ms} is outside {InGameResetConfiguration.MinimumHold.TotalMilliseconds:0}-{InGameResetConfiguration.MaximumHold.TotalMilliseconds:0} ms; the default is used."));
        return null;
    }

    private static DeviceMatch? ReadMatch(MatchV1 m)
    {
        if (string.IsNullOrWhiteSpace(m.Provider) || !Enum.TryParse<DeviceMatchScope>(m.Scope, ignoreCase: true, out var scope) || !Enum.IsDefined(scope))
        {
            return null;
        }

        bool needsValue = scope != DeviceMatchScope.Provider;
        if (needsValue && string.IsNullOrWhiteSpace(m.Value))
        {
            return null;
        }

        if (scope == DeviceMatchScope.Slot && !int.TryParse(m.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            return null;
        }

        return new DeviceMatch(m.Provider, scope, needsValue ? m.Value : null);
    }

    private static MatchV1 ToFile(DeviceMatch m) => new() { Provider = m.Provider, Scope = m.Scope.ToString(), Value = m.Value };

    private static string ToCamel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    private static T? ParseOptionalEnum<T>(string? text, string where, List<SettingsIssue> issues)
        where T : struct, Enum
    {
        if (text is null)
        {
            return null;
        }

        var issuesBefore = issues.Count;
        T value = ParseEnum(text, default(T), where, issues);
        return issues.Count == issuesBefore ? value : null;
    }

    private static T ParseEnum<T>(string? text, T fallback, string where, List<SettingsIssue> issues)
        where T : struct, Enum
    {
        if (text is null)
        {
            return fallback;
        }

        if (Enum.TryParse<T>(text, ignoreCase: true, out var value) && Enum.IsDefined(value) && !char.IsAsciiDigit(text.TrimStart('-', '+', ' ').FirstOrDefault()))
        {
            return value;
        }

        issues.Add(new SettingsIssue(SettingsIssueKind.InvalidValue, $"{where} = '{text}' is not valid; the default is used."));
        return fallback;
    }

    internal sealed class FileV1
    {
        public int Version { get; set; }

        public PathsV1? Paths { get; set; }

        public BootV1? Boot { get; set; }

        public InterfaceV1? Interface { get; set; }

        public InGameResetV1? InGameReset { get; set; }

        public AppearanceV1? Appearance { get; set; }

        public MenuV1? Menu { get; set; }
    }

    internal sealed class AppearanceV1
    {
        public string? Title { get; set; }

        public string? Layout { get; set; }

        public string? ThemeColor { get; set; }

        public string? BootCubeColor { get; set; }

        public string? GridCubeColor { get; set; }

        public string? PanelColor { get; set; }

        public bool? ScrollLongTitles { get; set; }

        public string? ScrollSpeed { get; set; }
    }

    internal sealed class MenuV1
    {
        public string? Organization { get; set; }

        public bool? ShowFolders { get; set; }

        public string? CubeLogo { get; set; }

        public string? CubeLogoText { get; set; }

        public string? CubeLogoColor { get; set; }
    }

    private static bool IsPlainFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not ("." or "..");

    internal sealed class InterfaceV1
    {
        public string? Language { get; set; }
    }

    internal sealed class PathsV1
    {
        public string? Dolphin { get; set; }

        public string? DolphinUserDirectory { get; set; }

        public string? DolphinProfile { get; set; }

        public string? Ipl { get; set; }

        public string? Games { get; set; }

        public string? GeneratedData { get; set; }
    }

    internal sealed class BootV1
    {
        public bool? ReturnToMenu { get; set; }

        public string? BiosRegion { get; set; }
    }

    internal sealed class InGameResetV1
    {
        public bool? Enabled { get; set; }

        public int? HoldMilliseconds { get; set; }

        public MatchV1? OnlyDevice { get; set; }

        public List<ProfileV1?>? Profiles { get; set; }

        public AnalogV1? Analog { get; set; }

        public ExitV1? Exit { get; set; }
    }

    internal sealed class ExitV1
    {
        public string? Mode { get; set; }

        public int? HoldMilliseconds { get; set; }

        public List<string>? Combination { get; set; }
    }

    internal sealed class AnalogV1
    {
        public bool? Enabled { get; set; }

        public int? ThresholdPercent { get; set; }

        public int? DeadzonePercent { get; set; }

        public int? HysteresisPercent { get; set; }
    }

    internal sealed class MatchV1
    {
        public string? Provider { get; set; }

        public string? Scope { get; set; }

        public string? Value { get; set; }
    }

    internal sealed class ProfileV1
    {
        public MatchV1? Device { get; set; }

        public string? Name { get; set; }

        public bool? Enabled { get; set; }

        public List<string>? Combination { get; set; }

        public int? HoldMilliseconds { get; set; }

        public AnalogV1? Analog { get; set; }

        public ExitV1? Exit { get; set; }
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(SettingsFile.FileV1))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

public sealed record SettingsPathContext(string BaseDirectory, bool Portable)
{
    public string? ToStored(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string full = Path.GetFullPath(path);
        if (Portable)
        {
            string relative = Path.GetRelativePath(BaseDirectory, full);
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return relative;
            }
        }

        return full;
    }

    public string? Resolve(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(Path.IsPathRooted(stored) ? stored : Path.Combine(BaseDirectory, stored));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
