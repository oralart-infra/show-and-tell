using System.Windows;

namespace ShowAndTell;

enum MarkerKind { Pin, Box }

/// One numbered piece of feedback, in window points (top-left origin). A pin's point is a zero-size rect.
record Marker(MarkerKind Kind, Rect Rect, string Note = "")
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// Moved by `delta`, with the whole marker kept inside `bounds`.
    public Marker MovedBy(Vector delta, Size bounds) => this with
    {
        Rect = new Rect(
            Math.Clamp(Rect.X + delta.X, 0, Math.Max(bounds.Width - Rect.Width, 0)),
            Math.Clamp(Rect.Y + delta.Y, 0, Math.Max(bounds.Height - Rect.Height, 0)),
            Rect.Width, Rect.Height),
    };
}

/// The box corners that can be dragged to resize. The top-left holds the number badge, which moves the box.
enum Corner { TopRight, BottomLeft, BottomRight }

static class Corners
{
    public static readonly Corner[] All = Enum.GetValues<Corner>();

    public static Point At(this Corner corner, Rect rect) => corner switch
    {
        Corner.TopRight => rect.TopRight,
        Corner.BottomLeft => rect.BottomLeft,
        _ => rect.BottomRight,
    };

    /// The corner that stays put while this one is dragged.
    public static Point Anchor(this Corner corner, Rect rect) => corner switch
    {
        Corner.TopRight => rect.BottomLeft,
        Corner.BottomLeft => rect.TopRight,
        _ => rect.TopLeft,
    };

    public static Point ClampedTo(this Point point, Size bounds) =>
        new(Math.Clamp(point.X, 0, bounds.Width), Math.Clamp(point.Y, 0, bounds.Height));
}
