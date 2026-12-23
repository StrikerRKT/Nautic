using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace Nautic.App.Controls;

internal sealed record PadArtFigure(Geometry Geometry, string Fill, Color? Color, double Opacity);

internal sealed record PadArtLabel(string? Text, Point At, double Size, Color? Color, Geometry? Symbol, double SymbolWidth);

internal sealed record PadArtControl(string Id, string Kind, string Name)
{
    public Geometry? Geometry { get; init; }

    public Color? Fill { get; init; }

    public PadArtLabel? Label { get; init; }

    public bool NotReadable { get; init; }

    public Point Center { get; init; }

    public double BaseRadius { get; init; }

    public double CapRadius { get; init; }

    public Color? Cap { get; init; }

    public bool Gate { get; init; }

    public bool LeftStick { get; init; }

    public double Top { get; init; }

    public double Bottom { get; init; }

    public bool Analog { get; init; }

    public bool LeftTrigger { get; init; }
}

internal sealed record PadArtModel(IReadOnlyList<PadArtFigure> Body, IReadOnlyList<PadArtControl> Controls);

internal static class PadArt
{
    public const double Width = 400;
    public const double Height = 262;

    private static readonly Lazy<Dictionary<string, PadArtModel>?> Models = new(Load);

    public static PadArtModel? Find(string? key) => key is not null && Models.Value?.TryGetValue(key, out var model) == true ? model : null;

    private static Dictionary<string, PadArtModel>? Load()
    {
        Stream? stream;
        try
        {
            stream = Application.GetResourceStream(new Uri("pack://application:,,,/Controllers/pads.json"))?.Stream;
        }
        catch (IOException)
        {
            return null;
        }

        if (stream is null)
        {
            return null;
        }

        using (stream)
        {
            try
            {
                using var doc = JsonDocument.Parse(stream);
                return doc.RootElement.EnumerateObject().ToDictionary(m => m.Name, m => Model(m.Value));
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                return null;
            }
        }
    }

    private static PadArtModel Model(JsonElement m)
    {
        var body = m.GetProperty("body").EnumerateArray().Select(b => new PadArtFigure(
            Parse(b.GetProperty("d").GetString()!),
            b.GetProperty("fill").GetString()!,
            b.TryGetProperty("color", out var c) && c.ValueKind == JsonValueKind.String ? ToColor(c.GetString()!) : null,
            b.TryGetProperty("opacity", out var o) ? o.GetDouble() : 1)).ToArray();
        var controls = new List<PadArtControl>();
        foreach (var c in m.GetProperty("controls").EnumerateArray())
        {
            if (!c.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string kind = c.GetProperty("kind").GetString()!;
            var control = new PadArtControl(id.GetString()!, kind, c.TryGetProperty("n", out var n) ? n.GetString() ?? string.Empty : string.Empty)
            {
                Geometry = c.TryGetProperty("d", out var d) && d.ValueKind == JsonValueKind.String ? Parse(d.GetString()!) : null,
                Fill = c.TryGetProperty("fill", out var f) && f.ValueKind == JsonValueKind.String ? ToColor(f.GetString()!) : null,
                Label = LabelOf(c),
                NotReadable = c.TryGetProperty("nd", out _),
            };
            if (kind == "stick")
            {
                string cap = c.GetProperty("cap").GetString()!;
                control = control with
                {
                    Center = new Point(c.GetProperty("cx").GetDouble(), c.GetProperty("cy").GetDouble()),
                    BaseRadius = c.GetProperty("rb").GetDouble(),
                    CapRadius = c.GetProperty("rc").GetDouble(),
                    Cap = cap == "part" ? null : ToColor(cap),
                    Gate = c.TryGetProperty("gate", out var g) && g.ValueKind == JsonValueKind.Number,
                    LeftStick = c.GetProperty("ax")[0].GetString() == "lx",
                };
            }
            else if (kind == "trigger")
            {
                control = control with
                {
                    Top = c.GetProperty("y0").GetDouble(),
                    Bottom = c.GetProperty("y1").GetDouble(),
                    Analog = c.TryGetProperty("analog", out var a) && a.ValueKind == JsonValueKind.True,
                    LeftTrigger = c.TryGetProperty("ax", out var ax) && ax.ValueKind == JsonValueKind.String ? ax.GetString() == "lt" : control.Geometry!.Bounds.Left < Width / 2,
                };
            }

            controls.Add(control);
        }

        return new PadArtModel(body, controls);
    }

    private static PadArtLabel? LabelOf(JsonElement c)
    {
        if (!c.TryGetProperty("label", out var l))
        {
            return null;
        }

        if (l.ValueKind == JsonValueKind.String)
        {
            return new PadArtLabel(l.GetString(), default, 8, null, null, 0);
        }

        if (l.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        Color? color = l.TryGetProperty("color", out var col) && col.ValueKind == JsonValueKind.String ? ToColor(col.GetString()!) : null;
        return l.TryGetProperty("path", out var p)
            ? new PadArtLabel(null, default, 0, color, Parse(p.GetString()!), l.GetProperty("width").GetDouble())
            : new PadArtLabel(l.GetProperty("text").GetString(), new Point(l.GetProperty("x").GetDouble(), l.GetProperty("y").GetDouble()), l.GetProperty("size").GetDouble(), color, null, 0);
    }

    private static Geometry Parse(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    private static Color ToColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
