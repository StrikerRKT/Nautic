using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.TextFormatting;
using Nautic.Core.Firmware;
using Nautic.Core.Settings;

namespace Nautic.App.Services;

internal sealed record LogoComposition(string Text, int Size, LogoTextProblem Problem, string Missing, IReadOnlyList<string> Fonts);

internal static class LogoRenderer
{
    public const string FamilyName = "GAMECUBEN";
    public const string FaceName = "DualSet";

    private const double ReferenceSize = 100;

    private static readonly Lazy<(Typeface Typeface, GlyphTypeface Glyphs)> Font = new(LoadFont);

    private static readonly Typeface Fallback = new(new FontFamily("Global User Interface"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private static readonly TextFormatter Formatter = TextFormatter.Create(TextFormattingMode.Ideal);

    public static bool Available
    {
        get
        {
            try
            {
                return Font.Value.Glyphs is not null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
            {
                return false;
            }
        }
    }

    public static (byte[]? Pixels, LogoComposition Composition) Render(string text, RgbColor color) => Render(text, color, 0);

    public static (byte[]? Pixels, LogoComposition Composition) Render(string text, RgbColor color, int margin)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(margin);
        var brush = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        brush.Freeze();
        var (line, composition) = Compose(text, brush);
        if (line is null)
        {
            return (null, composition);
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            line.Draw(dc, margin);
        }

        int width = CubeLogo.Width + (2 * margin), height = CubeLogo.Height + (2 * margin);
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var straight = new FormatConvertedBitmap(target, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[width * height * 4];
        straight.CopyPixels(pixels, width * 4, 0);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        }

        return (pixels, composition);
    }

    private static (PlacedLine? Line, LogoComposition Composition) Compose(string text, Brush brush)
    {
        string prepared = TrevorLogoLayout.Prepare(text);
        LogoComposition Refused(LogoTextProblem problem, string missing = "", IReadOnlyList<string>? fonts = null) =>
            new(prepared, 0, problem, missing, fonts ?? []);

        if (prepared.All(c => c is ' ' or TrevorLogoLayout.NarrowSpace))
        {
            return (null, Refused(LogoTextProblem.Empty));
        }

        var source = new Source(prepared, Font.Value.Typeface, brush);
        var first = source.Format(ReferenceSize);
        if (first.Missing)
        {
            return (null, Refused(LogoTextProblem.MissingCharacters, MissingElements(prepared, brush)));
        }

        source.ScaleFallbackRuns(first.Runs);
        var reference = source.Format(ReferenceSize);
        if (reference.Ink.IsEmpty)
        {
            return (null, Refused(LogoTextProblem.Empty));
        }

        var fonts = reference.Fonts;
        double margin = source.UsesFallback ? TrevorLogoLayout.FallbackMargin : 0;
        if (TrevorLogoLayout.Fit(reference.Measure(ReferenceSize), margin) is not { } fit)
        {
            return (null, Refused(LogoTextProblem.TooLong, fonts: fonts));
        }

        for (int size = fit.Size; size >= TrevorLogoLayout.MinimumSize; size--)
        {
            var line = source.Format(size);
            if (TrevorLogoLayout.Place(line.Measure(size), size, margin) is { } place)
            {
                var origin = new Point(place.AdvanceLeft - line.Advance.Left, place.BaselineY - line.Baseline);
                return (new PlacedLine(line.Drawings, (Vector)origin), new LogoComposition(prepared, size, LogoTextProblem.None, string.Empty, fonts));
            }
        }

        return (null, Refused(LogoTextProblem.TooLong, fonts: fonts));
    }

    private static string MissingElements(string prepared, Brush brush)
    {
        var missing = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(prepared);
        while (e.MoveNext())
        {
            string element = (string)e.Current;
            if (!TrevorLogoLayout.IsSpace(element) && !missing.Contains(element)
                && new Source(element, Font.Value.Typeface, brush).Format(ReferenceSize).Missing)
            {
                missing.Add(element);
            }
        }

        if (missing.Count == 0)
        {
            missing.Add(prepared);
        }

        return string.Join(' ', missing.Select(m => m.EnumerateRunes().All(r => Rune.GetUnicodeCategory(r) is UnicodeCategory.OtherNotAssigned or UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate)
            ? string.Join(' ', m.EnumerateRunes().Select(r => $"U+{r.Value:X4}"))
            : m));
    }

    private static (Typeface, GlyphTypeface) LoadFont()
    {
        var family = new FontFamily(new Uri("pack://application:,,,/"), "./Fonts/#" + FamilyName + " " + FaceName);
        var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        if (!typeface.TryGetGlyphTypeface(out var glyphs)
            || !glyphs.FamilyNames.Values.Any(n => n.Equals(FamilyName, StringComparison.OrdinalIgnoreCase))
            || !glyphs.FaceNames.Values.Any(n => n.Equals(FaceName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("The embedded boot-logo typeface (GAMECUBEN DualSet) is missing or was substituted.");
        }

        return (typeface, glyphs);
    }

    private static bool IsPrimary(GlyphTypeface glyphs) => glyphs.FamilyNames.Values.Any(n => n.Equals(FamilyName, StringComparison.OrdinalIgnoreCase));

    private sealed record PlacedLine(IReadOnlyList<GlyphRunDrawing> Drawings, Vector Offset)
    {
        public void Draw(DrawingContext dc, int margin)
        {
            var offset = Offset + new Vector(margin, margin);
            foreach (var drawing in Drawings)
            {
                var r = drawing.GlyphRun;
                var moved = new GlyphRun(
                    r.GlyphTypeface, r.BidiLevel, r.IsSideways, r.FontRenderingEmSize, r.PixelsPerDip, r.GlyphIndices, r.BaselineOrigin + offset,
                    r.AdvanceWidths, r.GlyphOffsets, r.Characters, r.DeviceFontName, r.ClusterMap, r.CaretStops, r.Language);
                if (IsPrimary(moved.GlyphTypeface))
                {
                    dc.DrawGlyphRun(drawing.ForegroundBrush, moved);
                }
                else
                {
                    dc.DrawGeometry(drawing.ForegroundBrush, null, moved.BuildGeometry());
                }
            }
        }
    }

    private sealed class Formatted
    {
        public Formatted(TextLine line)
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                line.Draw(dc, new Point(0, 0), InvertAxes.None);
            }

            Rect advance = Rect.Empty, ink = Rect.Empty;
            double? baseline = null;
            Drawings = [.. GlyphRuns(drawing)];
            foreach (var run in Drawings.Select(d => d.GlyphRun))
            {
                baseline ??= run.BaselineOrigin.Y;
                var box = run.ComputeAlignmentBox();
                box.Offset((Vector)run.BaselineOrigin);
                advance.Union(box);
                ink.Union(run.BuildGeometry().Bounds);
            }

            Advance = advance;
            Ink = ink;

            Baseline = baseline ?? line.Baseline;
            Runs = line.GetIndexedGlyphRuns()?.ToList() ?? [];
            Missing = Runs.Any(r => r.GlyphRun.GlyphIndices.Contains((ushort)0));
            Fonts = [.. Runs.Select(r => r.GlyphRun.GlyphTypeface.FamilyNames.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out string? name) ? name : r.GlyphRun.GlyphTypeface.FamilyNames.Values.First()).Distinct()];
        }

        public IReadOnlyList<GlyphRunDrawing> Drawings { get; }

        public Rect Advance { get; }

        public Rect Ink { get; }

        public double Baseline { get; }

        public IReadOnlyList<IndexedGlyphRun> Runs { get; }

        public bool Missing { get; }

        public IReadOnlyList<string> Fonts { get; }

        public LogoMeasure Measure(double size) => new(
            Advance.Width / size, (Ink.Left - Advance.Left) / size, (Ink.Right - Advance.Left) / size, (Ink.Top - Baseline) / size, (Ink.Bottom - Baseline) / size);

        private static IEnumerable<GlyphRunDrawing> GlyphRuns(Drawing drawing) => drawing switch
        {
            GlyphRunDrawing g => [g],
            DrawingGroup { Transform: null or { Value.IsIdentity: true } } group => group.Children.SelectMany(GlyphRuns),
            DrawingGroup => throw new InvalidOperationException("Unexpected transformed text drawing."),
            _ => [],
        };
    }

    private sealed class Source : TextSource
    {
        private readonly string text;
        private readonly string drawn;
        private readonly IReadOnlyList<LogoSegment> segments;
        private readonly double[] scales;
        private readonly Typeface primary;
        private readonly Brush brush;
        private readonly CultureInfo fallbackCulture;
        private readonly bool rightToLeft;
        private double size;

        public Source(string text, Typeface primary, Brush brush)
        {
            this.text = text;
            drawn = text.Replace(TrevorLogoLayout.NarrowSpace, ' ');
            this.primary = primary;
            this.brush = brush;
            segments = TrevorLogoLayout.Segments(text);
            scales = Enumerable.Repeat(1.0, text.Length).ToArray();
            fallbackCulture = TrevorLogoLayout.FallbackCulture(text) is { } name ? CultureInfo.GetCultureInfo(name) : CultureInfo.InvariantCulture;
            rightToLeft = TrevorLogoLayout.IsRightToLeft(text);
        }

        public bool UsesFallback => segments.Any(s => !s.Primary);

        public Formatted Format(double emSize)
        {
            size = emSize;
            var paragraph = new Paragraph(new Run(primary, size, CultureInfo.InvariantCulture, brush), rightToLeft);
            return new Formatted(Formatter.FormatLine(this, 0, 1e6, paragraph, null));
        }

        public void ScaleFallbackRuns(IReadOnlyList<IndexedGlyphRun> runs)
        {
            foreach (var run in runs.Where(r => !IsPrimaryAt(r.TextSourceCharacterIndex)))
            {
                double scale = TrevorLogoLayout.FallbackScale(run.GlyphRun.GlyphTypeface.CapsHeight);
                for (int i = run.TextSourceCharacterIndex; i < run.TextSourceCharacterIndex + run.TextSourceLength && i < scales.Length; i++)
                {
                    scales[i] = scale;
                }
            }
        }

        public override TextRun GetTextRun(int textSourceCharacterIndex)
        {
            int i = textSourceCharacterIndex;
            if (i >= text.Length)
            {
                return new TextEndOfParagraph(1);
            }

            var segment = segments.First(s => i >= s.Start && i < s.Start + s.Length);
            int end = i + 1;
            while (end < segment.Start + segment.Length && scales[end] == scales[i])
            {
                end++;
            }

            var properties = segment.Primary
                ? new Run(primary, size, CultureInfo.InvariantCulture, brush)
                : new Run(Fallback, size * scales[i], fallbackCulture, brush);
            return new TextCharacters(drawn, i, end - i, properties);
        }

        public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int textSourceCharacterIndexLimit) =>
            new(0, new CultureSpecificCharacterBufferRange(CultureInfo.InvariantCulture, new CharacterBufferRange(text, 0, 0)));

        public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int textSourceCharacterIndex) => textSourceCharacterIndex;

        private bool IsPrimaryAt(int index) => segments.First(s => index >= s.Start && index < s.Start + s.Length).Primary;
    }

    private sealed class Run(Typeface typeface, double size, CultureInfo culture, Brush brush) : TextRunProperties
    {
        public override Typeface Typeface => typeface;

        public override double FontRenderingEmSize => size;

        public override double FontHintingEmSize => size;

        public override TextDecorationCollection? TextDecorations => null;

        public override Brush ForegroundBrush => brush;

        public override Brush? BackgroundBrush => null;

        public override CultureInfo CultureInfo => culture;

        public override TextEffectCollection? TextEffects => null;
    }

    private sealed class Paragraph(TextRunProperties defaults, bool rightToLeft) : TextParagraphProperties
    {
        public override FlowDirection FlowDirection => rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        public override TextAlignment TextAlignment => TextAlignment.Left;

        public override double LineHeight => 0;

        public override bool FirstLineInParagraph => true;

        public override TextRunProperties DefaultTextRunProperties => defaults;

        public override TextWrapping TextWrapping => TextWrapping.NoWrap;

        public override TextMarkerProperties? TextMarkerProperties => null;

        public override double Indent => 0;
    }
}
