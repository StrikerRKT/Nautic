using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Nautic.App.Theme;

internal static class AppTheme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static Application? application;

    public static bool IsLight { get; private set; }

    public static bool IsHighContrast { get; private set; }

    public static event EventHandler? Changed;

    public static void Initialize(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        application = app;
        Apply(ReadLight(), SystemParameters.HighContrast, force: true);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        app.Exit += (_, _) =>
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
        };
    }

    internal static bool ReadLight()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return true;
        }
    }

    public static void ApplyTitleBar(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
        {
            return;
        }

        if (IsHighContrast)
        {
            Nautic.Platform.Windows.DwmTitleBar.Apply(handle, dark: false);
            return;
        }

        Nautic.Platform.Windows.DwmTitleBar.Apply(handle, !IsLight, Rgb("CaptionColor"), Rgb("CaptionTextColor"));
    }

    private static int? Rgb(string key) =>
        application?.TryFindResource(key) is Color c ? (c.R << 16) | (c.G << 8) | c.B : null;

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility
            or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            Refresh();
        }
    }

    private static void OnSystemParameterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
        {
            Refresh();
        }
    }

    private static void Refresh() =>
        application?.Dispatcher.BeginInvoke(() => Apply(ReadLight(), SystemParameters.HighContrast, force: false));

    private static void Apply(bool light, bool highContrast, bool force)
    {
        if (application is null || (!force && light == IsLight && highContrast == IsHighContrast))
        {
            return;
        }

        IsLight = light;
        IsHighContrast = highContrast;
        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Nautic;component/Theme/Palette.{(light ? "Light" : "Dark")}.xaml", UriKind.Absolute),
        };
        if (highContrast)
        {
            HighContrastTheme.Apply(palette);
        }

        var dictionaries = application.Resources.MergedDictionaries;
        int at = FindPalette(dictionaries);
        if (at >= 0)
        {
            dictionaries[at] = palette;
        }
        else
        {
            dictionaries.Insert(0, palette);
        }

        foreach (Window window in application.Windows)
        {
            ApplyTitleBar(window);
        }

        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static int FindPalette(System.Collections.ObjectModel.Collection<ResourceDictionary> dictionaries)
    {
        for (int i = 0; i < dictionaries.Count; i++)
        {
            if (dictionaries[i].Contains("WindowBrush"))
            {
                return i;
            }
        }

        return -1;
    }
}
