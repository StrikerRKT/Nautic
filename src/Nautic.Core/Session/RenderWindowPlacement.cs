namespace Nautic.Core.Session;

public sealed record RenderWindowPlacement(bool Fullscreen, int X, int Y, int Width, int Height)
{
    public static RenderWindowPlacement FullscreenPlacement { get; } = new(true, 0, 0, 0, 0);

    public static RenderWindowPlacement Windowed(int x, int y, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return new RenderWindowPlacement(false, x, y, width, height);
    }
}
