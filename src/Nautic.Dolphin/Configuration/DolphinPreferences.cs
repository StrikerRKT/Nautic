using System.Globalization;

namespace Nautic.Dolphin.Configuration;

public sealed record DolphinPreferences(bool Fullscreen, int GcLanguage)
{
    public const string DisplaySection = "Display";
    public const string FullscreenKey = "Fullscreen";
    public const string CoreSection = "Core";
    public const string LanguageKey = "SelectedLanguage";

    public static DolphinPreferences Defaults { get; } = new(false, 0);

    public static DolphinPreferences Read(IniDocument ini)
    {
        ArgumentNullException.ThrowIfNull(ini);
        string? fullscreen = ini.Get(DisplaySection, FullscreenKey)?.Trim();
        string? language = ini.Get(CoreSection, LanguageKey)?.Trim();
        return new DolphinPreferences(
            fullscreen is not null && (fullscreen == "1" || fullscreen.Equals("true", StringComparison.OrdinalIgnoreCase)),
            int.TryParse(language, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : Defaults.GcLanguage);
    }

    public static void Apply(IniDocument ini, DolphinPreferences desired)
    {
        ArgumentNullException.ThrowIfNull(ini);
        ArgumentNullException.ThrowIfNull(desired);
        var current = Read(ini);
        if (current.Fullscreen != desired.Fullscreen)
        {
            ini.Set(DisplaySection, FullscreenKey, desired.Fullscreen ? "True" : "False");
        }

        if (current.GcLanguage != desired.GcLanguage)
        {
            ini.Set(CoreSection, LanguageKey, desired.GcLanguage.ToString(CultureInfo.InvariantCulture));
        }
    }
}

public sealed record DolphinPreferencesSnapshot(string IniPath, DolphinPreferences Preferences, string Fingerprint);

public sealed record DolphinPreferencesSaveResult(IniSaveStatus Status, DolphinPreferencesSnapshot? Current, string? Error = null);

public sealed class DolphinPreferencesStore(string profileDirectory, string backupDirectory, IDolphinActivity activity, TimeProvider? time = null)
{
    private readonly DolphinIniStore _ini = new(profileDirectory, backupDirectory, activity, time);

    public string IniPath => _ini.IniPath;

    public DolphinPreferencesSnapshot Read() => Snapshot(_ini.Read());

    public DolphinPreferencesSaveResult Save(DolphinPreferencesSnapshot basis, DolphinPreferences desired)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(desired);
        var result = _ini.Save(basis.Fingerprint, ini => DolphinPreferences.Apply(ini, desired), ini => DolphinPreferences.Read(ini) == desired);
        return new DolphinPreferencesSaveResult(result.Status, result.Status == IniSaveStatus.DolphinRunning ? basis : result.Current is null ? null : Snapshot(result.Current), result.Error);
    }

    private static DolphinPreferencesSnapshot Snapshot(DolphinIniState state) =>
        new(state.IniPath, DolphinPreferences.Read(state.Document()), state.Fingerprint);
}
