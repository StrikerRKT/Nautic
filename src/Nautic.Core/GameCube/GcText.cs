using System.Text;
using Nautic.Core.Text;

namespace Nautic.Core.GameCube;

public static class GcText
{
    private static readonly Lazy<Encoding> ShiftJis = new(() => CodePagesEncodingProvider.Instance.GetEncoding(932)!);

    public static bool UsesShiftJis(ReadOnlySpan<char> gameId) => gameId.Length >= 4 && gameId[3] == 'J';

    public static bool NeedsShiftJis(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Cp1252.Decode(Cp1252.Encode(text)) != text && ShiftJis.Value.GetString(ShiftJis.Value.GetBytes(text)) == text;
    }

    public static byte[]? TryEncodeShiftJis(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] bytes = ShiftJis.Value.GetBytes(text);
        return ShiftJis.Value.GetString(bytes) == text ? bytes : null;
    }

    public static bool FitsCp1252(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Cp1252.Decode(Cp1252.Encode(text)) == text;
    }

    public static byte[] EncodeField(string text, int fieldLength)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(fieldLength, 1);

        string cleaned = UnicodeText.Strip(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
        byte[] raw = Cp1252.Encode(cleaned);
        var field = new byte[fieldLength];
        raw.AsSpan(0, Math.Min(raw.Length, fieldLength - 1)).CopyTo(field);
        return field;
    }

    public static string DecodeField(ReadOnlySpan<byte> field) => UnicodeText.Strip(Cp1252.Decode(UpToNul(field)));

    public static string DecodeShiftJisField(ReadOnlySpan<byte> field) => UnicodeText.Strip(ShiftJis.Value.GetString(UpToNul(field)));

    public static ReadOnlySpan<byte> UpToNul(ReadOnlySpan<byte> field)
    {
        int nul = field.IndexOf((byte)0);
        return nul >= 0 ? field[..nul] : field;
    }

    public static byte[] EncodeShiftJisField(string text, int fieldLength)
    {
        ArgumentNullException.ThrowIfNull(text);
        string cleaned = UnicodeText.Strip(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
        return FitShiftJisField(ShiftJis.Value.GetBytes(cleaned), fieldLength);
    }

    public static byte[] FitShiftJisField(ReadOnlySpan<byte> text, int fieldLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fieldLength, 1);
        text = UpToNul(text);
        int limit = Math.Min(text.Length, fieldLength - 1);
        int end = 0;
        while (end < limit)
        {
            int size = IsShiftJisLead(text[end]) ? 2 : 1;
            if (end + size > limit)
            {
                break;
            }

            end += size;
        }

        var field = new byte[fieldLength];
        text[..end].CopyTo(field);
        return field;
    }

    public static bool IsShiftJisLead(byte b) => b is (>= 0x81 and <= 0x9F) or (>= 0xE0 and <= 0xFC);
}
