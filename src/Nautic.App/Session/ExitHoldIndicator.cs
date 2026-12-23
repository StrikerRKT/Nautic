using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Nautic.Core.Input;
using Nautic.Platform.Windows;

namespace Nautic.App.Session;

internal sealed class ExitHoldIndicator : IDisposable
{
    private static readonly TimeSpan Silence = TimeSpan.FromMilliseconds(400);

    private static readonly TimeSpan CompleteLinger = TimeSpan.FromSeconds(1.5);

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly string _text;
    private readonly Action<string>? _log;
    private readonly Stopwatch _sinceReport = new();
    private readonly Stopwatch _shownFor = new();
    private readonly DispatcherTimer _timer;
    private Window? _window;
    private ColumnDefinition? _done;
    private ColumnDefinition? _left;
    private nint _handle;
    private double _fraction;
    private bool _disposed;

    public ExitHoldIndicator(string text, Action<string>? log = null)
    {
        _text = text;
        _log = log;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, (_, _) => Check(), _dispatcher);
    }

    public void Report(HoldProgress progress)
    {
        if (progress.Action != ControllerAction.ExitSession)
        {
            return;
        }

        _dispatcher.BeginInvoke(() => Update(progress.Fraction));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _window?.Close();
        _window = null;
    }

    private void Update(double fraction)
    {
        if (_disposed)
        {
            return;
        }

        _sinceReport.Restart();
        if (fraction <= 0)
        {
            Hide(_fraction >= 1 ? null : string.Create(CultureInfo.InvariantCulture, $"released at {_fraction:P0}"));
            return;
        }

        if (_window is not { IsVisible: true })
        {
            nint menu = Win32Windows.Foreground();
            if (menu == 0 || Win32Windows.GetProcessId(menu) == Environment.ProcessId || Win32Windows.Measure(menu) is not { Minimized: false } geometry)
            {
                return;
            }

            EnsureWindow();
            var bounds = Place(geometry.Cover);
            Win32Windows.PlaceIndicator(_handle, bounds);
            _window!.Show();
            Win32Windows.PlaceIndicator(_handle, bounds);
            _shownFor.Restart();
            _timer.Start();
            _log?.Invoke("Exit hold: shown.");
        }

        _fraction = Math.Min(fraction, 1);
        _done!.Width = new GridLength(_fraction, GridUnitType.Star);
        _left!.Width = new GridLength(1 - _fraction, GridUnitType.Star);
        if (_fraction >= 1)
        {
            _log?.Invoke(string.Create(CultureInfo.InvariantCulture, $"Exit hold: complete after {_shownFor.ElapsedMilliseconds} ms."));
        }
    }

    private void Check()
    {
        if (_window is not { IsVisible: true })
        {
            _timer.Stop();
            return;
        }

        if (_fraction >= 1 ? _sinceReport.Elapsed > CompleteLinger : _sinceReport.Elapsed > Silence)
        {
            Hide(_fraction >= 1 ? null : "no report (watch ended or focus lost)");
        }
    }

    private void Hide(string? cancelled)
    {
        if (_window is not { IsVisible: true })
        {
            _fraction = 0;
            return;
        }

        _window.Hide();
        _timer.Stop();
        _log?.Invoke(cancelled is null ? "Exit hold: hidden." : $"Exit hold: cancelled ({cancelled}), hidden.");
        _fraction = 0;
    }

    internal static PixelRect Place(PixelRect area)
    {
        int width = Math.Max(Math.Min(area.Width * 3 / 5, Math.Max(area.Height / 2, 380)), 160);
        int height = Math.Max(width * 64 / 440, 24);
        return new PixelRect(area.X + ((area.Width - width) / 2), area.Bottom - height - (area.Height / 14), width, height);
    }

    private void EnsureWindow()
    {
        if (_window is not null)
        {
            return;
        }

        Brush Resource(string key, Brush fallback) => Application.Current?.TryFindResource(key) as Brush ?? fallback;
        _done = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
        _left = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var bar = new Grid { Height = 4, Margin = new Thickness(0, 9, 0, 0), Background = Resource("DividerBrush", Brushes.DimGray) };
        bar.ColumnDefinitions.Add(_done);
        bar.ColumnDefinitions.Add(_left);
        var fill = new Border { Background = Resource("AccentBrush", Brushes.MediumPurple) };
        bar.Children.Add(fill);
        var text = new TextBlock
        {
            Text = _text,
            Foreground = Resource("TextBrush", Brushes.White),
            FontSize = 15,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var panel = new StackPanel { Width = 412, Margin = new Thickness(14, 10, 14, 10) };
        panel.Children.Add(text);
        panel.Children.Add(bar);
        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Focusable = false,
            IsHitTestVisible = false,
            Title = "Nautic",
            Background = Resource("SurfaceBrush", Brushes.Black),
            BorderBrush = Resource("DialogBorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            Content = new Viewbox { Stretch = Stretch.Uniform, Child = panel },
        };
        _handle = new WindowInteropHelper(_window).EnsureHandle();
        Win32Windows.MakeIndicator(_handle);
    }
}
