using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nautic.Core.Firmware;

public sealed record FirmwareRegion(
    string Name,
    uint Magic,
    uint Address,
    int HeaderBytes,
    long MaxPayloadBytes,
    int EntryBytes,
    int MaxEntries,
    int Format = 2,
    int BannerBytes = 0,
    int MaxBanners = 0,
    uint AramAddress = 0)
{
    public long MaxFootprint => Format >= 3 ? MaxPayloadBytes
        : HeaderBytes + (EntryBytes > 0 ? (long)EntryBytes * MaxEntries : MaxPayloadBytes);

    public ulong MaxEnd => Address + (ulong)MaxFootprint;
}

public readonly record struct RegionOverlap(string First, string Second, ulong Start, ulong End)
{
    public ulong Bytes => End - Start;
}

public static class FirmwareContracts
{
    public const string ProductionId = "dolphin-boot";

    public const int ProductionMenuCapacity = 1024;

    public const int ProductionMenuCapacityWithLogo = 1024;
}

public sealed record FirmwareContract(
    string Id,
    string Status,
    bool ProductionAllowed,
    string BaseDolFile,
    string BaseDolSha256,
    int SectionAlignment,
    uint ReservedLimit,
    FirmwareRegion Config,
    FirmwareRegion Ipl,
    FirmwareRegion GameBlob,
    IReadOnlyList<string> KnownDefects,
    FirmwareRegion? Catalog = null,
    int SupportedGames = 0)
{
    public const string ConfigRegionName = "config";
    public const string IplRegionName = "ipl";
    public const string GameBlobRegionName = "gameBlob";

    public const string CatalogRegionName = "bannerCatalog";

    public int MaxGamesFor(bool customLogo)
    {
        int capacity = LayoutCapacity(customLogo);
        return SupportedGames > 0 ? Math.Min(capacity, SupportedGames) : capacity;
    }

    public int LayoutCapacity(bool customLogo)
    {
        if (GameBlob.Format >= GameBlobV4.Version && Catalog is { } catalog)
        {
            return GameBlobV4.Capacity(GameBlob, catalog, customLogo);
        }

        return 0;
    }

    public IReadOnlyList<FirmwareRegion> Regions => Catalog is { } catalog ? [catalog, Config, Ipl, GameBlob] : [Config, Ipl, GameBlob];

    public IReadOnlyList<RegionOverlap> FindRegionOverlaps()
    {
        var regions = Regions;
        var overlaps = new List<RegionOverlap>();
        for (int i = 0; i < regions.Count; i++)
        {
            for (int j = i + 1; j < regions.Count; j++)
            {
                ulong start = Math.Max(regions[i].Address, regions[j].Address);
                ulong end = Math.Min(regions[i].MaxEnd, regions[j].MaxEnd);
                if (start < end)
                {
                    overlaps.Add(new RegionOverlap(regions[i].Name, regions[j].Name, start, end));
                }
            }
        }

        return overlaps;
    }

    public IReadOnlyList<string> GetLayoutProblems()
    {
        var problems = new List<string>();
        foreach (var overlap in FindRegionOverlaps())
        {
            problems.Add($"Regions {overlap.First} and {overlap.Second} overlap by {overlap.Bytes} bytes at 0x{overlap.Start:X}.");
        }

        foreach (var region in Regions)
        {
            if (region.Address % (uint)SectionAlignment != 0)
            {
                problems.Add($"Region {region.Name} address 0x{region.Address:X8} is not {SectionAlignment}-byte aligned.");
            }
        }

        if (GameBlob.Format >= GameBlobV4.Version && Catalog is null)
        {
            problems.Add($"DLGL version {GameBlob.Format} needs a '{CatalogRegionName}' region.");
        }
        if (GameBlob.Format < GameBlobV4.Version)
        {
            problems.Add($"DLGL version {GameBlob.Format} is not supported; version {GameBlobV4.Version} is required.");
        }

        if (GameBlob.MaxEnd > ReservedLimit)
        {
            problems.Add($"Region {GameBlob.Name} can reach 0x{GameBlob.MaxEnd:X}, past the reserved limit 0x{ReservedLimit:X8}.");
        }

        return problems;
    }

    public bool IsProductionEligible => ProductionAllowed && KnownDefects.Count == 0 && GetLayoutProblems().Count == 0;

    public bool MatchesBaseDol(ReadOnlySpan<byte> baseDol) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(baseDol)), BaseDolSha256, StringComparison.OrdinalIgnoreCase);

    public static FirmwareContract Load(string contractJsonPath) => Parse(File.ReadAllText(contractJsonPath));

    public static FirmwareContract Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var regions = root.GetProperty("regions").EnumerateArray()
                .Select(ParseRegion)
                .ToDictionary(r => r.Name, StringComparer.Ordinal);
            var baseDol = root.GetProperty("baseDol");
            var defects = root.TryGetProperty("knownDefects", out var d)
                ? d.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray()
                : [];

            return new FirmwareContract(
                Id: RequiredString(root, "id"),
                Status: RequiredString(root, "status"),
                ProductionAllowed: root.GetProperty("productionAllowed").GetBoolean(),
                BaseDolFile: RequiredString(baseDol, "file"),
                BaseDolSha256: RequiredString(baseDol, "sha256"),
                SectionAlignment: root.GetProperty("sectionAlignment").GetInt32(),
                ReservedLimit: ParseHex(RequiredString(root, "reservedLimit")),
                Config: RequiredRegion(regions, ConfigRegionName),
                Ipl: RequiredRegion(regions, IplRegionName),
                GameBlob: RequiredRegion(regions, GameBlobRegionName),
                KnownDefects: defects,
                Catalog: regions.GetValueOrDefault(CatalogRegionName),
                SupportedGames: root.TryGetProperty("supportedGames", out var supported) ? supported.GetInt32() : 0);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new FirmwareContractException($"Invalid firmware contract: {ex.Message}", ex);
        }
    }

    private static FirmwareRegion ParseRegion(JsonElement e) => new(
        Name: RequiredString(e, "name"),
        Magic: ParseHex(RequiredString(e, "magic")),
        Address: ParseHex(RequiredString(e, "address")),
        HeaderBytes: e.GetProperty("headerBytes").GetInt32(),
        MaxPayloadBytes: e.TryGetProperty("maxPayloadBytes", out var max) ? max.GetInt64() : 0,
        EntryBytes: e.TryGetProperty("entryBytes", out var entry) ? entry.GetInt32() : 0,
        MaxEntries: e.TryGetProperty("maxEntries", out var count) ? count.GetInt32() : 0,
        Format: e.TryGetProperty("format", out var format) ? format.GetInt32() : 2,
        BannerBytes: e.TryGetProperty("bannerBytes", out var banner) ? banner.GetInt32() : 0,
        MaxBanners: e.TryGetProperty("maxBanners", out var banners) ? banners.GetInt32() : 0,
        AramAddress: e.TryGetProperty("aramAddress", out var aram) ? ParseHex(aram.GetString() ?? string.Empty) : 0);

    private static FirmwareRegion RequiredRegion(Dictionary<string, FirmwareRegion> regions, string name) =>
        regions.TryGetValue(name, out var region)
            ? region
            : throw new FirmwareContractException($"Region '{name}' is missing.");

    private static string RequiredString(JsonElement e, string property) =>
        e.GetProperty(property).GetString() ?? throw new FirmwareContractException($"'{property}' must be a string.");

    private static uint ParseHex(string value)
    {
        if (!value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException($"'{value}' is not a 0x-prefixed hex value.");
        }

        return uint.Parse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    }
}

public sealed class FirmwareContractException : Exception
{
    public FirmwareContractException(string message)
        : base(message)
    {
    }

    public FirmwareContractException()
    {
    }

    public FirmwareContractException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
