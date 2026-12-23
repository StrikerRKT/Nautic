using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using Nautic.Presentation.Localization;

namespace Nautic.App.Controls;

public sealed class Icon : Control
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(Icon), new PropertyMetadata(null));

    public static readonly DependencyProperty SizeProperty =
        DependencyProperty.Register(nameof(Size), typeof(double), typeof(Icon), new PropertyMetadata(16.0));

    static Icon()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(typeof(Icon)));
        FocusableProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(false));
    }

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }
}

public static class Hint
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Hint), new PropertyMetadata(null));

    public static readonly DependencyProperty IconProperty =
        DependencyProperty.RegisterAttached("Icon", typeof(Geometry), typeof(Hint), new PropertyMetadata(null));

    public static Geometry? GetIcon(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (Geometry?)element.GetValue(IconProperty);
    }

    public static void SetIcon(DependencyObject element, Geometry? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IconProperty, value);
    }

    public static string? GetText(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(TextProperty);
    }

    public static void SetText(DependencyObject element, string? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(TextProperty, value);
    }
}

[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key)
    {
        Key = key;
    }

    public static Localizer? Source { get; set; }

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (Source is null)
        {
            return "[" + Key + "]";
        }

        var binding = new Binding("[" + Key + "]") { Source = Source, Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}

public sealed class StatusIcon : Control
{
    public static readonly DependencyProperty IsOkProperty =
        DependencyProperty.Register(nameof(IsOk), typeof(bool), typeof(StatusIcon), new PropertyMetadata(false));

    static StatusIcon()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StatusIcon), new FrameworkPropertyMetadata(typeof(StatusIcon)));
        FocusableProperty.OverrideMetadata(typeof(StatusIcon), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(StatusIcon), new FrameworkPropertyMetadata(false));
    }

    public bool IsOk
    {
        get => (bool)GetValue(IsOkProperty);
        set => SetValue(IsOkProperty, value);
    }
}

public sealed class BoolVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        (value switch { bool b => b, string s => s.Length > 0, null => false, _ => true }) != Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class LeftMarginConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        new Thickness(value is double left ? left : 0, 0, 0, 0);

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class CubeLogoImageConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        if (value is not byte[] { Length: Nautic.Core.Firmware.CubeLogo.Bytes } rgba)
        {
            return null;
        }

        var bgra = (byte[])rgba.Clone();
        for (int i = 0; i < bgra.Length; i += 4)
        {
            (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
        }

        var image = System.Windows.Media.Imaging.BitmapSource.Create(
            Nautic.Core.Firmware.CubeLogo.Width, Nautic.Core.Firmware.CubeLogo.Height, 96, 96, PixelFormats.Bgra32, null, bgra, Nautic.Core.Firmware.CubeLogo.Width * 4);
        image.Freeze();
        return image;
    }

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class EnumIndexConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is Enum e ? System.Convert.ToInt32(e, System.Globalization.CultureInfo.InvariantCulture) : -1;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is int index && index >= 0 ? Enum.ToObject(targetType, index) : Binding.DoNothing;
}

public sealed class FileIconConverter : IValueConverter
{
    private const int Pixels = 48;

    public object? Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        if (value is not string { Length: > 0 } path || !System.IO.File.Exists(path))
        {
            return null;
        }

        nint icon = Nautic.Platform.Windows.FileIcon.Extract(path, Pixels);
        if (icon == 0)
        {
            return null;
        }

        try
        {
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            Nautic.Platform.Windows.FileIcon.Destroy(icon);
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
