namespace Nautic.Platform.Windows.Hid;

public static class SwitchReports
{
    public const byte FullReport = 0x30;
    public const byte FullReportWithNfc = 0x31;
    public const byte SubcommandReply = 0x21;

    public const int MinimumLength = 13;

    private static readonly (int Offset, byte Bit, int Usage)[] Buttons =
    [
        (3, 0x04, 1),
        (3, 0x08, 2),
        (3, 0x01, 3),
        (3, 0x02, 4),
        (5, 0x40, 5),
        (3, 0x40, 6),
        (5, 0x80, 7),
        (3, 0x80, 8),
        (4, 0x01, 9),
        (4, 0x02, 10),
        (4, 0x08, 11),
        (4, 0x04, 12),
        (4, 0x10, 13),
        (4, 0x20, 14),
    ];

    private static readonly byte[] HatByDirections = BuildHatTable();

    public static PlayStationReports.Outcome TryDecode(ReadOnlySpan<byte> report, out HidDecodedReport decoded)
    {
        decoded = default;
        if (report.IsEmpty || report[0] is not (FullReport or FullReportWithNfc or SubcommandReply))
        {
            return PlayStationReports.Outcome.NotApplicable;
        }

        if (report.Length < MinimumLength)
        {
            return PlayStationReports.Outcome.TooShort;
        }

        uint buttons = 0;
        foreach (var (offset, bit, usage) in Buttons)
        {
            if ((report[offset] & bit) != 0)
            {
                buttons |= 1u << (usage - 1);
            }
        }

        byte left = report[5];
        int directions = ((left & 0x02) != 0 ? 1 : 0)
            | ((left & 0x04) != 0 ? 2 : 0)
            | ((left & 0x01) != 0 ? 4 : 0)
            | ((left & 0x08) != 0 ? 8 : 0);
        decoded = new HidDecodedReport(buttons, HatByDirections[directions], 0, 0, 0, 0, 0, 0) { AxesUnknown = true };
        return PlayStationReports.Outcome.Decoded;
    }

    private static byte[] BuildHatTable()
    {
        var table = new byte[16];
        for (int d = 0; d < 16; d++)
        {
            bool up = (d & 1) != 0, right = (d & 2) != 0, down = (d & 4) != 0, left = (d & 8) != 0;
            if (up && down)
            {
                up = down = false;
            }

            if (left && right)
            {
                left = right = false;
            }

            table[d] = (up, right, down, left) switch
            {
                (true, false, false, false) => 0,
                (true, true, false, false) => 1,
                (false, true, false, false) => 2,
                (false, true, true, false) => 3,
                (false, false, true, false) => 4,
                (false, false, true, true) => 5,
                (false, false, false, true) => 6,
                (true, false, false, true) => 7,
                _ => 8,
            };
        }

        return table;
    }
}
