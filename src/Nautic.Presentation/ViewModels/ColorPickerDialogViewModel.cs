using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nautic.Core.Settings;
using Nautic.Presentation.Localization;

namespace Nautic.Presentation.ViewModels;

public readonly record struct HsvColor(double Hue, double Saturation, double Value);

public static class ColorMath
{
    public static RgbColor ToRgb(HsvColor hsv)
    {
        double h = ((hsv.Hue % 360) + 360) % 360 / 60;
        double s = Math.Clamp(hsv.Saturation, 0, 1), v = Math.Clamp(hsv.Value, 0, 1);
        double c = v * s, x = c * (1 - Math.Abs((h % 2) - 1)), m = v - c;
        (double r, double g, double b) = (int)h switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return new RgbColor(Byte(r + m), Byte(g + m), Byte(b + m));
    }

    public static HsvColor FromRgb(RgbColor rgb, double hue = 0, double saturation = 0)
    {
        double r = rgb.R / 255d, g = rgb.G / 255d, b = rgb.B / 255d;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        if (max == 0)
        {
            return new HsvColor(hue, saturation, 0);
        }

        if (d == 0)
        {
            return new HsvColor(hue, 0, max);
        }

        double h = max == r ? ((g - b) / d) % 6 : max == g ? ((b - r) / d) + 2 : ((r - g) / d) + 4;
        return new HsvColor(((h * 60) + 360) % 360, d / max, max);
    }

    private static byte Byte(double unit) => (byte)Math.Round(Math.Clamp(unit, 0, 1) * 255, MidpointRounding.AwayFromZero);
}

public sealed partial class ColorPickerDialogViewModel : DialogViewModel
{
    private bool syncing;

    public ColorPickerDialogViewModel(Localizer localizer, RgbColor initial)
        : base(localizer, "ColorPicker_Title")
    {
        Old = initial;
        var hsv = ColorMath.FromRgb(initial);
        syncing = true;
        Hue = hsv.Hue;
        Saturation = hsv.Saturation;
        Brightness = hsv.Value;
        syncing = false;
        Show(initial);
    }

    public RgbColor Old { get; }

    public string OldHex => Old.ToString();

    public RgbColor? Result { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewHex), nameof(HueHex))]
    public partial RgbColor New { get; private set; }

    public string NewHex => New.ToString();

    public string HueHex => ColorMath.ToRgb(new HsvColor(Hue, 1, 1)).ToString();

    [ObservableProperty]
    public partial double Hue { get; set; }

    [ObservableProperty]
    public partial double Saturation { get; set; }

    [ObservableProperty]
    public partial double Brightness { get; set; }

    [ObservableProperty]
    public partial string HexText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HexProblem))]
    public partial bool HexInvalid { get; private set; }

    public string? HexProblem => HexInvalid ? L.Get("ColorPicker_HexInvalid") : null;

    [ObservableProperty]
    public partial int Red { get; set; }

    [ObservableProperty]
    public partial int Green { get; set; }

    [ObservableProperty]
    public partial int Blue { get; set; }

    partial void OnHueChanged(double value) => FromHsv();

    partial void OnSaturationChanged(double value) => FromHsv();

    partial void OnBrightnessChanged(double value) => FromHsv();

    partial void OnRedChanged(int value) => FromChannels();

    partial void OnGreenChanged(int value) => FromChannels();

    partial void OnBlueChanged(int value) => FromChannels();

    partial void OnHexTextChanged(string value)
    {
        if (syncing)
        {
            return;
        }

        if (RgbColor.TryParse(value?.Trim(), out var color))
        {
            HexInvalid = false;
            FromRgb(color, keepHexText: true);
        }
        else
        {
            HexInvalid = true;
        }
    }

    public static int Clamp(int channel) => Math.Clamp(channel, 0, 255);

    [RelayCommand]
    private void Accept()
    {
        Result = New;
        Close.Execute(null);
    }

    private void FromHsv()
    {
        if (syncing)
        {
            return;
        }

        OnPropertyChanged(nameof(HueHex));
        Show(ColorMath.ToRgb(new HsvColor(Hue, Saturation, Brightness)));
    }

    private void FromChannels()
    {
        if (syncing)
        {
            return;
        }

        FromRgb(new RgbColor((byte)Clamp(Red), (byte)Clamp(Green), (byte)Clamp(Blue)), keepHexText: false);
    }

    private void FromRgb(RgbColor color, bool keepHexText)
    {
        var hsv = ColorMath.FromRgb(color, Hue, Saturation);
        syncing = true;
        Hue = hsv.Hue;
        Saturation = hsv.Saturation;
        Brightness = hsv.Value;
        syncing = false;
        OnPropertyChanged(nameof(HueHex));
        Show(color, keepHexText);
    }

    private void Show(RgbColor color, bool keepHexText = false)
    {
        syncing = true;
        New = color;
        Red = color.R;
        Green = color.G;
        Blue = color.B;
        if (!keepHexText)
        {
            HexText = color.ToString();
            HexInvalid = false;
        }

        syncing = false;
    }
}
