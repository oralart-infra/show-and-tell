using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace ShowAndTell;

/// The annotated screenshot: the window (or a recording's kept frames, in a grid) with markers, and the numbered notes
/// in a card underneath, laid out like the Mac app's. Everything travels in the one image, so it works wherever an
/// image can be pasted.
static class FeedbackImage
{
    public static BitmapSource Render(AnnotationSession session)
    {
        var frames = session.FramesToSend;
        var style = session.Style;
        // The card's badges are always medium, whatever size the markers are.
        var legend = new MarkerStyle(style.Tint);
        // Several frames are drawn at one pixel per point: the image is already large, and gets scaled down to be read.
        var scale = frames.Count > 1 ? 1 : session.Capture.PixelScale;
        var crop = session.Crop;
        var sourceScale = session.Source.PixelScale;
        double tileWidth = Math.Round(crop.Width * scale), tileHeight = Math.Round(crop.Height * scale);
        double margin = 48 * scale, gap = 28 * scale, cardGap = 20 * scale, padding = 16 * scale, rowSpacing = 10 * scale, headerGap = 14 * scale;
        var badge = legend.PinRadius * 2 * scale;

        // As square as possible, so the frames stay large when the image is scaled to fit.
        var columns = Enumerable.Range(1, frames.Count).MinBy(count => Squareness(count, frames.Count, tileWidth, tileHeight));
        var rows = (frames.Count + columns - 1) / columns;

        var dark = Theme.IsDark;
        var labels = frames.Count <= 1 ? [] : frames.Select((frame, index) =>
        {
            var seconds = frame.Time is { } time ? session.Recording!.Seconds(time) : 0;
            var grey = (byte)(dark ? 235 : 38);
            return MarkerStyle.Text($"Frame {index + 1} · {seconds.ToString("F2", CultureInfo.InvariantCulture)}s", 14 * scale, FontWeights.SemiBold,
                                    new SolidColorBrush(Color.FromRgb(grey, grey, grey)));
        }).ToList();
        var labelInset = new Size(8 * scale, 3 * scale);
        var pillHeight = labels.Count == 0 ? 0 : labels[0].Height + labelInset.Height * 2;
        var labelHeight = labels.Count == 0 ? 0 : pillHeight + 8 * scale;
        var gridWidth = columns * tileWidth + (columns - 1) * gap;
        var gridHeight = rows * (labelHeight + tileHeight) + (rows - 1) * gap;
        var noteX = padding + badge + 10 * scale;

        FormattedText Wrapped(string text, double size, FontWeight weight, byte grey, double maxWidth)
        {
            var formatted = MarkerStyle.Text(text, size * scale, weight, new SolidColorBrush(Color.FromRgb(grey, grey, grey)));
            formatted.MaxTextWidth = Math.Max(maxWidth, 1);
            return formatted;
        }

        var explanation = $"{style.Tint} numbered pins and boxes are feedback markers, not part of the app.";
        if (frames.Count > 1) explanation = $"Frames 1–{frames.Count} are stills from one screen recording, in time order. " + explanation;
        if (session.Recording is { } recording && frames.Any(frame => frame.Time is { } time && recording.ClicksAt(time).Count > 0))
            explanation += " White rings show mouse clicks: filled while the button is held down, hollow where it was let go, dashed for a right click.";
        var header = Wrapped(explanation, 13, FontWeights.Medium, 102, gridWidth - padding * 2);
        var notes = frames.SelectMany(frame => frame.Markers).Select(marker => marker.Note.Trim())
            .Select(note => Wrapped(note.Length == 0 ? "(no note)" : note, 15, FontWeights.Normal, 26, gridWidth - noteX - padding)).ToList();
        // The badge lines up with each note's first line.
        var line = MarkerStyle.Text("X", 15 * scale, FontWeights.Normal, Brushes.Black).Height;
        var noteRows = notes.Select(note => Math.Max(note.Height, badge)).ToList();
        var cardHeight = Math.Ceiling(padding * 2 + header.Height + headerGap + noteRows.Sum() + rowSpacing * Math.Max(noteRows.Count - 1, 0));

        // Where each frame goes.
        var tiles = frames.Select((_, index) => new Rect(
            margin + index % columns * (tileWidth + gap),
            margin + index / columns * (labelHeight + tileHeight + gap) + labelHeight,
            tileWidth, tileHeight)).ToList();
        var card = new Rect(margin, margin + gridHeight + cardGap, gridWidth, cardHeight);
        var bottom = notes.Count > 0 ? card.Bottom : margin + gridHeight;
        var cropPixels = new Int32Rect((int)Math.Round(crop.X * sourceScale), (int)Math.Round(crop.Y * sourceScale), 0, 0);

        var layers = new List<Visual>
        {
            Shadowed(36 * scale, 12 * scale, 0.4, dc =>
            {
                foreach (var (frame, tile) in frames.Zip(tiles))
                {
                    var pixels = cropPixels with
                    {
                        Width = Math.Min((int)Math.Round(crop.Width * sourceScale), frame.Image.PixelWidth - cropPixels.X),
                        Height = Math.Min((int)Math.Round(crop.Height * sourceScale), frame.Image.PixelHeight - cropPixels.Y),
                    };
                    dc.DrawImage(session.Recording == null ? frame.Image : new CroppedBitmap(frame.Image, pixels), tile);
                }
            }),
        };
        if (labels.Count > 0)
        {
            layers.Add(Shadowed(8 * scale, 2 * scale, 0.25, dc =>
            {
                foreach (var (label, tile) in labels.Zip(tiles))
                {
                    var pill = new Rect(tile.X, tile.Y - labelHeight, label.Width + labelInset.Width * 2, pillHeight);
                    dc.DrawRoundedRectangle(new SolidColorBrush(dark ? Color.FromRgb(46, 46, 46) : Colors.White), null, pill, pillHeight / 2, pillHeight / 2);
                }
            }));
        }
        if (notes.Count > 0)
            layers.Add(Shadowed(16 * scale, 4 * scale, 0.25, dc => dc.DrawRoundedRectangle(Brushes.White, null, card, 12 * scale, 12 * scale)));

        var annotations = new DrawingVisual();
        using (var dc = annotations.RenderOpen())
        {
            foreach (var (label, tile) in labels.Zip(tiles))
                dc.DrawText(label, new Point(tile.X + labelInset.Width, tile.Y - labelHeight + labelInset.Height));

            var number = 1;
            foreach (var (frame, tile) in frames.Zip(tiles))
            {
                dc.PushClip(new RectangleGeometry(tile));
                if (session.Recording is { } shown && frame.Time is { } time)
                {
                    // Clicks are in display points; the tile shows the crop.
                    dc.PushTransform(new TranslateTransform(tile.X - crop.X * scale, tile.Y - crop.Y * scale));
                    shown.PaintClicks(dc, time, scale);
                    dc.Pop();
                }
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, tile.X, tile.Y));
                style.Paint(dc, frame.Markers, session.Bounds, firstNumber: number);
                dc.Pop();
                dc.Pop();
                number += frame.Markers.Count;
            }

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
                    y += noteRows[i] + rowSpacing;
                }
            }
        }
        layers.Add(annotations);
        return Images.Render((int)Math.Ceiling(gridWidth + margin * 2), (int)Math.Ceiling(bottom + margin), [.. layers]);
    }

    /// How far a grid of `count` tiles is from square; 0 is square.
    private static double Squareness(int columns, int count, double tileWidth, double tileHeight)
    {
        var rows = (count + columns - 1) / columns;
        return Math.Abs(Math.Log(columns * tileWidth / (rows * tileHeight)));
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
