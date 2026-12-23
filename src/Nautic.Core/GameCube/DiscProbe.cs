using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Nautic.Core.GameCube;

public enum DiscPlatform
{
    Unknown,
    GameCube,
    Wii,

    Unrecognised,
}

public enum DiscContainer
{
    None,
    Ciso,
    Gcz,
    Wia,
    Rvz,
}

public sealed record DiscIdentity(DiscPlatform Platform, string? GameId, int DiscNumber, int Revision, string? InternalName, string? Region = null)
{
    public DiscContainer Container { get; init; }
}

public static class DiscProbe
{
    public const uint GameCubeMagic = 0xC2339F3D;
    public const uint WiiMagic = 0x5D1C9EA3;

    private const int HeaderBytes = 0x60;
    private const int RegionOffset = 0x458;
    private const int RegionBytes = RegionOffset + 4;
    private const uint CisoMagic = 0x4F534943;
    private const int CisoHeaderSize = 0x8000;
    private const uint GczMagic = 0xB10BC001;
    private const uint WiaMagic = 0x01414957;
    private const uint RvzMagic = 0x015A5652;
    private const int WiaHeader1Size = 0x48;
    private const int WiaDiscHeaderOffset = WiaHeader1Size + 0x10;
    private const ulong GczUncompressedFlag = 1UL << 63;

    private static readonly DiscIdentity Unknown = new(DiscPlatform.Unknown, null, 0, 0, null);
    private static readonly DiscIdentity Unrecognised = new(DiscPlatform.Unrecognised, null, 0, 0, null);
    private static readonly Lazy<Encoding> ShiftJis = new(() => CodePagesEncodingProvider.Instance.GetEncoding(932)!);

    public static DiscIdentity Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
        return Read(stream);
    }

    public static DiscIdentity Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Span<byte> start = stackalloc byte[HeaderBytes];
        if (!TryReadAt(stream, 0, start))
        {
            return Unknown;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(start);
        bool container = magic is CisoMagic or GczMagic or WiaMagic or RvzMagic;
        byte[]? header = magic switch
        {
            CisoMagic => ReadCiso(stream, start),
            GczMagic => ReadGcz(stream, start),
            WiaMagic or RvzMagic => ReadAt(stream, WiaDiscHeaderOffset, HeaderBytes),
            _ => ReadUpTo(stream, 0, RegionBytes),
        };
        var identity = header is null ? Unknown : Identify(header);
        identity = container && identity.Platform == DiscPlatform.Unknown ? Unrecognised : identity;
        return identity with
        {
            Container = magic switch
            {
                CisoMagic => DiscContainer.Ciso,
                GczMagic => DiscContainer.Gcz,
                WiaMagic => DiscContainer.Wia,
                RvzMagic => DiscContainer.Rvz,
                _ => DiscContainer.None,
            },
        };
    }

    public static DiscIdentity Identify(ReadOnlySpan<byte> header)
    {
        if (header.Length < 0x20)
        {
            return Unknown;
        }

        var platform = BinaryPrimitives.ReadUInt32BigEndian(header[0x18..]) == WiiMagic ? DiscPlatform.Wii
            : BinaryPrimitives.ReadUInt32BigEndian(header[0x1C..]) == GameCubeMagic ? DiscPlatform.GameCube
            : DiscPlatform.Unknown;
        if (platform == DiscPlatform.Unknown)
        {
            return Unknown;
        }

        string id = Encoding.ASCII.GetString(header[..6]).TrimEnd('\0', ' ');
        string? region = header.Length >= RegionBytes ? RegionName(BinaryPrimitives.ReadUInt32BigEndian(header[RegionOffset..])) : null;
        string? name = null;
        if (header.Length > 0x20)
        {
            var nameBytes = header[0x20..Math.Min(header.Length, HeaderBytes)];
            int end = nameBytes.IndexOf((byte)0);
            nameBytes = end < 0 ? nameBytes : nameBytes[..end];
            bool japanese = region is not null ? region == "NTSC-J" : id.Length >= 4 && id[3] == 'J';
            name = (japanese ? ShiftJis.Value.GetString(nameBytes) : Cp1252.Decode(nameBytes)).Trim();
        }

        return new DiscIdentity(platform, id.Length == 0 ? null : id, header[6], header[7], string.IsNullOrEmpty(name) ? null : name, region);
    }

    public static string RegionName(uint code) => code switch
    {
        0 => "NTSC-J",
        1 => "NTSC-U",
        2 => "PAL",
        4 => "NTSC-K",
        _ => "Unknown",
    };

    private static byte[]? ReadCiso(Stream stream, ReadOnlySpan<byte> start) =>
        start[8] == 1 ? ReadUpTo(stream, CisoHeaderSize, (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(start[4..]), RegionBytes)) : null;

    private static byte[]? ReadGcz(Stream stream, ReadOnlySpan<byte> start)
    {
        ulong compressedSize = BinaryPrimitives.ReadUInt64LittleEndian(start[0x08..]);
        int firstBlockBytes = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(start[0x18..]), RegionBytes);
        uint blockCount = BinaryPrimitives.ReadUInt32LittleEndian(start[0x1C..]);
        if (blockCount == 0 || blockCount > 1 << 24)
        {
            return null;
        }

        Span<byte> pointers = stackalloc byte[16];
        if (!TryReadAt(stream, 0x20, pointers))
        {
            return null;
        }

        ulong first = BinaryPrimitives.ReadUInt64LittleEndian(pointers);
        ulong next = blockCount > 1 ? BinaryPrimitives.ReadUInt64LittleEndian(pointers[8..]) & ~GczUncompressedFlag : compressedSize;
        long dataStart = 0x20 + (blockCount * 12L);
        long offset = dataStart + (long)(first & ~GczUncompressedFlag);
        if ((first & GczUncompressedFlag) != 0)
        {
            return ReadUpTo(stream, offset, firstBlockBytes);
        }

        long length = (long)next - (long)(first & ~GczUncompressedFlag);
        if (length <= 0 || length > 16 << 20)
        {
            return null;
        }

        byte[]? compressed = ReadAt(stream, offset, (int)length);
        if (compressed is null)
        {
            return null;
        }

        try
        {
            using var zlib = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
            byte[] header = new byte[Math.Max(firstBlockBytes, HeaderBytes)];
            int read = zlib.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            return read < HeaderBytes ? null : header[..read];
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    private static byte[]? ReadAt(Stream stream, long offset, int count)
    {
        byte[] buffer = new byte[count];
        return TryReadAt(stream, offset, buffer) ? buffer : null;
    }

    private static byte[]? ReadUpTo(Stream stream, long offset, int count)
    {
        long available = Math.Min(count, stream.Length - offset);
        return available < HeaderBytes ? null : ReadAt(stream, offset, (int)available);
    }

    private static bool TryReadAt(Stream stream, long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset + buffer.Length > stream.Length)
        {
            return false;
        }

        stream.Position = offset;
        stream.ReadExactly(buffer);
        return true;
    }
}
