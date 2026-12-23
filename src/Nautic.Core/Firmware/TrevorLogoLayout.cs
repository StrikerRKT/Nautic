using System.Globalization;
using System.Text;

namespace Nautic.Core.Firmware;

public enum LogoTextProblem
{
    None,

    Empty,

    MissingCharacters,

    TooLong,
}

public readonly record struct LogoSegment(int Start, int Length, bool Primary);

public readonly record struct LogoMeasure(double AdvanceWidth, double InkLeft, double InkRight, double InkTop, double InkBottom);

public readonly record struct LogoPlacement(int Size, double AdvanceLeft, double BaselineY);

public static class TrevorLogoLayout
{
    public const int Width = 328;
    public const int Height = 40;
    public const double CenterX = 164;
    public const double Top = 0.5;
    public const double HangingShare = 0.8;
    public const int StartSize = 9;

    public const int MinimumSize = 12;

    public const double PrimaryAscent = 1.05;

    public const double PrimaryCapHeight = 0.8;

    public const char NarrowSpace = '\u202F';

    private static readonly Dictionary<char, string> FullUpper = new()
    {
        ['ß'] = "SS", ['ı'] = "I", ['ſ'] = "S", ['ŉ'] = "ʼN", ['ǰ'] = "J̌", ['ẖ'] = "H̱", ['ẗ'] = "T̈",
        ['ẘ'] = "W̊", ['ẙ'] = "Y̊", ['ẚ'] = "Aʾ", ['և'] = "ԵՒ", ['ﬀ'] = "FF", ['ﬁ'] = "FI", ['ﬂ'] = "FL",
        ['ﬃ'] = "FFI", ['ﬄ'] = "FFL", ['ﬅ'] = "ST", ['ﬆ'] = "ST",
    };

    public static string Prepare(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var upper = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsControl(c) || c is (char)0x2028 or (char)0x2029)
            {
                upper.Append(' ');
            }
            else if (FullUpper.TryGetValue(c, out string? mapped))
            {
                upper.Append(mapped);
            }
            else
            {
                upper.Append(char.ToUpperInvariant(c));
            }
        }

        string s = upper.ToString().Normalize(NormalizationForm.FormC);
        s = ReplaceFirst(s, "  ", "\t");
        s = ReplaceFirst(s, " ", NarrowSpace.ToString());
        return ReplaceFirst(s, "\t", " ");
    }

    public static bool IsSpace(string element) => element is " " or "\u202F";

    public static bool IsPrimary(string element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return IsSpace(element) || (element.Length == 1 && element[0] is >= '!' and <= '~' and not '-' and not '_' and not '`');
    }

    public static IReadOnlyList<LogoSegment> Segments(string prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        var elements = new List<(int Start, string Text)>();
        var e = StringInfo.GetTextElementEnumerator(prepared);
        while (e.MoveNext())
        {
            elements.Add((e.ElementIndex, (string)e.Current));
        }

        bool previous = elements.Where(x => !IsSpace(x.Text)).Select(x => (bool?)IsPrimary(x.Text)).FirstOrDefault() ?? true;
        var segments = new List<LogoSegment>();
        foreach (var (start, element) in elements)
        {
            bool primary = IsSpace(element) ? previous : IsPrimary(element);
            previous = primary;
            if (segments.Count > 0 && segments[^1].Primary == primary)
            {
                segments[^1] = segments[^1] with { Length = segments[^1].Length + element.Length };
            }
            else
            {
                segments.Add(new LogoSegment(start, element.Length, primary));
            }
        }

        return segments;
    }

    public static bool IsRightToLeft(string prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        for (int i = 0; i < prepared.Length; i++)
        {
            int c = char.IsSurrogatePair(prepared, i) ? char.ConvertToUtf32(prepared, i) : prepared[i];
            if (c is (>= 0x0590 and <= 0x08FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF) or (>= 0x10800 and <= 0x10FFF) or (>= 0x1E800 and <= 0x1EFFF))
            {
                return true;
            }

            if (char.IsLetter(prepared, i))
            {
                return false;
            }

            i += c > 0xFFFF ? 1 : 0;
        }

        return false;
    }

    public static string? FallbackCulture(string prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        bool kana = prepared.Any(c => c is (>= '぀' and <= 'ヿ') or (>= 'ㇰ' and <= 'ㇿ') or (>= 'ｦ' and <= 'ﾟ'));
        bool han = prepared.Any(c => c is (>= '㐀' and <= '䶿') or (>= '一' and <= '鿿') or (>= '豈' and <= '﫿'));
        return kana ? "ja-JP" : han ? "zh-CN" : null;
    }

    public static double FallbackScale(double capHeight) =>
        capHeight > 0 ? Math.Clamp(PrimaryCapHeight / capHeight, 1.0, 1.25) : 1.0;

    public const double FallbackMargin = 1;

    public static LogoPlacement? Fit(LogoMeasure measure, double margin = 0)
    {
        int size = 0;
        for (int s = StartSize; Place(measure, s, margin) is not null; s++)
        {
            size = s;
        }

        return size >= MinimumSize ? Place(measure, size, margin) : null;
    }

    public static LogoPlacement? Place(LogoMeasure measure, int size, double margin = 0)
    {
        double left = CenterX - (measure.AdvanceWidth * size / 2);
        double baseline = Top + (HangingShare * PrimaryAscent * size);
        baseline += Math.Max(0, margin - (baseline + (measure.InkTop * size)));
        bool fits = measure.AdvanceWidth * size < Width
            && baseline - Top + (Math.Max(0, measure.InkBottom) * size) < Height
            && left + (measure.InkLeft * size) >= margin
            && left + (measure.InkRight * size) <= Width - margin
            && baseline + (measure.InkBottom * size) <= Height - margin;
        return fits ? new LogoPlacement(size, left, baseline) : null;
    }

    private static string ReplaceFirst(string s, string find, string with)
    {
        int i = s.IndexOf(find, StringComparison.Ordinal);
        return i < 0 ? s : string.Concat(s.AsSpan(0, i), with, s.AsSpan(i + find.Length));
    }
}
