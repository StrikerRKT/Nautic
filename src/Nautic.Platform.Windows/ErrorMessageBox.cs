using System.Runtime.InteropServices;

namespace Nautic.Platform.Windows;

public static partial class ErrorMessageBox
{
    private const uint IconError = 0x10;
    private const uint SetForeground = 0x10000;
    private const uint Topmost = 0x40000;

    public static void Show(string text, string caption)
    {
        try
        {
            _ = MessageBoxW(0, text, caption, IconError | SetForeground | Topmost);
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint owner, string text, string caption, uint type);
}
