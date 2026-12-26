using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace BijouHub.Mac.Controls;

/// <summary>
/// One consistent set of line icons (16×16 grid, round caps), drawn in the surrounding text
/// color so an icon in a button follows the button's state and the theme. Kind picks the icon;
/// Filled fills the shape instead (play, starred).
/// </summary>
public class LineIcon : Control
{
    private static readonly Dictionary<string, Geometry> Shapes = new()
    {
        ["add"] = Parse("M8 3v10M3 8h10"),
        ["edit"] = Parse("M10.6 2.6l2.8 2.8L5.9 12.9H3.1v-2.8zM9.2 4l2.8 2.8"),
        ["delete"] = Parse("M2.8 4.4h10.4M6.3 4.4V2.8h3.4v1.6M4.4 4.4l.7 9h5.8l.7-9M7 7v4M9 7v4"),
        ["refresh"] = Parse("M13 8a5 5 0 1 1-1.4-3.5M13 2.6v2.9h-2.9"),
        ["play"] = Parse("M5 3.2l8 4.8-8 4.8z"),
        ["pause"] = Parse("M5.5 3.5v9M10.5 3.5v9"),
        ["stop"] = Parse("M4 4h8v8H4z"),
        ["history"] = Parse("M2.6 8a5.4 5.4 0 1 0 1.6-3.8M2.6 2.6v2.9h2.9M8 5.2V8l2 1.4"),
        ["folder"] = Parse("M2 4.6h4.2l1.4 1.4H14v7.4H2z"),
        ["power"] = Parse("M8 2.2v5.6M4.7 4.4a5 5 0 1 0 6.6 0"),
        ["more"] = Parse("M3.5 8h.01M8 8h.01M12.5 8h.01"),
        ["home"] = Parse("M2.5 7.5L8 3l5.5 4.5M4 6.5V13h3V9.5h2V13h3V6.5"),
        ["tasks"] = Parse("M3 3h10v10H3zM5.4 8.2l1.8 1.8 3.6-3.8"),
        ["sun"] = Parse("M8 5.5a2.5 2.5 0 1 1 0 5a2.5 2.5 0 1 1 0-5zM8 1.5v1.5M8 13v1.5M1.5 8H3M13 8h1.5M3.4 3.4l1 1M11.6 11.6l1 1M3.4 12.6l1-1M11.6 4.4l1-1"),
        ["list"] = Parse("M5.5 4.5h8M5.5 8h8M5.5 11.5h8M2.5 4.5h.5M2.5 8h.5M2.5 11.5h.5"),
        ["all"] = Parse("M3 3.5h10M3 6.5h10M3 9.5h10M3 12.5h6"),
        ["expand"] = Parse("M9.5 2.5h4v4M13.5 2.5L9 7M6.5 13.5h-4v-4M2.5 13.5L7 9"),
        ["music"] = Parse("M6 12V4l7-1.5V10.5M6 12a1.8 1.8 0 1 1-3.6 0a1.8 1.8 0 0 1 3.6 0zM13 10.5a1.8 1.8 0 1 1-3.6 0a1.8 1.8 0 0 1 3.6 0z"),
        ["calendar"] = Parse("M3 4.5h10v8.5H3zM3 7.5h10M5.5 3v3M10.5 3v3"),
        ["week"] = Parse("M2.5 4h11v8.5h-11zM6.2 4v8.5M9.8 4v8.5"),
        ["pin"] = Parse("M5.5 2.5h5M7 2.5v3.6L4.6 9h6.8L9 6.1V2.5M8 9v4.8"),
        ["gear"] = Parse("M8 5.9a2.1 2.1 0 1 1 0 4.2a2.1 2.1 0 1 1 0-4.2zM8 3.4a4.6 4.6 0 1 1 0 9.2a4.6 4.6 0 1 1 0-9.2zM8 1.6v1.8M8 12.6v1.8M1.6 8h1.8M12.6 8h1.8M3.5 3.5l1.2 1.2M11.3 11.3l1.2 1.2M3.5 12.5l1.2-1.2M11.3 4.7l1.2-1.2"),
        ["palette"] = Parse("M8 2.2a5.8 5.8 0 1 0 0 11.6c1.2 0 1.4-1 .9-1.8-.5-.9.1-1.8 1.1-1.8h1.8a2 2 0 0 0 2-2A6 6 0 0 0 8 2.2zM5 7.3h.1M7.2 4.9h.1M10.2 5.4h.1"),
        ["screen"] = Parse("M2.4 3.4h11.2v7.4H2.4zM6 13.4h4M8 10.8v2.6"),
        ["widgets"] = Parse("M2.8 3h10.4v10H2.8zM5.4 6h5.2M5.4 8.4h5.2M5.4 10.8h2.8"),
        ["deck"] = Parse("M3 3h4v4H3zM9 3h4v4H9zM3 9h4v4H3zM9 9h4v4H9z"),
        ["note"] = Parse("M3 2.6h10v7.6l-3.2 3.2H3zM9.8 13.4v-3.2H13"),
        ["popout"] = Parse("M9.2 2.6h4.2v4.2M13.4 2.6L8 8M11.2 9.6v3.8H2.6V4.8h3.8"),
        ["dock"] = Parse("M2.6 13.4L7 9M3.4 9H7v3.6M13.4 2.6L9 7M12.6 7H9V3.4"),
        ["clock"] = Parse("M8 2.5a5.5 5.5 0 1 1 0 11a5.5 5.5 0 1 1 0-11zM8 5.2V8l2.1 1.3"),
        ["cloud"] = Parse("M4.6 12.4h7.3a2.9 2.9 0 0 0 .3-5.8A4.4 4.4 0 0 0 3.7 7.9a2.3 2.3 0 0 0 .9 4.5z"),
        ["sync"] = Parse("M3 7a5 5 0 0 1 9-2.2M13 9a5 5 0 0 1-9 2.2M12.4 2.4v2.6H9.8M3.6 13.6V11h2.6"),
        ["warning"] = Parse("M8 2.2l6.4 11.2H1.6zM8 6.4v3.2M8 11.6v.1"),
        ["check"] = Parse("M3.2 8.4l3 3 6.6-6.8"),
        ["close"] = Parse("M4.2 4.2l7.6 7.6M11.8 4.2l-7.6 7.6"),
        ["star"] = Parse("M8 2.2l1.8 3.7 4 .6-2.9 2.8.7 4L8 11.4l-3.6 1.9.7-4L2.2 6.5l4-.6z"),
        ["grip"] = Parse("M6 4h.1M10 4h.1M6 8h.1M10 8h.1M6 12h.1M10 12h.1"),
        ["link"] = Parse("M6.8 9.2a2.6 2.6 0 0 0 3.7 0l2-2a2.6 2.6 0 0 0-3.7-3.7l-.8.8M9.2 6.8a2.6 2.6 0 0 0-3.7 0l-2 2a2.6 2.6 0 0 0 3.7 3.7l.8-.8"),
        ["app"] = Parse("M3 3h10v10H3zM3 6h10"),
        ["chevron"] = Parse("M6 3.5L10.5 8 6 12.5"),
        ["download"] = Parse("M8 2.5v8M4.8 7.6L8 10.8l3.2-3.2M3 13.4h10"),
        ["google"] = Parse("M4.6 12.4h7.3a2.9 2.9 0 0 0 .3-5.8A4.4 4.4 0 0 0 3.7 7.9a2.3 2.3 0 0 0 .9 4.5z"),
    };

    // The surrounding text color by default (inherited), or set it directly.
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<LineIcon>();

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public static readonly StyledProperty<string> KindProperty =
        AvaloniaProperty.Register<LineIcon, string>(nameof(Kind), "add");

    public static readonly StyledProperty<bool> FilledProperty =
        AvaloniaProperty.Register<LineIcon, bool>(nameof(Filled));

    public static readonly StyledProperty<double> StrokeWidthProperty =
        AvaloniaProperty.Register<LineIcon, double>(nameof(StrokeWidth), 1.5);

    static LineIcon()
    {
        AffectsRender<LineIcon>(KindProperty, FilledProperty, StrokeWidthProperty, ForegroundProperty);
        WidthProperty.OverrideDefaultValue<LineIcon>(16);
        HeightProperty.OverrideDefaultValue<LineIcon>(16);
    }

    public string Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public bool Filled
    {
        get => GetValue(FilledProperty);
        set => SetValue(FilledProperty, value);
    }

    public double StrokeWidth
    {
        get => GetValue(StrokeWidthProperty);
        set => SetValue(StrokeWidthProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (!Shapes.TryGetValue(Kind ?? "", out var shape)) return;

        var brush = Foreground ?? Brushes.White;
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 16.0;
        var offset = new Point((Bounds.Width - 16 * scale) / 2, (Bounds.Height - 16 * scale) / 2);

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset.X, offset.Y)))
        {
            // StrokeWidth is in screen pixels; the drawing is scaled, so divide it back out.
            var pen = new Pen(brush, StrokeWidth / Math.Max(scale, 0.01), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            context.DrawGeometry(Filled ? brush : null, pen, shape);
        }
    }

    private static Geometry Parse(string data) => StreamGeometry.Parse(data);
}
