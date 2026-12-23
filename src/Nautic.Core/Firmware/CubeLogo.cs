namespace Nautic.Core.Firmware;

public enum CubeLogoProblem
{
    None,

    TooLarge,

    Unreadable,
}

public static class CubeLogo
{
    public const int Width = 352;

    public const int Height = 40;

    public const int Bytes = Width * Height * 4;

    public const long MaxFileBytes = 32L * 1024 * 1024;

    public const long MaxPixels = 4096L * 4096;

    public const string Extension = ".rgba8";

    public static CubeLogoProblem CheckSource(long fileBytes, int width, int height) =>
        fileBytes <= 0 || width <= 0 || height <= 0 ? CubeLogoProblem.Unreadable
        : fileBytes > MaxFileBytes || (long)width * height > MaxPixels ? CubeLogoProblem.TooLarge
        : CubeLogoProblem.None;

    public static (int Width, int Height) FitSize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        double scale = Math.Min((double)Width / width, (double)Height / height);
        return (Math.Clamp((int)Math.Round(width * scale), 1, Width), Math.Clamp((int)Math.Round(height * scale), 1, Height));
    }

    public static byte[] Center(ReadOnlySpan<byte> rgba, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (rgba.Length != (long)width * height * 4)
        {
            throw new ArgumentException($"Expected {width} x {height} RGBA8 pixels.", nameof(rgba));
        }

        var logo = new byte[Bytes];
        int w = Math.Min(width, Width), h = Math.Min(height, Height);
        int sx = (width - w) / 2, sy = (height - h) / 2, dx = (Width - w) / 2, dy = (Height - h) / 2;
        for (int y = 0; y < h; y++)
        {
            rgba.Slice((((sy + y) * width) + sx) * 4, w * 4).CopyTo(logo.AsSpan((((dy + y) * Width) + dx) * 4));
        }

        return logo;
    }

    public static byte[]? Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length == Bytes ? File.ReadAllBytes(path) is { Length: Bytes } bytes ? bytes : null : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
