using System.Text;

namespace Nautic.Core.GameCube;

public static class Cp1252
{
    private const char Undefined = '\uFFFD';

    private static readonly char[] High =
    [
        '\u20AC', Undefined, '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', Undefined, '\u017D', Undefined,
        Undefined, '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', Undefined, '\u017E', '\u0178',
    ];

    private static readonly Dictionary<int, byte> HighReverse = BuildReverse();

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        var builder = new StringBuilder(bytes.Length);
        foreach (byte b in bytes)
        {
            builder.Append(b is >= 0x80 and <= 0x9F ? High[b - 0x80] : (char)b);
        }

        return builder.ToString();
    }

    public static byte[] Encode(string text)
    {
        var output = new List<byte>(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            output.Add(EncodeRune(rune.Value));
        }

        return [.. output];
    }

    public static bool CanEncode(int codePoint) => codePoint < 0x80 || codePoint is >= 0xA0 and <= 0xFF || HighReverse.ContainsKey(codePoint);

    private static byte EncodeRune(int codePoint)
    {
        if (codePoint < 0x80 || codePoint is >= 0xA0 and <= 0xFF)
        {
            return (byte)codePoint;
        }

        return HighReverse.TryGetValue(codePoint, out byte b) ? b : (byte)'?';
    }

    private static Dictionary<int, byte> BuildReverse()
    {
        var map = new Dictionary<int, byte>();
        for (int i = 0; i < High.Length; i++)
        {
            if (High[i] != Undefined)
            {
                map[High[i]] = (byte)(0x80 + i);
            }
        }

        return map;
    }
}
