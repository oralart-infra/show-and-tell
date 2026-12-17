using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace ShowAndTell;

/// Under a recording: its frames along a strip to drag through, the kept frames marked on it, and Add Frame and Crop.
class RecordingTimeline : Border
{
    public const double TotalHeight = StripHeight + 8 * 2 + 2;
    private const double StripHeight = 44;

    private readonly Strip strip;
    private readonly TextBlock time = new()
    {
        FontSize = 13, Foreground = Theme.Secondary, MinWidth = 52, TextAlignment = TextAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0),
    };
    private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal };

    /// `changed` redraws the overlay after the timeline moved to another frame or toggled cropping.
    public RecordingTimeline(Action changed, Action toggleCrop)
    {
        Height = TotalHeight;
        CornerRadius = new CornerRadius(22);
        Padding = new Thickness(8);
        Background = Theme.Surface;
        BorderBrush = Theme.Border;
        BorderThickness = new Thickness(1);
        Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.35 };
        Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
        strip = new Strip(changed);
        this.toggleCrop = toggleCrop;
        this.changed = changed;
        var row = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        DockPanel.SetDock(time, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(time);
        row.Children.Add(strip);
        Child = row;
    }

    private readonly Action changed, toggleCrop;

    public void Show(AnnotationSession session, bool isCropping)
    {
        var recording = session.Recording!;
        strip.Show(session);
        time.Text = recording.Seconds(recording.Times[session.Position]).ToString("F2", CultureInfo.InvariantCulture) + "s";
        buttons.Children.Clear();

        var kept = session.FrameIndex != null;
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        if (kept)
        {
            var check = Theme.Icon("\uE73E", 13);
            check.Foreground = new SolidColorBrush(session.Style.Color);
            check.Margin = new Thickness(0, 0, 8, 0);
            label.Children.Add(check);
            label.Children.Add(Text("Added"));
        }
        else
        {
            label.Children.Add(Glyph("\uE710"));
            label.Children.Add(Text("Add Frame"));
            label.Children.Add(new Border
            {
                Child = new TextBlock { Text = "Space", FontSize = 11, Foreground = Theme.Secondary },
                BorderBrush = Theme.Secondary, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8,
            });
        }
        var canKeep = session.CanAnnotate && !isCropping;
        var add = new SoftButton(new Border { Child = label, MinWidth = 104 }, () =>
        {
            session.ToggleKeep();
            changed();
        }, kept ? "Remove this frame and its markers (Space)" : $"Add this frame to the image you send, up to {AnnotationSession.MaxFrames} (Space)", resting: 0.07)
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0),
            Opacity = canKeep ? 1 : 0.4, IsHitTestVisible = canKeep,
        };
        buttons.Children.Add(add);

        var crop = new StackPanel { Orientation = Orientation.Horizontal };
        crop.Children.Add(Glyph("\uE7A8", isCropping ? Brushes.White : null));
        crop.Children.Add(Text(isCropping ? "Done" : "Crop", isCropping ? Brushes.White : null));
        buttons.Children.Add(new SoftButton(crop, () =>
        {
            session.SelectedId = null;
            toggleCrop();
        }, isCropping ? "Keep this part of the screen (Enter)" : "Choose the part of the screen to keep",
            tint: isCropping ? session.Style.Color : null, resting: 0.07)
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(14, 0, 14, 0),
        });
    }

    private static TextBlock Text(string text, Brush? brush = null) =>
        new() { Text = text, FontSize = 14, Foreground = brush ?? Theme.Text, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Glyph(string glyph, Brush? brush = null)
    {
        var icon = Theme.Icon(glyph, 13);
        icon.Foreground = brush ?? Theme.Text;
        icon.Margin = new Thickness(0, 0, 8, 0);
        return icon;
    }

    /// The frames along the recording, the frame on screen, and the kept frames, numbered. Dragging moves through the
    /// recording and snaps onto kept frames.
    private class Strip(Action changed) : FrameworkElement
    {
        /// How close, in points, the pointer has to be to a kept frame to pick it.
        private const double SnapDistance = 12;

        private AnnotationSession session = null!;
        private int? hovered, snapped;

        private Recording Recording => session.Recording!;

        public void Show(AnnotationSession session)
        {
            this.session = session;
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size available) => new(0, StripHeight);

        protected override void OnRender(DrawingContext dc)
        {
            var width = ActualWidth;
            var area = new Rect(0, 0, width, StripHeight);
            dc.DrawRectangle(Brushes.Transparent, null, area);
            dc.PushClip(new RectangleGeometry(area, 8, 8));
            dc.DrawRectangle(Theme.Overlay(0.08), null, area);
            var thumbnails = session.Thumbnails;
            for (var i = 0; i < thumbnails.Count; i++)
            {
                // Filling each slot, cut to fit.
                var slot = new Rect(width * i / thumbnails.Count, 0, width / thumbnails.Count, StripHeight);
                var image = thumbnails[i];
                var scale = Math.Max(slot.Width / image.PixelWidth, slot.Height / image.PixelHeight);
                var size = new Size(image.PixelWidth * scale, image.PixelHeight * scale);
                dc.PushClip(new RectangleGeometry(slot));
                dc.DrawImage(image, new Rect(slot.X + (slot.Width - size.Width) / 2, slot.Y + (slot.Height - size.Height) / 2, size.Width, size.Height));
                dc.Pop();
            }
            dc.Pop();

            // The frame on screen. On a kept frame it starts below that frame's number rather than across it.
            var top = session.FrameIndex == null ? -3 : 2 + 20 * 1.2;
            var x = Position(Recording.Seconds(Recording.Times[session.Position]));
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), null, new Rect(x - 2.5, top - 1, 5, StripHeight + 5 - top), 2.5, 2.5);
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(x - 1.5, top, 3, StripHeight + 3 - top), 1.5, 1.5);

            // Kept frames: a line in the marker colour with the frame's number. The one under the pointer, or on
            // screen, stands out.
            var color = new SolidColorBrush(session.Style.Color);
            for (var i = 0; i < session.Frames.Count; i++)
            {
                var kept = KeptPosition(i);
                var highlighted = i == hovered || i == snapped || i == session.FrameIndex;
                var line = highlighted ? 3 : 2;
                dc.DrawRectangle(color, null, new Rect(kept - line / 2.0, 0, line, StripHeight));
                var radius = highlighted ? 12 : 10;
                var center = new Point(kept, 12);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)), null, new Point(center.X, center.Y + 1), radius + 1, radius + 1);
                dc.DrawEllipse(color, i == session.FrameIndex ? new Pen(Brushes.White, 2) : null, center, radius, radius);
                var number = MarkerStyle.Text((i + 1).ToString(CultureInfo.InvariantCulture), highlighted ? 13 : 11, FontWeights.Bold, Brushes.White);
                dc.DrawText(number, new Point(center.X - number.Width / 2, center.Y - number.Height / 2));
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            CaptureMouse();
            Scrub(e.GetPosition(this).X);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var x = e.GetPosition(this).X;
            if (IsMouseCaptured)
            {
                Scrub(x);
                return;
            }
            var near = KeptFrame(x);
            Cursor = near != null ? Cursors.Hand : Cursors.Arrow;
            if (near == hovered) return;
            hovered = near;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!IsMouseCaptured) return;
            Scrub(e.GetPosition(this).X);
            snapped = null;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            if (hovered == null) return;
            hovered = null;
            InvalidateVisual();
        }

        /// Moves along the timeline, snapping onto a kept frame when the pointer is close to one.
        private void Scrub(double x)
        {
            if (KeptFrame(x) is { } index)
            {
                snapped = index;
                session.ShowKeptFrame(index);
            }
            else
            {
                snapped = null;
                session.Scrub(ActualWidth > 0 ? Math.Clamp(x / ActualWidth, 0, 1) : 0);
            }
            changed();
        }

        /// The closest kept frame within snapping distance of `x`.
        private int? KeptFrame(double x) => Enumerable.Range(0, session.Frames.Count)
            .Select(index => (index, distance: Math.Abs(KeptPosition(index) - x)))
            .Where(near => near.distance <= SnapDistance)
            .OrderBy(near => near.distance)
            .Select(near => (int?)near.index)
            .FirstOrDefault();

        private double KeptPosition(int index) => Position(session.Frames[index].Time is { } time ? Recording.Seconds(time) : 0);

        private double Position(double seconds) => Recording.Duration > 0 ? ActualWidth * seconds / Recording.Duration : 0;
    }
}
