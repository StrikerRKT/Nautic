using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace Nautic.Presentation.Localization;

public enum AppLanguage
{
    System,
    English,
    Spanish,
}

public sealed class Localizer : INotifyPropertyChanged
{
    private static readonly ResourceManager Resources =
        new("Nautic.Presentation.Resources.Strings", typeof(Localizer).Assembly);

    private readonly CultureInfo systemCulture;
    private AppLanguage language;

    public Localizer(CultureInfo systemCulture, AppLanguage language = AppLanguage.System)
    {
        ArgumentNullException.ThrowIfNull(systemCulture);
        this.systemCulture = systemCulture;
        this.language = language;
        Culture = Resolve(language, systemCulture);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? LanguageChanged;

    public CultureInfo Culture { get; private set; }

    public AppLanguage Language
    {
        get => language;
        set
        {
            if (language == value)
            {
                return;
            }

            language = value;
            Culture = Resolve(value, systemCulture);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public AppLanguage Effective(AppLanguage value) => value != AppLanguage.System ? value
        : Resolve(value, systemCulture).TwoLetterISOLanguageName == "es" ? AppLanguage.Spanish : AppLanguage.English;

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        return Resources.GetString(key, Culture) ?? "[" + key + "]";
    }

    public string Format(string key, params object?[] args) =>
        string.Format(Culture, Get(key), args);

    private static CultureInfo Resolve(AppLanguage language, CultureInfo system) => language switch
    {
        AppLanguage.English => CultureInfo.GetCultureInfo("en"),
        AppLanguage.Spanish => CultureInfo.GetCultureInfo("es"),
        _ => string.Equals(system.TwoLetterISOLanguageName, "es", StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.GetCultureInfo("es")
            : CultureInfo.GetCultureInfo("en"),
    };
}
