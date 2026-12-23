using System.Buffers.Binary;
using Nautic.Core.GameCube;
using Nautic.Core.Library;

namespace Nautic.Core.Firmware;

public static class GameBlobV4
{
    public const int Version = 4;
    public const int HeaderBytes = 96;
    public const int CatalogHeaderBytes = 32;
    public const uint CatalogMagic = 0x43415447;
    public const int CatalogVersion = 1;
    private const int CrcOffset = 0x34;
    private const int Alignment = 32;

    public sealed record Payloads(byte[] Blob, byte[] Catalog, int Banners);

    public static int Capacity(FirmwareRegion blob, FirmwareRegion catalog, bool customLogo)
    {
        ArgumentNullException.ThrowIfNull(blob);
        ArgumentNullException.ThrowIfNull(catalog);
        long space = blob.MaxPayloadBytes - HeaderBytes - (Alignment - 4) - Rgb5a3.BannerBytes - (customLogo ? GameBlobV3.LogoBytes : 0);
        long fit = space > 0 ? space / (blob.EntryBytes + 4) : 0;
        return (int)Math.Min(Math.Min(fit, blob.MaxEntries), MaxBanners(catalog));
    }

    public static int MaxBanners(FirmwareRegion catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        long fit = (catalog.MaxPayloadBytes - CatalogHeaderBytes) / Rgb5a3.BannerBytes;
        return (int)Math.Min(fit, catalog.MaxBanners > 0 ? catalog.MaxBanners : fit);
    }

    public static long Bytes(int entries, int banners, bool customLogo) =>
        HeaderBytes + ((long)entries * GameBlobV3.EntryBytes) + (banners * 4L) + (Alignment - 4) + Rgb5a3.BannerBytes + (customLogo ? GameBlobV3.LogoBytes : 0);

    public static Payloads Build(FirmwareRegion region, FirmwareRegion catalog, IReadOnlyList<GameEntry> games, byte[]? logo = null, int? initialEntry = null)
    {
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(games);
        if (region.Format < Version || region.EntryBytes != GameBlobV3.EntryBytes || region.BannerBytes != Rgb5a3.BannerBytes)
        {
            throw new ArgumentException($"Region {region.Name} is not a DLGL version 4 region.", nameof(region));
        }

        GameBlobV3.CheckList(region, games, logo, initialEntry);
        var (banners, entryBanner) = GameBlobV3.ShareBanners(games);
        if (banners.Count > MaxBanners(catalog))
        {
            throw new ArgumentException($"{banners.Count} banners exceed the catalogue's {MaxBanners(catalog)}.", nameof(games));
        }

        int entriesOffset = HeaderBytes;
        int crcsOffset = entriesOffset + (games.Count * GameBlobV3.EntryBytes);
        int fallbackOffset = (crcsOffset + (banners.Count * 4) + Alignment - 1) & ~(Alignment - 1);
        int logoOffset = fallbackOffset + Rgb5a3.BannerBytes;
        int total = logoOffset + (logo?.Length ?? 0);
        if (total > region.MaxPayloadBytes)
        {
            throw new ArgumentException($"The game list needs {total} bytes; the region holds {region.MaxPayloadBytes}.", nameof(games));
        }

        var cat = new byte[CatalogHeaderBytes + (banners.Count * Rgb5a3.BannerBytes)];
        for (int b = 0; b < banners.Count; b++)
        {
            banners[b].CopyTo(cat, CatalogHeaderBytes + (b * Rgb5a3.BannerBytes));
        }

        uint payloadCrc = Crc32.Compute(cat.AsSpan(CatalogHeaderBytes));
        BinaryPrimitives.WriteUInt32BigEndian(cat, CatalogMagic);
        BinaryPrimitives.WriteUInt32BigEndian(cat.AsSpan(0x04), CatalogVersion);
        BinaryPrimitives.WriteUInt32BigEndian(cat.AsSpan(0x08), (uint)banners.Count);
        BinaryPrimitives.WriteUInt32BigEndian(cat.AsSpan(0x0C), Rgb5a3.BannerBytes);
        BinaryPrimitives.WriteUInt32BigEndian(cat.AsSpan(0x10), (uint)(cat.Length - CatalogHeaderBytes));
        BinaryPrimitives.WriteUInt32BigEndian(cat.AsSpan(0x14), payloadCrc);

        var blob = new byte[total];
        var h = blob.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(h, region.Magic);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x04..], Version);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x08..], HeaderBytes);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x0C..], (uint)games.Count);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x10..], GameBlobV3.EntryBytes);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x14..], (uint)entriesOffset);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x18..], (uint)banners.Count);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x1C..], Rgb5a3.BannerBytes);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x20..], (uint)crcsOffset);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x24..], logo is null ? 0u : (uint)logoOffset);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x28..], logo is null ? 0u : (uint)logo.Length);
        BinaryPrimitives.WriteUInt16BigEndian(h[0x2C..], initialEntry is { } start ? (ushort)start : GameBlobV3.None);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x30..], (uint)total);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x40..], catalog.Address);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x44..], catalog.AramAddress);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x48..], (uint)cat.Length);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x4C..], payloadCrc);
        BinaryPrimitives.WriteUInt32BigEndian(h[0x50..], (uint)fallbackOffset);

        for (int i = 0; i < games.Count; i++)
        {
            GameBlobV3.WriteEntry(blob.AsSpan(entriesOffset + (i * GameBlobV3.EntryBytes), GameBlobV3.EntryBytes), games[i], entryBanner[i]);
        }

        for (int b = 0; b < banners.Count; b++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(h[(crcsOffset + (b * 4))..], Crc32.Compute(banners[b]));
        }

        GameBlobV3.DefaultBanner().CopyTo(blob, fallbackOffset);
        logo?.CopyTo(blob, logoOffset);
        BinaryPrimitives.WriteUInt32BigEndian(h[CrcOffset..], Crc32.Compute(blob));
        return new Payloads(blob, cat, banners.Count);
    }
}
