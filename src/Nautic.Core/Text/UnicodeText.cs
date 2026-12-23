namespace Nautic.Core.Text;

public static class UnicodeText
{
    public static string Strip(string value)
    {
        int start = 0;
        int end = value.Length;
        while (start < end && IsSpace(value[start]))
        {
            start++;
        }

        while (end > start && IsSpace(value[end - 1]))
        {
            end--;
        }

        return value[start..end];
    }

    public static bool IsSpace(char c) => c switch
    {
        >= '\t' and <= '\r' => true,
        >= '\u001C' and <= ' ' => true,
        '\u0085' or '\u00A0' or '\u1680' => true,
        >= '\u2000' and <= '\u200A' => true,
        '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' => true,
        _ => false,
    };

    public static string Lower(string value) =>
        value.Replace("\u0130", "i\u0307", StringComparison.Ordinal).ToLowerInvariant();

    public static int CompareCodePoints(string? left, string? right)
    {
        if (ReferenceEquals(left, right))
        {
            return 0;
        }

        if (left is null)
        {
            return -1;
        }

        if (right is null)
        {
            return 1;
        }

        var a = left.EnumerateRunes();
        var b = right.EnumerateRunes();
        while (true)
        {
            bool hasA = a.MoveNext();
            bool hasB = b.MoveNext();
            if (!hasA || !hasB)
            {
                return hasA.CompareTo(hasB);
            }

            int diff = a.Current.Value.CompareTo(b.Current.Value);
            if (diff != 0)
            {
                return diff;
            }
        }
    }

    public static IComparer<string> CodePointComparer { get; } = Comparer<string>.Create(CompareCodePoints);
}
