using System.Windows;
using System.Windows.Interop;
using Nautic.Platform.Windows;

namespace Nautic.App.Views;

internal static class WindowFocus
{
    public static void BringForward(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        nint target = Win32Windows.ActivePopup(Handle(window));
        if (Win32Windows.Foreground() != target)
        {
            Win32Windows.BringToForeground(target);
        }
    }

    public static void ShowBehind(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Win32Windows.ShowBehind(Handle(window));
    }

    private static nint Handle(Window window) => new WindowInteropHelper(window).Handle;
}
