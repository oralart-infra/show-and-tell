using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace ShowAndTell;

/// The annotated screenshot: the window with markers, and the numbered notes in a card underneath, laid out like the
/// Mac app's. Everything travels in the one image, so it works wherever an image can be pasted.
static class FeedbackImage
{
    public static BitmapSource Render(AnnotationSession session)
    {
        var scale = session.Capture.PixelScale;
        var style = session.Style;
        // The card's badges are always medium, whatever size the markers are.
        var legend = new MarkerStyle(style.Tint);
        double width = session.Capture.Image.PixelWidth, height = session.Capture.Image.PixelHeight;
        double margin = 48 * scale, cardGap = 20 * scale, padding = 16 * scale, rowSpacing = 10 * scale, headerGap = 14 * scale;
        var badge = legend.PinRadius * 2 * scale;
        var noteX = padding + badge + 10 * scale;

        FormattedText Wrapped(string text, double size, FontWeight weight, byte grey, double maxWidth)
        {
            var formatted = MarkerStyle.Text(text, size * scale, weight, new SolidColorBrush(Color.FromRgb(grey, grey, grey)));
            formatted.MaxTextWidth = Math.Max(maxWidth, 1);
            return formatted;
        }

        var header = Wrapped($"{style.Tint} numbered pins and boxes are feedback markers, not part of the app.",
                             13, FontWeights.Medium, 102, width - padding * 2);
        var notes = session.Markers.Select(marker => marker.Note.Trim())
            .Select(note => Wrapped(note.Length == 0 ? "(no note)" : note, 15, FontWeights.Normal, 26, width - noteX - padding)).ToList();
        // The badge lines up with each note's first line.
        var line = MarkerStyle.Text("X", 15 * scale, FontWeights.Normal, Brushes.Black).Height;
        var rows = notes.Select(note => Math.Max(note.Height, badge)).ToList();
        var cardHeight = Math.Ceiling(padding * 2 + header.Height + headerGap + rows.Sum() + rowSpacing * Math.Max(rows.Count - 1, 0));

        var window = new Rect(margin, margin, width, height);
        var card = new Rect(margin, window.Bottom + cardGap, width, cardHeight);
        var bottom = notes.Count > 0 ? card.Bottom : window.Bottom;

        var layers = new List<Visual> { Shadowed(36 * scale, 12 * scale, 0.4, dc => dc.DrawImage(session.Capture.Image, window)) };
        if (notes.Count > 0)
            layers.Add(Shadowed(16 * scale, 4 * scale, 0.25, dc => dc.DrawRoundedRectangle(Brushes.White, null, card, 12 * scale, 12 * scale)));

        var annotations = new DrawingVisual();
        using (var dc = annotations.RenderOpen())
        {
            dc.PushClip(new RectangleGeometry(window));
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, window.X, window.Y));
            style.Paint(dc, session.Markers, session.Bounds);
            dc.Pop();
            dc.Pop();

            if (notes.Count > 0)
            {
                dc.DrawText(header, new Point(card.X + padding, card.Y + padding));
                var y = card.Y + padding + header.Height + headerGap;
                for (var i = 0; i < notes.Count; i++)
                {
                    dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, card.X + padding + badge / 2, y + Math.Max(line, badge) / 2));
                    legend.PaintBadge(dc, i + 1, new Point(0, 0));
                    dc.Pop();
                    dc.DrawText(notes[i], new Point(card.X + noteX, y + Math.Max(0, (badge - line) / 2)));
                    y += rows[i] + rowSpacing;
                }
            }
        }
        layers.Add(annotations);
        return Images.Render((int)Math.Ceiling(width + margin * 2), (int)Math.Ceiling(bottom + margin), [.. layers]);
    }

    private static DrawingVisual Shadowed(double blur, double offset, double opacity, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual
        {
            Effect = new DropShadowEffect { BlurRadius = blur, ShadowDepth = offset, Direction = 270, Opacity = opacity, Color = Colors.Black },
        };
        using var dc = visual.RenderOpen();
        draw(dc);
        return visual;
    }
}
