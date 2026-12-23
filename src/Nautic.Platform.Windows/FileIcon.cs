namespace Nautic.Platform.Windows;

public static class FileIcon
{
    public static nint Extract(string path, int size)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        uint sizes = (uint)(size & 0xFFFF) | ((uint)(size & 0xFFFF) << 16);
        return NativeMethods.SHDefExtractIconW(path, 0, 0, out nint large, out nint small, sizes) == 0
            ? Keep(large, small)
            : 0;
    }

    public static void Destroy(nint icon)
    {
        if (icon != 0)
        {
            NativeMethods.DestroyIcon(icon);
        }
    }

    private static nint Keep(nint large, nint small)
    {
        Destroy(small);
        return large;
    }
}
