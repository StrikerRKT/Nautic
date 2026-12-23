namespace Nautic.Core.GameCube;

public enum BannerType : byte
{
    Bnr1 = 0,

    Bnr2 = 1,
}

public enum BannerLanguage
{
    English = 0,
    German = 1,
    French = 2,
    Spanish = 3,
    Italian = 4,
    Dutch = 5,
}

public sealed record BannerInfo(
    BannerType Type,
    byte[] Pixels,
    string GameName,
    string Company,
    string FullGameName,
    string FullCompany,
    string Description,
    BannerTextBytes? ShiftJisText = null);

public sealed record BannerTextBytes(byte[] GameName, byte[] Company, byte[] FullGameName, byte[] FullCompany, byte[] Description);

public static class OpeningBanner
{
    public const int PixelOffset = 0x20;
    public const int DescriptionOffset = 0x1820;
    public const int DescriptionSize = 320;

    public static BannerInfo? Parse(ReadOnlySpan<byte> bnr, BannerLanguage preferred, bool shiftJis = false)
    {
        if (bnr.Length < DescriptionOffset + DescriptionSize)
        {
            return null;
        }

        BannerType type;
        if (bnr[..4].SequenceEqual("BNR1"u8))
        {
            type = BannerType.Bnr1;
        }
        else if (bnr[..4].SequenceEqual("BNR2"u8))
        {
            type = BannerType.Bnr2;
        }
        else
        {
            return null;
        }

        int descriptions = (bnr.Length - DescriptionOffset) / DescriptionSize;
        int preferredIndex = (int)preferred;
        int[] order = type == BannerType.Bnr2 && preferredIndex != 0 && descriptions > preferredIndex
            ? [preferredIndex, 0]
            : [0];

        foreach (int index in order)
        {
            var block = bnr.Slice(DescriptionOffset + (index * DescriptionSize), DescriptionSize);
            string gameName = Decode(block[..32], shiftJis);
            string company = Decode(block[32..64], shiftJis);
            string fullName = Decode(block[64..128], shiftJis);
            string fullCompany = Decode(block[128..192], shiftJis);
            string description = Decode(block[192..320], shiftJis);
            if (gameName.Length > 0 || fullName.Length > 0)
            {
                BannerTextBytes? original = shiftJis
                    ? new BannerTextBytes(
                        Raw(block[..32], block[64..128], gameName.Length > 0),
                        Raw(block[32..64], block[128..192], company.Length > 0),
                        Raw(block[64..128], block[..32], fullName.Length > 0),
                        Raw(block[128..192], block[32..64], fullCompany.Length > 0),
                        GcText.UpToNul(block[192..320]).ToArray())
                    : null;
                return new BannerInfo(
                    type,
                    bnr.Slice(PixelOffset, Rgb5a3.BannerBytes).ToArray(),
                    GameName: gameName.Length > 0 ? gameName : fullName,
                    Company: company.Length > 0 ? company : fullCompany,
                    FullGameName: fullName.Length > 0 ? fullName : gameName,
                    FullCompany: fullCompany.Length > 0 ? fullCompany : company,
                    Description: description,
                    ShiftJisText: original);
            }
        }

        return null;
    }

    private static string Decode(ReadOnlySpan<byte> field, bool shiftJis) =>
        shiftJis ? GcText.DecodeShiftJisField(field) : GcText.DecodeField(field);

    private static byte[] Raw(ReadOnlySpan<byte> field, ReadOnlySpan<byte> fallback, bool useField) =>
        GcText.UpToNul(useField ? field : fallback).ToArray();
}
