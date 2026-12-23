using System.Buffers.Binary;
using Nautic.Core.GameCube;
using Nautic.Core.Library;

namespace Nautic.Core.Firmware;

public static class FirmwarePayloads
{
    public const ushort DefaultBannerTexel = 0x8210;

    public static byte[] BuildConfig(FirmwareRegion region, ReadOnlySpan<byte> configIni)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (configIni.Length > region.MaxPayloadBytes)
        {
            throw new ArgumentException($"config.ini exceeds the maximum of {region.MaxPayloadBytes} bytes.", nameof(configIni));
        }

        var payload = new byte[region.HeaderBytes + configIni.Length];
        BinaryPrimitives.WriteUInt32BigEndian(payload, region.Magic);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4), (uint)configIni.Length);
        configIni.CopyTo(payload.AsSpan(region.HeaderBytes));
        return payload;
    }

    public static byte[] BuildIpl(FirmwareRegion region, ReadOnlySpan<byte> iplRom)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (iplRom.Length != region.MaxPayloadBytes)
        {
            throw new ArgumentException($"IPL.bin must be exactly {region.MaxPayloadBytes} bytes, got {iplRom.Length}.", nameof(iplRom));
        }

        var payload = new byte[region.HeaderBytes + iplRom.Length];
        BinaryPrimitives.WriteUInt32BigEndian(payload, region.Magic);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4), (uint)iplRom.Length);
        iplRom.CopyTo(payload.AsSpan(region.HeaderBytes));
        return payload;
    }

    internal static int WriteTexts(Span<byte> entry, GameEntry game, int idOffset, int textOffset, out bool shiftJis)
    {
        int o = idOffset;
        foreach (char c in game.GameId)
        {
            if (o == idOffset + 6)
            {
                break;
            }

            if (c < 0x80)
            {
                entry[o++] = (byte)c;
            }
        }

        shiftJis = entry[idOffset + 3] == (byte)'J'
            || (game.Kind != EntryKind.Game && GcText.NeedsShiftJis(game.GameName + game.FullGameName + game.Description));
        var original = shiftJis ? game.ShiftJisText : null;
        o = textOffset;
        o = WriteText(entry, o, game.GameName, original?.GameName, shiftJis, 32);
        o = WriteText(entry, o, game.Company, original?.Company, shiftJis, 32);
        o = WriteText(entry, o, game.FullGameName, original?.FullGameName, shiftJis, 64);
        o = WriteText(entry, o, game.FullCompany, original?.FullCompany, shiftJis, 64);
        return WriteText(entry, o, game.Description, original?.Description, shiftJis, 128);
    }

    private static int WriteText(Span<byte> entry, int offset, string text, byte[]? original, bool shiftJis, int length)
    {
        byte[] field = original is not null ? GcText.FitShiftJisField(original, length)
            : shiftJis ? GcText.EncodeShiftJisField(text, length)
            : GcText.EncodeField(text, length);
        field.CopyTo(entry[offset..]);
        return offset + length;
    }
}
