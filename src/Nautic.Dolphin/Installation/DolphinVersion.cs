using System.Globalization;
using System.Text.RegularExpressions;

namespace Nautic.Dolphin.Installation;

public enum DolphinVersionScheme
{
    Modern,

    Legacy,
}

public sealed partial record DolphinVersion(DolphinVersionScheme Scheme, int Major, int Minor, string Hotfix, int DevCommits, string Text)
    : IComparable<DolphinVersion>
{
    public static DolphinVersion? Parse(string? output)
    {
        string line = (output ?? string.Empty).Trim().Split('\n')[0].Trim();
        var modern = ModernRegex().Match(line);
        if (modern.Success)
        {
            string yymm = modern.Groups["yymm"].Value;
            return new DolphinVersion(
                DolphinVersionScheme.Modern,
                Int(yymm[..2]),
                Int(yymm[2..]),
                modern.Groups["hotfix"].Value,
                modern.Groups["dev"].Success ? Int(modern.Groups["dev"].Value) : 0,
                line["Dolphin ".Length..]);
        }

        var legacy = LegacyRegex().Match(line);
        if (legacy.Success)
        {
            return new DolphinVersion(
                DolphinVersionScheme.Legacy,
                Int(legacy.Groups["major"].Value),
                Int(legacy.Groups["minor"].Value),
                string.Empty,
                legacy.Groups["dev"].Success ? Int(legacy.Groups["dev"].Value) : 0,
                line["Dolphin ".Length..]);
        }

        return null;
    }

    public int CompareTo(DolphinVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        return (Scheme, Major, Minor, Hotfix, DevCommits).CompareTo((other.Scheme, other.Major, other.Minor, other.Hotfix, other.DevCommits));
    }

    public override string ToString() => Text;

    public static bool operator <(DolphinVersion? left, DolphinVersion? right) => Compare(left, right) < 0;

    public static bool operator <=(DolphinVersion? left, DolphinVersion? right) => Compare(left, right) <= 0;

    public static bool operator >(DolphinVersion? left, DolphinVersion? right) => Compare(left, right) > 0;

    public static bool operator >=(DolphinVersion? left, DolphinVersion? right) => Compare(left, right) >= 0;

    private static int Compare(DolphinVersion? left, DolphinVersion? right) =>
        left is null ? (right is null ? 0 : -1) : left.CompareTo(right);

    private static int Int(string value) => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^Dolphin (?<yymm>\d{4})(?<hotfix>[a-z]?)(?:-(?<dev>\d+))?(?:[-\s].*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex ModernRegex();

    [GeneratedRegex(@"^Dolphin (?<major>\d+)\.(?<minor>\d+)(?:-(?<dev>\d+))?(?:[-\s].*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex LegacyRegex();
}
