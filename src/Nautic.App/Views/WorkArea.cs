using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Nautic.Platform.Windows;

namespace Nautic.App.Views;

internal static class WorkArea
{
    public static Rect? Of(Window window)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
        {
            return null;
        }

        PixelRect work = Win32Windows.WorkAreaOf(handle);
        if (work.Width <= 0 || work.Height <= 0)
        {
            return null;
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(window);
        return new Rect(work.X / dpi.DpiScaleX, work.Y / dpi.DpiScaleY, work.Width / dpi.DpiScaleX, work.Height / dpi.DpiScaleY);
    }
}
