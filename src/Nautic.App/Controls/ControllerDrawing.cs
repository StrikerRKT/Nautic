using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Nautic.Core.Input;
using Nautic.Presentation.Localization;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Controls;

public sealed class ControllerDrawing : Border
{
    public static readonly DependencyProperty DeviceProperty = DependencyProperty.Register(
        nameof(Device), typeof(InputDeviceInfo), typeof(ControllerDrawing), new PropertyMetadata(null, (d, _) => ((ControllerDrawing)d).Rebuild()));

    public static readonly DependencyProperty VisualKindProperty = DependencyProperty.Register(
        nameof(VisualKind), typeof(PadVisual), typeof(ControllerDrawing), new PropertyMetadata(PadVisual.Generic, (d, _) => ((ControllerDrawing)d).Rebuild()));

    public static readonly DependencyProperty LiveProperty = DependencyProperty.Register(
        nameof(Live), typeof(PadLive), typeof(ControllerDrawing), new PropertyMetadata(null, (d, _) => ((ControllerDrawing)d).Update()));

    public static readonly DependencyProperty OutlinedProperty = DependencyProperty.Register(
        nameof(Outlined), typeof(IReadOnlyList<InputControlId>), typeof(ControllerDrawing), new PropertyMetadata(null, (d, _) => ((ControllerDrawing)d).Update()));

    private const double LineWidth = 1.3;
    private const double ActiveWidth = 2.5;

    private static readonly DoubleCollection Dashes = [2, 2];

    private readonly List<Part> parts = [];

    public InputDeviceInfo? Device
    {
        get => (InputDeviceInfo?)GetValue(DeviceProperty);
        set => SetValue(DeviceProperty, value);
    }

    public PadVisual VisualKind
    {
        get => (PadVisual)GetValue(VisualKindProperty);
        set => SetValue(VisualKindProperty, value);
    }

    public PadLive? Live
    {
        get => (PadLive?)GetValue(LiveProperty);
        set => SetValue(LiveProperty, value);
    }

    public IReadOnlyList<InputControlId>? Outlined
    {
        get => (IReadOnlyList<InputControlId>?)GetValue(OutlinedProperty);
        set => SetValue(OutlinedProperty, value);
    }

    public ControllerDrawing()
    {
        EventHandler relabel = (_, _) => Rebuild();
        Loaded += (_, _) =>
        {
            if (TrExtension.Source is { } source)
            {
                source.LanguageChanged += relabel;
            }
        };
        Unloaded += (_, _) =>
        {
            if (TrExtension.Source is { } source)
            {
                source.LanguageChanged -= relabel;
            }
        };
    }

    private static string Tr(string key) => TrExtension.Source?.Get(key) ?? key;

    private static string Described(InputControl control) =>
        TrExtension.Source is { } source ? ControlNames.Description(source, control) : control.Label;

    private void Rebuild()
    {
        parts.Clear();
        Child = null;
        if (Device is not { } device)
        {
            return;
        }

        if (PadArt.Find(ControllerVisuals.ArtKey(VisualKind)) is { } art)
        {
            Child = new Viewbox { Stretch = Stretch.Uniform, Child = BuildArt(device, art) };
        }

        AutomationProperties.SetName(this, Tr("Pad_Drawing"));
        Update();
    }

    private Canvas BuildArt(InputDeviceInfo device, PadArtModel art)
    {
        var canvas = new Canvas { Width = PadArt.Width, Height = PadArt.Height, SnapsToDevicePixels = false };

        foreach (var c in art.Controls.Where(c => c.Kind == "trigger" && c.Geometry is not null))
        {
            var part = NewPart(device, c);
            part.Main = AddPath(canvas, c.Geometry!, part);
            part.Fill = new Path { Data = c.Geometry, IsHitTestVisible = false, Clip = part.Clip = new RectangleGeometry(Rect.Empty) };
            part.Fill.SetResourceReference(Shape.FillProperty, "InputActiveBrush");
            canvas.Children.Add(part.Fill);
            if (c.Label?.Text is { } text)
            {
                var b = c.Geometry!.Bounds;
                part.Text = AddText(canvas, text, new Point((b.Left + b.Right) / 2, b.Top + 10), 8, null);
            }
        }

        foreach (var figure in art.Body)
        {
            var path = new Path { Data = figure.Geometry, IsHitTestVisible = false, Opacity = figure.Opacity };
            if (figure.Fill == "accent" && figure.Color is { } color)
            {
                path.Fill = Frozen(color);
            }
            else
            {
                path.SetResourceReference(Shape.FillProperty, figure.Fill switch
                {
                    "body2" => "PadBody2Brush",
                    "dark" => "PadDarkBrush",
                    "line" => "PadLineBrush",
                    _ => "PadBodyBrush",
                });
            }

            if (figure.Fill is "body" or "dark")
            {
                path.SetResourceReference(Shape.StrokeProperty, "PadLineBrush");
                path.StrokeThickness = 1.5;
            }

            canvas.Children.Add(path);
        }

        foreach (var c in art.Controls.Where(c => c.Kind != "trigger"))
        {
            var part = NewPart(device, c);
            if (c.Kind == "stick")
            {
                var well = new Ellipse { Width = c.BaseRadius * 2, Height = c.BaseRadius * 2, IsHitTestVisible = false };
                well.SetResourceReference(Shape.FillProperty, "PadWellBrush");
                well.SetResourceReference(Shape.StrokeProperty, "PadLineBrush");
                well.StrokeThickness = LineWidth;
                Place(canvas, well, c.Center, c.BaseRadius);
                if (c.Gate)
                {
                    var gate = new Path { Data = Octagon(c.Center, c.BaseRadius - 3), StrokeThickness = 1, IsHitTestVisible = false };
                    gate.SetResourceReference(Shape.StrokeProperty, "PadLineBrush");
                    canvas.Children.Add(gate);
                }

                part.Move = new TranslateTransform();
                var cap = new Ellipse { Width = c.CapRadius * 2, Height = c.CapRadius * 2, RenderTransform = part.Move };
                Describe(cap, part);
                Place(canvas, cap, c.Center, c.CapRadius);
                part.Main = cap;
                continue;
            }

            if (c.Geometry is null)
            {
                continue;
            }

            part.Main = AddPath(canvas, c.Geometry, part);
            if (c.Label is { Symbol: { } symbol } label)
            {
                part.Symbol = new Path { Data = symbol, StrokeThickness = label.SymbolWidth, IsHitTestVisible = false };
                canvas.Children.Add(part.Symbol);
            }
            else if (c.Label is { Text: { } text } l)
            {
                part.Text = AddText(canvas, text, l.At, l.Size, l.Color);
            }
        }

        return canvas;
    }

    private void Update()
    {
        var live = Live;
        var outlined = Outlined;
        foreach (var part in parts)
        {
            bool on = part.Index >= 0 && live is not null && live.Pressed.Contains(part.Index);
            bool marked = outlined is not null && outlined.Any(o => o.Value == part.Id);
            UpdateArt(part, live, on, marked);
        }
    }

    private static void UpdateArt(Part part, PadLive? live, bool on, bool marked)
    {
        var c = part.Art!;
        var main = part.Main!;
        if (!part.Readable)
        {
            main.Fill = Brushes.Transparent;
            main.SetResourceReference(Shape.StrokeProperty, "PadLineBrush");
            main.StrokeThickness = 1.2;
            main.StrokeDashArray = Dashes;
            return;
        }

        var positions = live?.Positions ?? PadPositions.Unknown;
        bool moved = false;
        if (part.Move is { } move)
        {
            float x = c.LeftStick ? positions.LeftX : positions.RightX;
            float y = c.LeftStick ? positions.LeftY : positions.RightY;
            double reach = c.BaseRadius - c.CapRadius + 3;
            move.X = float.IsNaN(x) ? 0 : x * reach;
            move.Y = float.IsNaN(y) ? 0 : y * reach;
            moved = Math.Abs(move.X) + Math.Abs(move.Y) > reach * 0.15;
        }

        if (part.Clip is { } clip)
        {
            float pressure = c.LeftTrigger ? positions.LeftTrigger : positions.RightTrigger;
            double fill = on ? 1 : c.Analog && !float.IsNaN(pressure) ? pressure : 0;
            double height = (c.Bottom - c.Top) * fill;
            clip.Rect = fill <= 0 ? Rect.Empty : new Rect(0, c.Bottom - height, PadArt.Width, height + 0.5);
        }

        if (on)
        {
            main.SetResourceReference(Shape.FillProperty, "InputActiveBrush");
        }
        else if (c.Fill is { } own)
        {
            main.Fill = Frozen(own);
        }
        else if (c.Cap is { } cap)
        {
            main.Fill = Frozen(cap);
        }
        else
        {
            main.SetResourceReference(Shape.FillProperty, "PadPartBrush");
        }

        main.SetResourceReference(Shape.StrokeProperty, on ? "InputActiveRingBrush" : marked ? "AccentBrush" : moved ? "InputActiveBrush" : "PadLineBrush");
        main.StrokeThickness = on ? ActiveWidth : marked || moved ? 2.2 : LineWidth;
        main.StrokeDashArray = marked && !on ? Dashes : null;
        if (part.Text is { } text)
        {
            if (on)
            {
                text.SetResourceReference(TextBlock.ForegroundProperty, "OnPrimaryBrush");
            }
            else if (part.TextColor is { } color)
            {
                text.Foreground = Frozen(color);
            }
            else
            {
                text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            }
        }

        if (part.Symbol is { } symbol)
        {
            if (on)
            {
                symbol.SetResourceReference(Shape.StrokeProperty, "OnPrimaryBrush");
            }
            else if (c.Label?.Color is { } color)
            {
                symbol.Stroke = Frozen(color);
            }
            else
            {
                symbol.SetResourceReference(Shape.StrokeProperty, "TextBrush");
            }
        }
    }

    private Part NewPart(InputDeviceInfo device, PadArtControl c)
    {
        int index = device.IndexOf(new InputControlId(c.Id));

        bool readable = index >= 0 || (c.Kind == "stick" && StickAxes(device, c).Any());
        var part = new Part { Index = index, Id = c.Id, Art = c, Kind = c.Kind, Readable = readable && !c.NotReadable };
        parts.Add(part);
        return part;
    }

    private static IEnumerable<InputAxis> StickAxes(InputDeviceInfo device, PadArtControl c) =>
        device.Axes.Where(a => a.Usage is { } u && (c.LeftStick ? u is "x" or "y" : u is "z" or "rz"));

    private Path AddPath(Canvas canvas, Geometry geometry, Part part)
    {
        var path = new Path { Data = geometry };
        Describe(path, part);
        canvas.Children.Add(path);
        return path;
    }

    private void Describe(FrameworkElement element, Part part)
    {
        string name = part.Readable && part.Index >= 0 && Device is { } device
            ? Described(device.Controls[part.Index])
            : part.Readable && Device is { } axesOnly ? string.Join(", ", StickAxes(axesOnly, part.Art!).Select(a => a.Name))
            : string.IsNullOrEmpty(part.Art?.Name) ? Tr("Pad_NotReadable") : part.Art!.Name + ": " + Tr("Pad_NotReadable");
        AutomationProperties.SetName(element, name);
        element.ToolTip = part.Readable ? name : Tr("Pad_NotReadable");
    }

    private TextBlock AddText(Canvas canvas, string text, Point center, double size, Color? color)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, IsHitTestVisible = false };
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(block, center.X - (block.DesiredSize.Width / 2));
        Canvas.SetTop(block, center.Y - (block.DesiredSize.Height / 2));
        canvas.Children.Add(block);
        if (parts.Count > 0)
        {
            parts[^1].TextColor = color;
        }

        return block;
    }

    private static void Place(Canvas canvas, FrameworkElement element, Point center, double radius)
    {
        Canvas.SetLeft(element, center.X - radius);
        Canvas.SetTop(element, center.Y - radius);
        canvas.Children.Add(element);
    }

    private static StreamGeometry Octagon(Point center, double radius)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (int k = 0; k < 8; k++)
            {
                double a = (Math.PI / 8) + (k * Math.PI / 4);
                var p = new Point(center.X + (Math.Cos(a) * radius), center.Y + (Math.Sin(a) * radius));
                if (k == 0)
                {
                    ctx.BeginFigure(p, false, true);
                }
                else
                {
                    ctx.LineTo(p, true, false);
                }
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private sealed class Part
    {
        public int Index { get; init; }

        public string Id { get; init; } = string.Empty;

        public string Kind { get; init; } = string.Empty;

        public bool Readable { get; init; }

        public PadArtControl? Art { get; init; }

        public Shape? Main { get; set; }

        public Path? Fill { get; set; }

        public RectangleGeometry? Clip { get; set; }

        public TranslateTransform? Move { get; set; }

        public TextBlock? Text { get; set; }

        public Color? TextColor { get; set; }

        public Path? Symbol { get; set; }
    }
}
