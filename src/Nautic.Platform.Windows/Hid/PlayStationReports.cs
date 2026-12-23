using System.Buffers.Binary;

namespace Nautic.Platform.Windows.Hid;

public static class PlayStationReports
{
    public const byte DualShock4Bluetooth = 0x11;
    public const byte DualSenseBluetooth = 0x31;
    public const int BluetoothReportSize = 78;
    private const byte InputCrcSeed = 0xA1;

    private static readonly uint[] CrcTable = BuildTable();

    public enum Outcome
    {
        NotApplicable,

        Decoded,

        TooShort,

        BadCrc,
    }

    public static Outcome TryDecode(HidReportFamily family, ReadOnlySpan<byte> report, out HidDecodedReport decoded)
    {
        decoded = default;
        if (report.IsEmpty)
        {
            return Outcome.NotApplicable;
        }

        (byte id, int offset) = family switch
        {
            HidReportFamily.DualShock4 => (DualShock4Bluetooth, 3),
            HidReportFamily.DualSense => (DualSenseBluetooth, 2),
            _ => ((byte)0, -1),
        };
        if (offset < 0 || report[0] != id)
        {
            return Outcome.NotApplicable;
        }

        if (report.Length < BluetoothReportSize)
        {
            return Outcome.TooShort;
        }

        var data = report[..BluetoothReportSize];
        if (!CrcMatches(data))
        {
            return Outcome.BadCrc;
        }

        var c = data[offset..];
        decoded = family == HidReportFamily.DualShock4
            ? Decode(c[0], c[1], c[2], c[3], c[4], c[5], c[6], c[7], c[8])
            : Decode(c[0], c[1], c[2], c[3], c[7], c[8], c[9], c[4], c[5]);
        return Outcome.Decoded;
    }

    public static bool CrcMatches(ReadOnlySpan<byte> report)
    {
        if (report.Length < 5)
        {
            return false;
        }

        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(report[^4..]);
        return Crc32(report[..^4]) == stored;
    }

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = Step(0xFFFFFFFFu, InputCrcSeed);
        foreach (byte b in data)
        {
            crc = Step(crc, b);
        }

        return ~crc;
    }

    private static uint Step(uint crc, byte b) => CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);

    private static HidDecodedReport Decode(byte x, byte y, byte rightX, byte rightY, byte buttons0, byte buttons1, byte buttons2, byte l2, byte r2)
    {
        uint buttons = (uint)(buttons0 >> 4) | ((uint)buttons1 << 4) | ((uint)(buttons2 & 0x07) << 12);
        byte hat = (byte)(buttons0 & 0x0F);
        return new HidDecodedReport(buttons, hat > 7 ? (byte)8 : hat, x, y, rightX, rightY, l2, r2);
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }
}
