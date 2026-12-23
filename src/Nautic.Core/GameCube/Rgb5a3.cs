using System.Buffers.Binary;

namespace Nautic.Core.GameCube;

public static class Rgb5a3
{
    public const int BannerWidth = 96;
    public const int BannerHeight = 32;
    public const int BannerBytes = BannerWidth * BannerHeight * 2;
    private const int Tile = 4;

    public static (byte R, byte G, byte B, byte A) Decode(ushort texel)
    {
        if ((texel & 0x8000) != 0)
        {
            return (Expand5((texel >> 10) & 0x1F), Expand5((texel >> 5) & 0x1F), Expand5(texel & 0x1F), 0xFF);
        }

        int a = (texel >> 12) & 0x7;
        return (
            (byte)(((texel >> 8) & 0xF) * 0x11),
            (byte)(((texel >> 4) & 0xF) * 0x11),
            (byte)((texel & 0xF) * 0x11),
            (byte)((a << 5) | (a << 2) | (a >> 1)));
    }

    public static byte[] DecodeTiled(ReadOnlySpan<byte> texels, int width = BannerWidth, int height = BannerHeight)
    {
        ValidateSize(texels.Length, width, height, 2);
        var output = new byte[width * height * 4];
        int i = 0;
        foreach (var (x, y) in TileOrder(width, height))
        {
            var (r, g, b, a) = Decode(BinaryPrimitives.ReadUInt16BigEndian(texels[i..]));
            int p = ((y * width) + x) * 4;
            output[p] = r;
            output[p + 1] = g;
            output[p + 2] = b;
            output[p + 3] = a;
            i += 2;
        }

        return output;
    }

    private static IEnumerable<(int X, int Y)> TileOrder(int width, int height)
    {
        for (int tileY = 0; tileY < height; tileY += Tile)
        {
            for (int tileX = 0; tileX < width; tileX += Tile)
            {
                for (int y = tileY; y < tileY + Tile; y++)
                {
                    for (int x = tileX; x < tileX + Tile; x++)
                    {
                        yield return (x, y);
                    }
                }
            }
        }
    }

    private static void ValidateSize(int length, int width, int height, int bytesPerPixel)
    {
        if (width <= 0 || height <= 0 || width % Tile != 0 || height % Tile != 0)
        {
            throw new ArgumentException($"Dimensions must be positive multiples of {Tile}.");
        }

        if (length != width * height * bytesPerPixel)
        {
            throw new ArgumentException($"Expected {width * height * bytesPerPixel} bytes, got {length}.");
        }
    }

    private static byte Expand5(int v) => (byte)((v << 3) | (v >> 2));
}
