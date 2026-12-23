namespace Nautic.Core.GameCube;

public enum GcRegion
{
    NtscJ = 0,
    NtscU = 1,
    Pal = 2,
}

public enum IplVariant
{
    NtscJ,
    NtscU,
    Pal,
    Mpal,
    MpalPtBr,
}

public sealed record IplInfo(IplVariant Variant)
{
    public GcRegion Region => Variant switch
    {
        IplVariant.NtscJ => GcRegion.NtscJ,
        IplVariant.NtscU => GcRegion.NtscU,
        _ => GcRegion.Pal,
    };

    public bool IsMpal => Variant is IplVariant.Mpal or IplVariant.MpalPtBr;
}

public static class IplDump
{
    public const int Size = 0x200000;

    public const uint MpalPtBrCrc32 = 0x667D0B64;

    private const int HeaderScanBytes = 256;

    public static bool HasValidSize(long length) => length == Size;

    public static IplInfo Detect(ReadOnlySpan<byte> content, string path, bool contentAvailable = true)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (contentAvailable)
        {
            var head = content[..Math.Min(content.Length, HeaderScanBytes)];
            if (head.IndexOf("MPAL"u8) >= 0)
            {
                string upperPath = path.ToUpperInvariant();
                bool ptBr = Crc32.Compute(content) == MpalPtBrCrc32
                    || upperPath.Contains("PTBR", StringComparison.Ordinal)
                    || upperPath.Contains("PT-BR", StringComparison.Ordinal);
                return new IplInfo(ptBr ? IplVariant.MpalPtBr : IplVariant.Mpal);
            }

            if (head.IndexOf("PAL"u8) >= 0)
            {
                return new IplInfo(IplVariant.Pal);
            }
        }

        string parent = ParentName(path).ToUpperInvariant();
        if (parent.Contains("MPAL", StringComparison.Ordinal) || parent.Contains("PTBR", StringComparison.Ordinal))
        {
            return new IplInfo(IplVariant.MpalPtBr);
        }

        return parent switch
        {
            "EUR" or "PAL" => new IplInfo(IplVariant.Pal),
            "JAP" or "JPN" => new IplInfo(IplVariant.NtscJ),
            _ => new IplInfo(IplVariant.NtscU),
        };
    }

    private static string ParentName(string path)
    {
        string trimmed = path.TrimEnd('/', '\\');
        int last = trimmed.LastIndexOfAny(['/', '\\']);
        if (last < 0)
        {
            return string.Empty;
        }

        string parent = trimmed[..last];
        int previous = parent.LastIndexOfAny(['/', '\\']);
        if (previous >= 0)
        {
            return parent[(previous + 1)..];
        }

        return parent.EndsWith(':') ? string.Empty : parent;
    }
}

public static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }
}
