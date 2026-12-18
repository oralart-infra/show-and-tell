using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace ShowAndTell;

/// What the overlay's buttons and keys ask for.
interface IOverlayActions
{
    void Send(SendTarget target);
    void Copy();
    /// Closes, keeping the capture in Recent if it has markers.
    void Finish();
    void Discard();
    /// +1 is an older capture in Recent, −1 newer.
    void Navigate(int step);
    /// Captures the screen with the overlay on it and opens that, to mark up Show & Tell itself.
    void CaptureOverlay();
}

/// A capture's place in Recent, for the toolbar: `Index` is null for a new capture that hasn't been saved.
record HistoryPosition(int? Index, int Count, bool HasDraft)
{
    public bool HasOlder => (Index ?? -1) + 1 < Count;
    public bool HasNewer => Index is { } index && (index > 0 || HasDraft);
}

/// Covers the screen: the blurred desktop, the frozen window with markers on top, a note bubble beside the
/// selected marker, and the toolbar at the bottom. A recording also gets a timeline to pick frames from.
class OverlayWindow : Window
{
    public const double ToolbarHeight = 54;
    private const double ScreenMargin = 32, ToolbarGap = 16;

    private readonly IOverlayActions actions;
    private readonly ScreenArea screen;
    private readonly Canvas root = new();
    private readonly Image image = new();
    /// Casts the screenshot's shadow from behind it, since an effect on the image itself could soften it. Rounded
    /// and inset like a Windows 11 window, so it doesn't show through a capture's see-through corners.
    private readonly Rectangle shadow = new() { Fill = Brushes.Black };
    private readonly MarkerCanvas canvas;
    private readonly OverlayToolbar toolbar;
    private readonly RecordingTimeline timeline;
    private NoteBubble? bubble;
    /// Showing the whole recorded screen to choose the crop, instead of annotating.
    private bool isCropping;
    /// The crop being dragged out, set when the drag ends.
    private Rect? cropDraft;
    /// The recording frame the canvas was last drawn for.
    private long? shownTime;
    /// The list of apps for Copy & Open, while it's open.
    private Border? dropdown;
    /// Set when a click closed the list, so its button-up is ignored too.
    private bool swallowMouseUp;
    private Guid? bubbleFor;
    /// The screenshot, or the whole recorded screen while cropping, before it's shrunk to fit.
    private BitmapSource? shownImage;
    /// The last shrunk copy, kept while the image and its size on screen stay the same.
    private (BitmapSource From, int Width, int Height, BitmapSource Image)? shrunk;
    private AnnotationSession session = null!;
    private HistoryPosition history = null!;

    public OverlayWindow(ScreenArea screen, BitmapSource desktop, IOverlayActions actions)
    {
        this.actions = actions;
        this.screen = screen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        Title = "Show & Tell";
        canvas = new MarkerCanvas(this);
        toolbar = new OverlayToolbar(actions);
        timeline = new RecordingTimeline(() => Refresh(), ToggleCrop);

        // The desktop blurs and dims behind the screenshot, so it's clear you're annotating a capture.
        var shrink = 1.0 / 8;
        var blurred = new Image
        {
            Source = new TransformedBitmap(desktop, new ScaleTransform(shrink, shrink)), Stretch = Stretch.Fill,
            Effect = new BlurEffect { Radius = 8 }, Margin = new Thickness(-40),
        };
        var dim = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)) };
        dim.MouseLeftButtonUp += (_, _) => actions.Finish();
        var backdrop = new Grid { ClipToBounds = true };
        backdrop.Children.Add(blurred);
        backdrop.Children.Add(dim);
        shadow.Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Direction = 270, Opacity = 0.45 };
        image.Stretch = Stretch.Fill;
        // Only for an image that's still scaled, such as one from a screen with other scaling.
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        root.Children.Add(backdrop);
        root.Children.Add(shadow);
        root.Children.Add(image);
        root.Children.Add(canvas);
        root.Children.Add(timeline);
        root.Children.Add(toolbar);
        Content = root;
        root.SizeChanged += (_, _) =>
        {
            backdrop.Width = root.ActualWidth;
            backdrop.Height = root.ActualHeight;
            Layout();
        };
        PreviewKeyDown += OnKey;
        // A click anywhere but the list closes it, without doing anything else.
        PreviewMouseDown += (_, e) =>
        {
            if (dropdown == null || dropdown.IsMouseOver || toolbar.Chevron?.IsMouseOver == true) return;
            CloseDropdown();
            swallowMouseUp = true;
            e.Handled = true;
        };
        // ...and its button-up too, which would otherwise close the overlay from the backdrop.
        PreviewMouseUp += (_, e) =>
        {
            if (!swallowMouseUp) return;
            swallowMouseUp = false;
            e.Handled = true;
        };
        // Alt+F4 closes it like Esc would with nothing selected, once this close has been called off.
        Closing += (_, e) =>
        {
            if (closingForGood) return;
            e.Cancel = true;
            Dispatcher.BeginInvoke(actions.Finish);
        };
    }

    private bool closingForGood;

    public void CloseForGood()
    {
        if (session != null) session.Changed -= OnSessionChanged;
        closingForGood = true;
        Close();
    }

    public AnnotationSession Session => session;

    /// Shows a capture, replacing the one on screen when stepping through Recent.
    public void Show(AnnotationSession session, HistoryPosition history)
    {
        if (this.session != null)
        {
            canvas.EndDrag();
            this.session.Changed -= OnSessionChanged;
        }
        this.session = session;
        this.history = history;
        session.Changed += OnSessionChanged;
        isCropping = false;
        cropDraft = null;
        timeline.Visibility = session.Recording != null ? Visibility.Visible : Visibility.Collapsed;
        // Before the window first shows, so the timeline never draws without a recording.
        if (session.Recording != null) timeline.Show(session, isCropping);
        if (!IsVisible)
        {
            SourceInitialized += (_, _) => Cover();
            // Arriving on a screen with other scaling, WPF resizes the window for it; cover the screen again after.
            DpiChanged += (_, _) => Dispatcher.BeginInvoke(Cover);
            Show();
            Activate();
        }
        Layout();
        Refresh(styleChanged: true);
        canvas.Focus();
    }

    /// Covers the whole screen, taskbar included.
    private void Cover()
    {
        var bounds = screen.Bounds;
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, Native.HwndTopmost, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0);
    }

    /// A recording frame was decoded, or the timeline's pictures arrived. A drag on the frame that was showing ends.
    private void OnSessionChanged()
    {
        if (session.Time != shownTime) canvas.EndDrag();
        Refresh();
    }

    // MARK: Layout

    private Size ScreenSize => new(root.ActualWidth, root.ActualHeight);
    /// The timeline, for a recording, and the toolbar under it.
    private double ControlsHeight => ToolbarHeight + (session.Recording != null ? RecordingTimeline.TotalHeight + 10 : 0);
    private double ControlsTop => ScreenSize.Height - ScreenMargin - ControlsHeight;
    private double ToolbarTop => ScreenSize.Height - ScreenMargin - ToolbarHeight;
    /// What the canvas shows, in points: the screenshot, or the whole recorded screen while cropping.
    private Size CanvasSize => isCropping ? session.SourceBounds : session.Bounds;

    /// The screenshot is shown at its real size, pixel for pixel, unless it needs shrinking to fit above the toolbar.
    public double Zoom
    {
        get
        {
            var window = CanvasSize;
            return Math.Min(1, Math.Min((ControlsTop - ToolbarGap - ScreenMargin) / window.Height, (ScreenSize.Width - ScreenMargin * 2) / window.Width));
        }
    }

    /// Where the screenshot sits, centred in the space above the toolbar.
    private Rect ImageRect
    {
        get
        {
            // On whole screen pixels, so it isn't blurred by being drawn between them.
            var scale = DeviceScale;
            double Snap(double value) => Math.Round(value * scale) / scale;
            var size = new Size(Snap(CanvasSize.Width * Zoom), Snap(CanvasSize.Height * Zoom));
            var space = ControlsTop - ToolbarGap - ScreenMargin;
            return new Rect(new Point(Snap((ScreenSize.Width - size.Width) / 2), Snap(ScreenMargin + (space - size.Height) / 2)), size);
        }
    }

    private double DeviceScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// The image at exactly the screen pixels it covers, so WPF draws it without scaling it again. When it has to be
    /// shrunk, that's done with a sharper filter than WPF's own.
    private BitmapSource? Fitted(Rect rect)
    {
        if (shownImage is not { } source) return null;
        var width = (int)Math.Round(rect.Width * DeviceScale);
        var height = (int)Math.Round(rect.Height * DeviceScale);
        if (width >= source.PixelWidth || height >= source.PixelHeight || width < 1 || height < 1) return source;
        if (shrunk is { } cached && cached.From == source && cached.Width == width && cached.Height == height) return cached.Image;
        var image = SharpShrink.Shrink(source, width, height);
        shrunk = (source, width, height, image);
        return image;
    }

    private Point OnScreen(Point point) => new(ImageRect.X + point.X * Zoom, ImageRect.Y + point.Y * Zoom);

    private void Layout()
    {
        if (session == null || ScreenSize.Width == 0) return;
        var rect = ImageRect;
        foreach (FrameworkElement element in new FrameworkElement[] { image, canvas })
        {
            Canvas.SetLeft(element, rect.X);
            Canvas.SetTop(element, rect.Y);
            element.Width = rect.Width;
            element.Height = rect.Height;
        }
        image.Source = Fitted(rect);
        var inset = 2 * Zoom;
        Canvas.SetLeft(shadow, rect.X + inset);
        Canvas.SetTop(shadow, rect.Y + inset);
        shadow.Width = Math.Max(0, rect.Width - inset * 2);
        shadow.Height = Math.Max(0, rect.Height - inset * 2);
        shadow.RadiusX = shadow.RadiusY = 8 * Zoom;
        toolbar.Measure(new Size(double.PositiveInfinity, ToolbarHeight));
        Canvas.SetLeft(toolbar, (ScreenSize.Width - toolbar.DesiredSize.Width) / 2);
        Canvas.SetTop(toolbar, ToolbarTop);
        // As wide as the screenshot, within reason.
        timeline.Width = Math.Min(Math.Max(rect.Width, 640), ScreenSize.Width - ScreenMargin * 2);
        Canvas.SetLeft(timeline, (ScreenSize.Width - timeline.Width) / 2);
        Canvas.SetTop(timeline, ControlsTop);
        PlaceBubble();
    }

    // MARK: State

    /// Redraws after a change: markers, the note bubble for the selected marker, and the toolbar for a new style.
    public void Refresh(bool styleChanged = false)
    {
        // While cropping, the whole screen; otherwise just the cropped part.
        var shown = isCropping ? session.Image : session.Capture.Image;
        if (shownImage != shown)
        {
            shownImage = shown;
            Layout();
        }
        if (session.Recording != null) timeline.Show(session, isCropping);
        shownTime = session.Time;
        canvas.InvalidateVisual();
        if (styleChanged)
        {
            toolbar.Show(session.Style, history, style => { session.Style = style; Refresh(styleChanged: true); }, ToggleDropdown);
            Layout();
        }
        var noteFor = isCropping ? null : session.Selected?.Id;
        if (noteFor != bubbleFor)
        {
            if (bubble != null) root.Children.Remove(bubble);
            bubble = null;
            bubbleFor = noteFor;
            if (noteFor != null && session.Selected is { } marker)
            {
                var id = marker.Id;
                bubble = new NoteBubble(marker.Note, note =>
                {
                    if (session.Markers.Find(m => m.Id == id) is { } current) session.Replace(current with { Note = note });
                });
                // Hidden until it's measured and placed beside its marker.
                bubble.Visibility = Visibility.Hidden;
                bubble.SizeChanged += (_, _) => PlaceBubble();
                root.Children.Add(bubble);
            }
        }
        PlaceBubble();
    }

    /// Opens the list of apps above the chevron, or closes it.
    private void ToggleDropdown()
    {
        if (dropdown != null)
        {
            CloseDropdown();
            return;
        }
        dropdown = OverlayToolbar.Dropdown(target =>
        {
            SendTarget.Current = target;
            CloseDropdown();
            Refresh(styleChanged: true);
        });
        root.Children.Add(dropdown);
        dropdown.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Its right edge lines up with the chevron's, just above the toolbar.
        var chevron = toolbar.Chevron!.TransformToAncestor(root).TransformBounds(new Rect(toolbar.Chevron.RenderSize));
        Canvas.SetLeft(dropdown, chevron.Right - dropdown.DesiredSize.Width);
        Canvas.SetTop(dropdown, ToolbarTop - 10 - dropdown.DesiredSize.Height);
    }

    private void CloseDropdown()
    {
        root.Children.Remove(dropdown);
        dropdown = null;
    }

    /// Selects a marker without typing into its note, or clears the selection.
    public void Select(Guid? id)
    {
        session.SelectedId = id;
        Refresh();
        canvas.Focus();
    }

    /// Switches between choosing the crop and annotating.
    private void ToggleCrop()
    {
        canvas.EndDrag();
        isCropping = !isCropping;
        cropDraft = null;
        session.SelectedId = null;
        Refresh();
        canvas.Focus();
    }

    /// A new marker opens its note ready for typing. A recording keeps at most six frames, so a seventh can't be marked.
    public void Create(Marker marker)
    {
        if (!session.Add(marker))
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        Refresh();
        // The note can take typing once it's in the window.
        if (bubble is { } note) note.Loaded += (_, _) => note.StartTyping();
    }

    // MARK: Keys

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        var typing = bubble?.IsTyping == true;
        // Undo, Delete or stepping to another capture mid-drag would pull the marker out from under it.
        canvas.EndDrag();
        e.Handled = true;
        // The shortcuts from Settings come first. Copying selected text in a note still works.
        var settings = Settings.Current;
        if (settings.Send?.Matches(key, modifiers) == true)
        {
            actions.Send(SendTarget.Current);
            return;
        }
        if (settings.Copy?.Matches(key, modifiers) == true && !(typing && bubble!.HasSelectedText && key == Key.C && modifiers == ModifierKeys.Control))
        {
            actions.Copy();
            return;
        }
        if (settings.Discard?.Matches(key, modifiers) == true && !typing)
        {
            actions.Discard();
            return;
        }
        switch (key, modifiers)
        {
            case (Key.Escape, ModifierKeys.None):
                if (dropdown != null) CloseDropdown();
                else if (isCropping) ToggleCrop();
                else if (session.SelectedId != null) Select(null);
                else actions.Finish();
                break;
            case (Key.Tab, ModifierKeys.None):
                if (typing) Select(null);
                break;
            case (Key.Z, ModifierKeys.Control) when !typing:
                session.Undo();
                Refresh();
                break;
            case (Key.Z, ModifierKeys.Control | ModifierKeys.Shift) or (Key.Y, ModifierKeys.Control) when !typing:
                session.Redo();
                Refresh();
                break;
            // A recording's previous and next frame, or a second at a time with Shift. Arrows move the cursor while typing.
            case (Key.Left or Key.Right, ModifierKeys.None or ModifierKeys.Shift) when !typing && session.Recording != null:
                var direction = key == Key.Left ? -1 : 1;
                if (modifiers == ModifierKeys.Shift) session.StepSeconds(direction);
                else session.Step(direction);
                Refresh();
                break;
            // Its previous and next kept frames.
            case (Key.Up or Key.Down, ModifierKeys.None) when !typing && session.Recording != null:
                session.JumpToKeptFrame(key == Key.Up ? -1 : 1);
                Refresh();
                break;
            case (Key.Space, ModifierKeys.None) when !typing && session.Recording != null && !isCropping:
                session.ToggleKeep();
                Refresh();
                break;
            case (Key.Delete or Key.Back, ModifierKeys.None) when !typing && !isCropping:
                session.RemoveSelected();
                Refresh();
                break;
            case (Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract, _) when !typing:
                session.Style = session.Style.Resized(key is Key.OemPlus or Key.Add ? 1 : -1);
                Refresh(styleChanged: true);
                break;
            // , older and . newer, matching the toolbar's arrows.
            case (Key.OemComma, ModifierKeys.None) when !typing:
                if (history.HasOlder) actions.Navigate(1);
                break;
            case (Key.OemPeriod, ModifierKeys.None) when !typing:
                if (history.HasNewer) actions.Navigate(-1);
                break;
            // Enter edits the selected marker's note; with nothing selected it copies the image.
            case (Key.Enter, ModifierKeys.None) when !typing:
                if (isCropping) ToggleCrop();
                else if (session.SelectedId != null) bubble?.StartTyping();
                else actions.Copy();
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    // MARK: Note placement

    /// Pins have the note beside their number. Boxes use the side with room and least overlap with other markers,
    /// or have it inside the box if no side has room. Notes stay clear of the toolbar. The tail points at the marker.
    private void PlaceBubble()
    {
        if (bubble == null || session.Selected is not { } marker || bubble.ActualHeight == 0) return;
        // The bubble has room for its tail on every side.
        const double tail = 7;
        var size = new Size(bubble.ActualWidth, bubble.ActualHeight);
        var area = new Rect(8 - tail, 8 - tail, ScreenSize.Width - 16 + tail * 2, ControlsTop - 16 + tail * 2);
        double ClampX(double x) => Math.Clamp(x, area.Left, Math.Max(area.Right - size.Width, area.Left));
        double ClampY(double y) => Math.Clamp(y, area.Top, Math.Max(area.Bottom - size.Height, area.Top));
        (Point position, Dock edge, double offset) placement;
        if (marker.Kind == MarkerKind.Pin)
        {
            var center = OnScreen(session.Style.BadgeCenter(marker, session.Bounds));
            var reach = session.Style.PinRadius * Zoom + 4;
            var fitsRight = center.X + reach + size.Width <= area.Right;
            var y = ClampY(center.Y - size.Height / 2);
            placement = (new Point(fitsRight ? center.X + reach : center.X - reach - size.Width, y), fitsRight ? Dock.Left : Dock.Right, center.Y - y);
        }
        else
        {
            var box = new Rect(OnScreen(marker.Rect.TopLeft), OnScreen(marker.Rect.BottomRight));
            var anchorX = box.X + Math.Min(box.Width / 2, 40);
            var anchorY = box.Y + Math.Min(box.Height / 2, 40);
            var x = ClampX(anchorX - 28 - tail);
            var y = ClampY(anchorY - 28 - tail);
            // In order of preference when they overlap other markers equally.
            (Rect frame, Dock edge, double offset)[] candidates =
            [
                (new Rect(new Point(x, box.Bottom + 4), size), Dock.Top, anchorX - x),
                (new Rect(new Point(x, box.Top - 4 - size.Height), size), Dock.Bottom, anchorX - x),
                (new Rect(new Point(box.Right + 4, y), size), Dock.Left, anchorY - y),
                (new Rect(new Point(box.Left - 4 - size.Width, y), size), Dock.Right, anchorY - y),
            ];
            var obstacles = session.Markers.Where(other => other.Id != marker.Id).Select(other =>
            {
                if (other.Kind == MarkerKind.Box) return Rect.Inflate(new Rect(OnScreen(other.Rect.TopLeft), OnScreen(other.Rect.BottomRight)), 8, 8);
                var radius = session.Style.PinRadius * Zoom + 8;
                var center = OnScreen(other.Rect.TopLeft);
                return new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2);
            }).ToList();
            double Overlap(Rect candidate) => obstacles.Sum(obstacle => Rect.Intersect(candidate, obstacle) is { IsEmpty: false } overlap ? overlap.Width * overlap.Height : 0);
            var fitting = candidates.Where(candidate => area.Contains(candidate.frame)).ToList();
            if (fitting.Count > 0)
            {
                var best = fitting.MinBy(candidate => Overlap(candidate.frame));
                placement = (best.frame.TopLeft, best.edge, best.offset);
            }
            else
            {
                // Inside the top-left corner, pointing up at the box's top edge.
                var insideX = ClampX(box.X + 8 - tail);
                placement = (new Point(insideX, ClampY(box.Y + 4)), Dock.Top, anchorX - insideX);
            }
        }
        bubble.Visibility = Visibility.Visible;
        Canvas.SetLeft(bubble, placement.position.X);
        Canvas.SetTop(bubble, placement.position.Y);
        bubble.PointTail(placement.edge, placement.offset);
    }

    /// Draws the markers over the screenshot and turns clicks and drags into markers.
    private class MarkerCanvas : FrameworkElement
    {
        private readonly OverlayWindow overlay;
        private Marker? hovered;
        private Drag? drag;

        /// What a press on the screenshot turned into. `Before` is the frames as they were, for undo. While cropping,
        /// `Original` is the crop being moved and `Anchor` the corner that stays put while another is dragged.
        private record Drag(DragKind Kind, Point Start, Marker? Original = null, Corner? Corner = null, ImmutableList<Frame>? Before = null,
                            Rect? Crop = null, Point? Anchor = null);

        private enum DragKind { Undecided, Drawing, Moving, Resizing, NewCrop, MovingCrop, ResizingCrop }

        public MarkerCanvas(OverlayWindow overlay)
        {
            this.overlay = overlay;
            Focusable = true;
            FocusVisualStyle = null;
        }

        private AnnotationSession Session => overlay.session;

        /// The pointer in window points.
        private Point PointOf(MouseEventArgs e)
        {
            var point = e.GetPosition(this);
            return new Point(point.X / overlay.Zoom, point.Y / overlay.Zoom);
        }

        protected override void OnRender(DrawingContext dc)
        {
            // Clear, but catches clicks.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            dc.PushTransform(new ScaleTransform(overlay.Zoom, overlay.Zoom));
            var crop = Session.Crop;
            // Clicks are in display points, and drawn under the markers.
            if (Session.Recording is { } recording && Session.Time is { } time)
            {
                dc.PushTransform(overlay.isCropping ? Transform.Identity : new TranslateTransform(-crop.X, -crop.Y));
                recording.PaintClicks(dc, time, 1);
                dc.Pop();
            }
            if (overlay.isCropping)
            {
                // Markers where they'll be, and everything outside the crop dimmed.
                dc.PushTransform(new TranslateTransform(crop.X, crop.Y));
                Session.Style.Paint(dc, Session.Markers, Session.Bounds, firstNumber: Session.FirstNumber);
                dc.Pop();
                var shown = overlay.cropDraft ?? crop;
                var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(Session.SourceBounds)), new RectangleGeometry(shown));
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), null, outside);
                var zoom = overlay.Zoom;
                dc.DrawRectangle(null, new Pen(Brushes.White, 2 / zoom), shown);
                var handle = 10 / zoom;
                foreach (var corner in CropCorners(shown))
                    dc.DrawRectangle(Brushes.White, null, new Rect(corner.X - handle / 2, corner.Y - handle / 2, handle, handle));
            }
            else
            {
                Session.Style.Paint(dc, Session.Markers, Session.Bounds, Session.SelectedId, drag == null ? hovered?.Id : null, Session.Draft, Session.FirstNumber);
            }
            dc.Pop();
            dc.Pop();
        }

        private static Point[] CropCorners(Rect rect) => [rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight];

        /// Crop dragging: from a corner resizes, from inside moves, from outside draws a new crop.
        private void StartCropDrag(Point point)
        {
            var crop = Session.Crop;
            var reach = 14 / overlay.Zoom;
            if (CropCorners(crop).Where(corner => (corner - point).Length <= reach).Select(corner => (Point?)corner).FirstOrDefault() is { } grabbed)
                drag = new Drag(DragKind.ResizingCrop, point, Anchor: new Point(grabbed.X == crop.Left ? crop.Right : crop.Left, grabbed.Y == crop.Top ? crop.Bottom : crop.Top));
            else if (crop.Contains(point))
                drag = new Drag(DragKind.MovingCrop, point, Crop: crop);
            else
                drag = new Drag(DragKind.NewCrop, point, Anchor: point.ClampedTo(Session.SourceBounds));
        }

        private void DragCrop(Point point)
        {
            var screen = Session.SourceBounds;
            switch (drag!.Kind)
            {
                case DragKind.NewCrop or DragKind.ResizingCrop:
                    overlay.cropDraft = new Rect(drag.Anchor!.Value, point.ClampedTo(screen));
                    break;
                case DragKind.MovingCrop:
                    var original = drag.Crop!.Value;
                    var moved = original.TopLeft + (point - drag.Start);
                    overlay.cropDraft = new Rect(
                        new Point(Math.Clamp(moved.X, 0, screen.Width - original.Width), Math.Clamp(moved.Y, 0, screen.Height - original.Height)), original.Size);
                    break;
            }
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            CaptureMouse();
            var point = PointOf(e);
            if (overlay.isCropping)
                StartCropDrag(point);
            else if (Session.ResizeHandleAt(point) is { } corner)
                drag = new Drag(DragKind.Resizing, point, Session.Selected, corner, Session.Frames);
            else if (Session.MarkerAt(point) is { } marker)
            {
                drag = new Drag(DragKind.Moving, point, marker, Before: Session.Frames);
                overlay.Select(marker.Id);
            }
            else
                drag = new Drag(DragKind.Undecided, point);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var point = PointOf(e);
            if (overlay.isCropping)
            {
                if (drag != null) DragCrop(point);
                else Cursor = CropCorners(Session.Crop).Any(corner => (corner - point).Length <= 14 / overlay.Zoom) ? Cursors.SizeNWSE
                    : Session.Crop.Contains(point) ? Cursors.SizeAll : Cursors.Cross;
                return;
            }
            if (drag == null)
            {
                var marker = Session.MarkerAt(point);
                Cursor = Session.ResizeHandleAt(point) switch
                {
                    Corner.BottomRight => Cursors.SizeNWSE,
                    Corner.TopRight or Corner.BottomLeft => Cursors.SizeNESW,
                    _ => marker != null ? Cursors.SizeAll : Cursors.Cross,
                };
                if (marker?.Id != hovered?.Id)
                {
                    hovered = marker;
                    InvalidateVisual();
                }
                return;
            }
            var delta = point - drag.Start;
            switch (drag.Kind)
            {
                case DragKind.Moving:
                    Session.Replace(drag.Original!.MovedBy(delta, Session.Bounds));
                    break;
                case DragKind.Resizing:
                    // The opposite corner stays put; the box never gets smaller than 8 points.
                    var rect = drag.Original!.Rect;
                    var anchor = drag.Corner!.Value.Anchor(rect);
                    var dragged = (drag.Corner.Value.At(rect) + delta).ClampedTo(Session.Bounds);
                    var width = Math.Max(Math.Abs(dragged.X - anchor.X), 8);
                    var height = Math.Max(Math.Abs(dragged.Y - anchor.Y), 8);
                    var x = anchor.X < dragged.X ? anchor.X : Math.Min(dragged.X, anchor.X - 8);
                    var y = anchor.Y < dragged.Y ? anchor.Y : Math.Min(dragged.Y, anchor.Y - 8);
                    // The smallest box can still poke out past an edge it's dragged against.
                    x = Math.Clamp(x, 0, Math.Max(Session.Bounds.Width - width, 0));
                    y = Math.Clamp(y, 0, Math.Max(Session.Bounds.Height - height, 0));
                    Session.Replace(drag.Original with { Rect = new Rect(x, y, width, height) });
                    break;
                case DragKind.Undecided when delta.Length > 4:
                case DragKind.Drawing:
                    drag = drag with { Kind = DragKind.Drawing };
                    Session.Draft = new Rect(drag.Start, point.ClampedTo(Session.Bounds));
                    break;
            }
            overlay.Refresh();
        }

        public bool IsDragging => drag != null;

        /// Stops a drag before the button is let go: on a key press, when another capture is shown, or when Windows
        /// takes the mouse away (such as Alt+Tab). A move or resize so far is kept; a box being drawn is dropped.
        public void EndDrag()
        {
            if (drag is not { } ended) return;
            drag = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            Session.Draft = null;
            overlay.cropDraft = null;
            RecordUndoIfChanged(ended);
            overlay.Refresh();
        }

        /// Any change counts, however small, so every move can be undone.
        private void RecordUndoIfChanged(Drag ended)
        {
            if (ended.Kind is DragKind.Moving or DragKind.Resizing && Session.Markers.Find(m => m.Id == ended.Original!.Id) != ended.Original)
                Session.RecordUndo(ended.Before!);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) => EndDrag();

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (drag == null) return;
            var ended = drag;
            // Cleared first, so letting go of the mouse below isn't taken for losing it.
            drag = null;
            ReleaseMouseCapture();
            switch (ended.Kind)
            {
                case DragKind.NewCrop or DragKind.MovingCrop or DragKind.ResizingCrop:
                    if (overlay.cropDraft is { } crop) Session.SetCrop(crop);
                    overlay.cropDraft = null;
                    overlay.Refresh();
                    break;
                case DragKind.Moving or DragKind.Resizing:
                    RecordUndoIfChanged(ended);
                    break;
                case DragKind.Drawing:
                    var box = Session.Draft ?? Rect.Empty;
                    Session.Draft = null;
                    overlay.Create(box.Width >= 8 && box.Height >= 8
                        ? new Marker(MarkerKind.Box, box)
                        : new Marker(MarkerKind.Pin, new Rect(ended.Start, new Size(0, 0))));
                    break;
                // With a marker selected, a click elsewhere just deselects it.
                case DragKind.Undecided when Session.SelectedId != null:
                    overlay.Select(null);
                    break;
                case DragKind.Undecided:
                    overlay.Create(new Marker(MarkerKind.Pin, new Rect(ended.Start, new Size(0, 0))));
                    break;
            }
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            if (hovered == null) return;
            hovered = null;
            InvalidateVisual();
        }
    }
}
