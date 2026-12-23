namespace Nautic.Platform.Windows;

public static class DwmCloak
{
    private const uint Cloak = 13;

    public static bool Set(nint window, bool cloaked) =>
        window != 0 && NativeMethods.DwmSetWindowAttribute(window, Cloak, cloaked ? 1 : 0, sizeof(int)) == 0;
}
