using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace ShowAndTell;

enum Tint { Red, Blue, Green, Pink }

/// Raw values match the Mac app's saved captures.
enum MarkerSize { Small = 1, Medium, Large }

/// How markers look: colour and size. Draws them for both the live overlay and the exported image,
/// so the two always match.
record MarkerStyle(Tint Tint = Tint.Red, MarkerSize Size = MarkerSize.Medium)
{
    private static string LastUsedFile => AppPaths.File("style.json");

    /// The style used last, so a new capture starts the way the previous one ended, even after restarting.
    public static MarkerStyle LastUsed
    {
        get
        {
            try
            {
                return File.Exists(LastUsedFile) ? JsonSerializer.Deserialize<MarkerStyle>(File.ReadAllText(LastUsedFile)) ?? new() : new();
            }
            catch (JsonException)
            {
                // A damaged file starts again from the default style.
                return new();
            }
        }
        set => AppPaths.WriteAllText(LastUsedFile, JsonSerializer.Serialize(value));
    }

    [JsonIgnore] public Color Color => ColorOf(Tint);
    [JsonIgnore] public double Factor => FactorOf(Size);
    [JsonIgnore] public double PinRadius => 13 * Factor;

    public static Color ColorOf(Tint tint) => tint switch
    {
        Tint.Red => Color.FromRgb(230, 46, 51),
        Tint.Blue => Color.FromRgb(26, 115, 242),
        Tint.Green => Color.FromRgb(26, 166, 82),
        _ => Color.FromRgb(232, 77, 140),
    };

    public static double FactorOf(MarkerSize size) => size switch
    {
        MarkerSize.Small => 0.8,
        MarkerSize.Large => 1.25,
        _ => 1,
    };

    /// One size step up or down, stopping at the ends.
    public MarkerStyle Resized(int step) =>
        this with { Size = (MarkerSize)Math.Clamp((int)Size + step, (int)MarkerSize.Small, (int)MarkerSize.Large) };

    /// Where a marker's number badge sits: on a pin's point or a box's top-left corner,
    /// nudged inwards so the whole badge stays inside `bounds` and never gets cut off.
    public Point BadgeCenter(Marker marker, Size bounds)
    {
        // Room for the hover lift and the badge's shadow too.
        var inset = PinRadius + 3;
        return new Point(
            Math.Clamp(marker.Rect.X, Math.Min(inset, bounds.Width / 2), Math.Max(bounds.Width - inset, bounds.Width / 2)),
            Math.Clamp(marker.Rect.Y, Math.Min(inset, bounds.Height / 2), Math.Max(bounds.Height - inset, bounds.Height / 2)));
    }

    /// Draws in window points; scale with a transform. Numbers start at `firstNumber`, since a recording numbers its
    /// markers across all its frames.
    public void Paint(DrawingContext dc, IReadOnlyList<Marker> markers, Size bounds, Guid? selected = null, Guid? hovered = null, Rect? draft = null,
                      int firstNumber = 1)
    {
        // Boxes first so pins sit on top of their outlines.
        foreach (var kind in new[] { MarkerKind.Box, MarkerKind.Pin })
        {
            for (var i = 0; i < markers.Count; i++)
            {
                var marker = markers[i];
                if (marker.Kind != kind) continue;
                if (kind == MarkerKind.Box) PaintBox(dc, marker.Rect, marker.Id == selected, marker.Id == hovered);
                PaintBadge(dc, firstNumber + i, BadgeCenter(marker, bounds), marker.Id == selected, marker.Id == hovered);
            }
        }
        if (draft is { } rect) PaintBox(dc, rect, false, false);
    }

    private void PaintBox(DrawingContext dc, Rect rect, bool selected, bool hovered)
    {
        var fill = new SolidColorBrush(Color) { Opacity = hovered ? 0.16 : 0.08 };
        var pen = new Pen(new SolidColorBrush(Color), 3 * Factor + (hovered ? 1 : 0));
        dc.DrawRectangle(fill, pen, rect);
        if (!selected) return;
        // Soft white dots for dragging the corners.
        foreach (var corner in Corners.All)
        {
            PaintShadow(dc, corner.At(rect), 6, 0.35);
            dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color), 1.5), corner.At(rect), 6, 6);
        }
    }

    public void PaintBadge(DrawingContext dc, int number, Point center, bool selected = false, bool hovered = false)
    {
        var radius = PinRadius + (hovered ? 1.5 : 0);
        PaintShadow(dc, center, radius, hovered ? 0.55 : 0.45);
        dc.DrawEllipse(new SolidColorBrush(Color), new Pen(Brushes.White, (selected ? 3 : 2) * Factor), center, radius, radius);
        var text = Text(number.ToString(CultureInfo.InvariantCulture), 13 * Factor, FontWeights.Bold, Brushes.White);
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    /// A soft shadow just below a circle.
    private static void PaintShadow(DrawingContext dc, Point center, double radius, double opacity)
    {
        var reach = radius + 4;
        var brush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromScRgb((float)opacity, 0, 0, 0), (radius - 1) / reach),
                new GradientStop(Color.FromScRgb(0, 0, 0, 0), 1),
            },
        };
        dc.DrawEllipse(brush, null, new Point(center.X, center.Y + 1), reach, reach);
    }

    public static FormattedText Text(string text, double size, FontWeight weight, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush, 1);
}
