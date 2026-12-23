using System.Buffers.Binary;
using Nautic.Core.GameCube;
using Nautic.Core.Library;

namespace Nautic.Core.Firmware;

public static class GameBlobV3
{
    public const int Version = 3;
    public const int HeaderBytes = 64;
    public const int EntryBytes = 352;
    public const int LogoBytes = 352 * 40 * 4;
    public const ushort None = 0xFFFF;
    private const int CrcOffset = 0x34;

    public static long Bytes(int entries, int banners, bool customLogo) =>
        HeaderBytes + ((long)entries * EntryBytes) + ((long)banners * Rgb5a3.BannerBytes) + (customLogo ? LogoBytes : 0);

    public static bool SetInitialEntry(Span<byte> dol, FirmwareRegion region, int? entry)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (dol.Length < Dol.DolHeader.Size)
        {
            return false;
        }

        var header = Dol.DolHeader.Parse(dol);
        int slot = Array.IndexOf(header.DataAddresses, region.Address);
        if (slot < 0 || header.DataLengths[slot] < HeaderBytes || (long)header.DataOffsets[slot] + header.DataLengths[slot] > dol.Length)
        {
            return false;
        }

        var blob = dol.Slice((int)header.DataOffsets[slot], (int)header.DataLengths[slot]);
        uint total = BinaryPrimitives.ReadUInt32BigEndian(blob[0x30..]);
        uint count = BinaryPrimitives.ReadUInt32BigEndian(blob[0x0C..]);
        uint version = BinaryPrimitives.ReadUInt32BigEndian(blob[0x04..]);
        if (BinaryPrimitives.ReadUInt32BigEndian(blob) != region.Magic || version is not (Version or GameBlobV4.Version)
            || total < HeaderBytes || total > blob.Length || (entry is { } e && (e < 0 || e >= count)))
        {
            return false;
        }

        blob = blob[..(int)total];
        BinaryPrimitives.WriteUInt16BigEndian(blob[0x2C..], entry is { } start ? (ushort)start : None);
        BinaryPrimitives.WriteUInt32BigEndian(blob[CrcOffset..], 0);
        BinaryPrimitives.WriteUInt32BigEndian(blob[CrcOffset..], Crc32.Compute(blob));
        return true;
    }

    internal static void CheckList(FirmwareRegion region, IReadOnlyList<GameEntry> games, byte[]? logo, int? initialEntry)
    {
        if (games.Count > region.MaxEntries)
        {
            throw new ArgumentException($"{games.Count} entries exceed the limit of {region.MaxEntries}.", nameof(games));
        }

        for (int i = 0; i < games.Count; i++)
        {
            int parent = games[i].Parent;
            if (parent >= 0 && (parent >= games.Count || parent == i || games[parent].Kind != EntryKind.Folder))
            {
                throw new ArgumentException($"Entry {i} names {parent} as its folder, which is not a folder of the list.", nameof(games));
            }
        }

        if (logo is not null && logo.Length != LogoBytes)
        {
            throw new ArgumentException($"The boot logo must be {LogoBytes} bytes, got {logo.Length}.", nameof(logo));
        }

        if (initialEntry is { } initial && (initial < 0 || initial >= games.Count))
        {
            throw new ArgumentOutOfRangeException(nameof(initialEntry), initial, "The initial entry is not in the list.");
        }
    }

    internal static (List<byte[]> Banners, int[] EntryBanner) ShareBanners(IReadOnlyList<GameEntry> games)
    {
        var bannerIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var banners = new List<byte[]>();
        var entryBanner = new int[games.Count];
        for (int i = 0; i < games.Count; i++)
        {
            if (games[i].Kind != EntryKind.Game && games[i].BannerPixels is not { Length: >= Rgb5a3.BannerBytes })
            {
                entryBanner[i] = -1;
                continue;
            }

            byte[] pixels = BannerOf(games[i]);
            string key = Convert.ToBase64String(pixels);
            if (!bannerIndex.TryGetValue(key, out int index))
            {
                index = banners.Count;
                bannerIndex.Add(key, index);
                banners.Add(pixels);
            }

            entryBanner[i] = index;
        }

        return (banners, entryBanner);
    }

    private static byte[] BannerOf(GameEntry game) =>
        game.BannerPixels is { Length: >= Rgb5a3.BannerBytes } pixels ? pixels.AsSpan(0, Rgb5a3.BannerBytes).ToArray() : DefaultBanner();

    internal static byte[] DefaultBanner()
    {
        var banner = new byte[Rgb5a3.BannerBytes];
        for (int i = 0; i < banner.Length; i += 2)
        {
            BinaryPrimitives.WriteUInt16BigEndian(banner.AsSpan(i), FirmwarePayloads.DefaultBannerTexel);
        }

        return banner;
    }

    internal static void WriteEntry(Span<byte> entry, GameEntry game, int banner)
    {
        entry[0] = game.Kind switch
        {
            EntryKind.Program => 3,
            EntryKind.App => 4,
            EntryKind.Folder => 2,
            _ => 1,
        };
        entry[1] = game.DiscNumber;
        entry[2] = game.DiscVersion;
        entry[3] = (byte)game.BannerType;
        BinaryPrimitives.WriteUInt16BigEndian(entry[4..], game.Parent < 0 ? None : (ushort)game.Parent);
        BinaryPrimitives.WriteUInt16BigEndian(entry[6..], banner < 0 ? None : (ushort)banner);
        FirmwarePayloads.WriteTexts(entry, game, idOffset: 8, textOffset: 16, out bool shiftJis);
        entry[14] = shiftJis ? (byte)1 : (byte)0;
        entry[15] = (byte)game.Format;
    }
}
