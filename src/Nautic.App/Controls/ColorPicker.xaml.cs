using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Controls;

public partial class ColorPicker : UserControl
{
    private const double SmallStep = 0.01, LargeStep = 0.1, HueStep = 1, LargeHueStep = 10;

    public ColorPicker()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is INotifyPropertyChanged old)
            {
                old.PropertyChanged -= OnModelChanged;
            }

            if (e.NewValue is INotifyPropertyChanged now)
            {
                now.PropertyChanged += OnModelChanged;
            }

            PlaceThumbs();
        };
        Area.SizeChanged += (_, _) => PlaceThumbs();
        HueBar.SizeChanged += (_, _) => PlaceThumbs();
        Area.MouseLeftButtonDown += (_, e) => Drag(Area, e, FromArea);
        HueBar.MouseLeftButtonDown += (_, e) => Drag(HueBar, e, FromHue);
        Area.MouseMove += (_, e) => Move(Area, e, FromArea);
        HueBar.MouseMove += (_, e) => Move(HueBar, e, FromHue);
        Area.MouseLeftButtonUp += (_, _) => Area.ReleaseMouseCapture();
        HueBar.MouseLeftButtonUp += (_, _) => HueBar.ReleaseMouseCapture();
        Area.KeyDown += OnAreaKey;
        HueBar.KeyDown += OnHueKey;
        Loaded += (_, _) => Area.Focus();
    }

    private ColorPickerDialogViewModel? Model => DataContext as ColorPickerDialogViewModel;

    private static bool Large => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

    private static void Drag(Border surface, MouseButtonEventArgs e, Action<Point> apply)
    {
        surface.Focus();
        surface.CaptureMouse();
        apply(e.GetPosition(surface));
        e.Handled = true;
    }

    private static void Move(Border surface, MouseEventArgs e, Action<Point> apply)
    {
        if (surface.IsMouseCaptured)
        {
            apply(e.GetPosition(surface));
        }
    }

    private void FromArea(Point p)
    {
        if (Model is { } m && Area.ActualWidth > 0 && Area.ActualHeight > 0)
        {
            m.Saturation = Math.Clamp(p.X / Area.ActualWidth, 0, 1);
            m.Brightness = 1 - Math.Clamp(p.Y / Area.ActualHeight, 0, 1);
        }
    }

    private void FromHue(Point p)
    {
        if (Model is { } m && HueBar.ActualHeight > 0)
        {
            m.Hue = Math.Clamp(p.Y / HueBar.ActualHeight, 0, 1) * 359.999;
        }
    }

    private void OnAreaKey(object sender, KeyEventArgs e)
    {
        if (Model is not { } m)
        {
            return;
        }

        double step = Large ? LargeStep : SmallStep;
        switch (e.Key)
        {
            case Key.Left: m.Saturation = Math.Clamp(m.Saturation - step, 0, 1); break;
            case Key.Right: m.Saturation = Math.Clamp(m.Saturation + step, 0, 1); break;
            case Key.Up: m.Brightness = Math.Clamp(m.Brightness + step, 0, 1); break;
            case Key.Down: m.Brightness = Math.Clamp(m.Brightness - step, 0, 1); break;
            default: return;
        }

        e.Handled = true;
    }

    private void OnHueKey(object sender, KeyEventArgs e)
    {
        if (Model is not { } m)
        {
            return;
        }

        double step = Large ? LargeHueStep : HueStep;
        switch (e.Key)
        {
            case Key.Up or Key.Left: m.Hue = Math.Clamp(m.Hue - step, 0, 359.999); break;
            case Key.Down or Key.Right: m.Hue = Math.Clamp(m.Hue + step, 0, 359.999); break;
            default: return;
        }

        e.Handled = true;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ColorPickerDialogViewModel.Hue) or nameof(ColorPickerDialogViewModel.Saturation) or nameof(ColorPickerDialogViewModel.Brightness))
        {
            PlaceThumbs();
        }
    }

    private void PlaceThumbs()
    {
        if (Model is not { } m)
        {
            return;
        }

        double w = AreaCanvas.ActualWidth, h = AreaCanvas.ActualHeight;
        double x = m.Saturation * w, y = (1 - m.Brightness) * h;
        Canvas.SetLeft(AreaThumb, x - (AreaThumb.Width / 2));
        Canvas.SetTop(AreaThumb, y - (AreaThumb.Height / 2));
        Canvas.SetLeft(AreaThumbRing, x - (AreaThumbRing.Width / 2));
        Canvas.SetTop(AreaThumbRing, y - (AreaThumbRing.Height / 2));

        double bar = HueCanvas.ActualWidth, hy = m.Hue / 360 * HueCanvas.ActualHeight;
        HueThumb.Width = bar + 2;
        HueThumbRing.Width = bar + 4;
        Canvas.SetLeft(HueThumb, -1);
        Canvas.SetTop(HueThumb, hy - (HueThumb.Height / 2));
        Canvas.SetLeft(HueThumbRing, -2);
        Canvas.SetTop(HueThumbRing, hy - (HueThumbRing.Height / 2));
    }
}
