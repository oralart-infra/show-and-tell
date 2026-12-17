using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Path = System.Windows.Shapes.Path;

namespace ShowAndTell;

/// A note in a speech-bubble shape whose tail points at its marker. Enter adds a line.
/// There's room for the tail on every side, so the size doesn't depend on which side it's on.
class NoteBubble : Grid
{
    private const double TailLength = 7, Radius = 12, HalfBase = 7;

    private readonly Path shape = new() { Fill = Theme.Surface, Stroke = Theme.Border, StrokeThickness = 1 };
    private readonly TextBox text;
    private Dock edge;
    private double tailOffset;

    public NoteBubble(string note, Action<string> changed)
    {
        Width = 280 + TailLength * 2;
        shape.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 6, Direction = 270, Opacity = 0.4 };
        var placeholder = new TextBlock
        {
            Text = "Add a note", Foreground = Theme.Secondary, FontSize = 14, IsHitTestVisible = false,
            Margin = new Thickness(TailLength + 14, TailLength + 10, 0, 0), Visibility = note.Length == 0 ? Visibility.Visible : Visibility.Hidden,
        };
        text = new TextBox
        {
            Text = note, FontSize = 14, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLines = 7,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Foreground = Theme.Text, CaretBrush = Theme.Text, Margin = new Thickness(TailLength + 10, TailLength + 10, TailLength + 8, TailLength + 10),
        };
        text.SpellCheck.IsEnabled = true;
        text.TextChanged += (_, _) =>
        {
            placeholder.Visibility = text.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            // Enter adds "\r\n"; notes keep the Mac app's "\n", so capture.json reads the same on both.
            changed(text.Text.Replace("\r\n", "\n"));
        };
        // On a canvas, so the outline doesn't count towards the bubble's size: a tail on the bottom edge reaches a
        // little below it, which made the bubble taller, so the tail was redrawn lower, and so on.
        var outline = new Canvas();
        outline.Children.Add(shape);
        Children.Add(outline);
        Children.Add(placeholder);
        Children.Add(text);
        SizeChanged += (_, _) => Draw();
    }

    public bool IsTyping => text.IsKeyboardFocused;
    public bool HasSelectedText => text.SelectionLength > 0;

    public void StartTyping()
    {
        text.Focus();
        text.CaretIndex = text.Text.Length;
    }

    /// `edge` is the side the tail comes out of; `offset` is where along it, from its top or left.
    public void PointTail(Dock edge, double offset)
    {
        this.edge = edge;
        tailOffset = offset;
        Draw();
    }

    private void Draw()
    {
        if (ActualHeight == 0) return;
        var body = new Rect(TailLength, TailLength, ActualWidth - TailLength * 2, ActualHeight - TailLength * 2);
        // Keep the tail off the rounded corners; overlap the body by a point so there's no seam.
        var (start, end) = edge is Dock.Left or Dock.Right ? (body.Top, body.Bottom) : (body.Left, body.Right);
        var along = Math.Min(Math.Max(tailOffset, start + Radius + HalfBase), Math.Max(end - Radius - HalfBase, (start + end) / 2));
        Point[] tail = edge switch
        {
            Dock.Left => [new(body.Left + 1, along - HalfBase), new(0, along), new(body.Left + 1, along + HalfBase)],
            Dock.Right => [new(body.Right - 1, along - HalfBase), new(ActualWidth, along), new(body.Right - 1, along + HalfBase)],
            Dock.Top => [new(along - HalfBase, body.Top + 1), new(along, 0), new(along + HalfBase, body.Top + 1)],
            _ => [new(along - HalfBase, body.Bottom - 1), new(along, ActualHeight), new(along + HalfBase, body.Bottom - 1)],
        };
        var triangle = new PathGeometry([new PathFigure(tail[0], [new PolyLineSegment(tail[1..], true)], closed: true)]);
        shape.Data = Geometry.Combine(new RectangleGeometry(body, Radius, Radius), triangle, GeometryCombineMode.Union, null);
    }
}
