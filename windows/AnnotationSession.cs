using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ShowAndTell;

/// One image with its markers. A screenshot is a single frame; a recording has one per moment kept.
/// `Time` is where in the recording, null for a screenshot. `Image` is the whole window, or the whole display.
record Frame(long? Time, BitmapSource Image, ImmutableList<Marker> Markers);

/// What's being annotated, with selection and undo: one window screenshot, or frames kept from a screen recording.
class AnnotationSession : IDisposable
{
    public const int MaxFrames = 6;

    /// Frames, crop and the recording frame on screen as they were before a change.
    private record Snapshot(ImmutableList<Frame> Frames, Rect Crop, long? Time);

    private readonly Stack<Snapshot> undo = new(), redo = new();
    private ImmutableList<Frame> frames;
    private MarkerStyle style;
    /// One frame is decoded at a time, then the newest one asked for meanwhile, so the picture keeps up with
    /// dragging or a held arrow key and stops when they do.
    private bool isDecoding;
    private int? pending;
    /// Bumped when a frame is shown without decoding, so a decode that was already running doesn't replace it.
    private int generation;

    /// A window screenshot.
    public AnnotationSession(CapturedWindow capture, IEnumerable<Marker>? markers = null, Guid? savedId = null, MarkerStyle? style = null)
    {
        Source = Capture = capture;
        Image = capture.Image;
        frames = [new Frame(null, capture.Image, [.. markers ?? []])];
        Crop = new Rect(capture.Frame.Size);
        SavedId = savedId;
        this.style = style ?? MarkerStyle.LastUsed;
    }

    /// A screen recording, showing the frame at `time` first; `display.Image` is that frame, uncropped.
    public AnnotationSession(Recording recording, CapturedWindow display, Rect crop, ImmutableList<Frame> frames, long time,
                             Guid? savedId = null, MarkerStyle? style = null)
    {
        Source = Capture = display;
        Recording = recording;
        this.frames = frames;
        Crop = crop;
        Image = display.Image;
        Time = time;
        Position = Math.Max(recording.IndexOf(time), 0);
        SavedId = savedId;
        this.style = style ?? MarkerStyle.LastUsed;
        UpdateCapture();
        LoadThumbnails();
    }

    /// The window, or for a recording the display. Its image is whichever frame was shown first.
    public CapturedWindow Source { get; }
    /// Set for a screen recording.
    public Recording? Recording { get; }
    /// The part of every frame that's shown and sent, in source points. The whole window for a screenshot.
    public Rect Crop { get; private set; }
    /// What's on screen: the cropped current image, positioned like a window.
    public CapturedWindow Capture { get; private set; }
    /// The whole image on screen: a kept frame, or for a recording any frame along the timeline.
    public BitmapSource Image { get; private set; }
    /// The recording frame on screen, kept or not.
    public long? Time { get; private set; }
    /// The frame the timeline points at. It moves straight away; `Image` follows once it's decoded.
    public int Position { get; private set; }
    /// Small frames along the timeline, filled in once decoded.
    public IReadOnlyList<BitmapSource> Thumbnails { get; private set; } = [];
    /// A decoded frame or the timeline's thumbnails arrived, on the UI thread.
    public event Action? Changed;

    public Size Bounds => Capture.Frame.Size;
    /// The whole display, for choosing the crop.
    public Size SourceBounds => Source.Frame.Size;
    public Guid? SelectedId { get; set; }
    /// Box being dragged out, before it becomes a marker.
    public Rect? Draft { get; set; }
    /// Set once the capture is saved, or when it was reopened from history.
    public Guid? SavedId { get; set; }
    /// Whether anything changed since this capture was opened, so unchanged ones aren't saved again.
    public bool HasChanges { get; private set; }

    public ImmutableList<Frame> Frames
    {
        get => frames;
        private set { frames = value; HasChanges = true; }
    }

    /// Colour and size of every marker on this capture; also becomes the default for the next one.
    public MarkerStyle Style
    {
        get => style;
        set { style = MarkerStyle.LastUsed = value; HasChanges = true; }
    }

    public void Dispose() => Recording?.Dispose();

    // MARK: Frames

    /// The kept frame on screen: always the one for a screenshot; for a recording, null between kept frames.
    public int? FrameIndex => Recording == null ? 0 : frames.FindIndex(frame => frame.Time == Time) is var index and >= 0 ? index : null;

    /// The markers on the frame on screen. Adding one to a recording frame that isn't kept keeps it.
    public ImmutableList<Marker> Markers
    {
        get => FrameIndex is { } index ? frames[index].Markers : [];
        private set
        {
            if ((FrameIndex ?? KeepShownFrame()) is { } index) Frames = frames.SetItem(index, frames[index] with { Markers = value });
        }
    }

    public Marker? Selected => Markers.Find(marker => marker.Id == SelectedId);

    /// Whether a marker can go on the frame on screen: a recording keeps at most `MaxFrames`.
    public bool CanAnnotate => FrameIndex != null || frames.Count < MaxFrames;

    /// Markers are numbered across all frames, so the number of this frame's first marker.
    public int FirstNumber => frames.Take(FrameIndex ?? 0).Sum(frame => frame.Markers.Count) + 1;

    public bool HasMarkers => frames.Any(frame => !frame.Markers.IsEmpty);

    /// Kept in Recent on closing: anything with markers, and a recording with frames picked from it.
    public bool IsWorthSaving => HasMarkers || (Recording != null && !frames.IsEmpty);

    /// What's sent: the kept frames, or with none kept, the recording frame on screen.
    public IReadOnlyList<Frame> FramesToSend => Recording != null && frames.IsEmpty ? [new Frame(Time, Image, [])] : frames;

    /// Keeps the recording frame on screen, or lets it go (with its markers) if it's already kept.
    public void ToggleKeep()
    {
        if (Recording == null) return;
        if (FrameIndex is { } index)
        {
            RecordUndo(frames);
            Frames = frames.RemoveAt(index);
            SelectedId = null;
        }
        else if (frames.Count < MaxFrames)
        {
            RecordUndo(frames);
            KeepShownFrame();
        }
    }

    private int? KeepShownFrame()
    {
        if (Recording == null || Time is not { } time || frames.Count >= MaxFrames) return null;
        // Stay on the frame being kept, even if another one is on its way.
        Position = Math.Max(Recording.IndexOf(time), 0);
        pending = null;
        generation++;
        var index = frames.FindIndex(frame => frame.Time > time) is var after and >= 0 ? after : frames.Count;
        Frames = frames.Insert(index, new Frame(time, Image, []));
        return index;
    }

    /// Steps one recording frame earlier or later.
    public void Step(int offset)
    {
        if (Recording == null) return;
        Show(Math.Clamp(Position + offset, 0, Recording.Times.Count - 1));
    }

    /// Jumps a number of seconds earlier or later, at least one frame.
    public void StepSeconds(double offset)
    {
        if (Recording == null) return;
        var index = Recording.IndexNear(Recording.Seconds(Recording.Times[Position]) + offset);
        if (index == Position) index += offset < 0 ? -1 : 1;
        Show(Math.Clamp(index, 0, Recording.Times.Count - 1));
    }

    /// Moves to a point along the timeline, 0 to 1.
    public void Scrub(double fraction)
    {
        if (Recording == null) return;
        Show(Recording.IndexNear(fraction * Recording.Duration));
    }

    /// Shows a kept frame, straight away since it's already decoded.
    public void ShowKeptFrame(int index)
    {
        if (Recording == null || index < 0 || index >= frames.Count || frames[index].Time is not { } time) return;
        if (Recording.IndexOf(time) is var position and >= 0) Show(position);
    }

    /// Jumps to the previous or next kept frame.
    public void JumpToKeptFrame(int offset)
    {
        if (Recording == null || Time is not { } time) return;
        var target = offset < 0 ? frames.FindLast(frame => frame.Time < time) : frames.Find(frame => frame.Time > time);
        if (target?.Time is { } kept && Recording.IndexOf(kept) is var index and >= 0) Show(index);
    }

    private void Show(int index)
    {
        if (Recording == null) return;
        Position = index;
        var target = Recording.Times[index];
        if (frames.Find(frame => frame.Time == target) is { } kept)
        {
            pending = null;
            generation++;
            Display(kept.Image, target);
            return;
        }
        pending = index;
        DecodeNext();
    }

    private async void DecodeNext()
    {
        if (isDecoding || Recording == null || pending is not { } index) return;
        pending = null;
        isDecoding = true;
        var started = generation;
        var target = Recording.Times[index];
        BitmapSource? image = null;
        try
        {
            image = await Recording.Image(target);
        }
        catch (Exception error) when (error is EmptyRecording or ObjectDisposedException or SharpGen.Runtime.SharpGenException)
        {
            // Left on the frame before; the next step tries again.
        }
        isDecoding = false;
        if (image != null && started == generation) Display(image, target);
        DecodeNext();
    }

    private void Display(BitmapSource image, long time)
    {
        if (time != Time)
        {
            SelectedId = null;
            Draft = null;
        }
        Image = image;
        Time = time;
        UpdateCapture();
        Changed?.Invoke();
    }

    private async void LoadThumbnails()
    {
        try
        {
            Thumbnails = await Recording!.Thumbnails(16, 80);
            Changed?.Invoke();
        }
        catch (Exception error) when (error is EmptyRecording or ObjectDisposedException or SharpGen.Runtime.SharpGenException)
        {
            // The timeline goes without pictures.
        }
    }

    // MARK: Crop

    /// Changes the crop, moving every marker with the image so they still point at the same things.
    public void SetCrop(Rect rect)
    {
        var whole = new Rect(SourceBounds);
        var rounded = new Rect(Math.Floor(rect.X), Math.Floor(rect.Y), Math.Ceiling(rect.Right) - Math.Floor(rect.X), Math.Ceiling(rect.Bottom) - Math.Floor(rect.Y));
        var crop = Rect.Intersect(rounded, whole);
        if (crop.IsEmpty || crop == Crop || crop.Width < 40 || crop.Height < 40) return;
        RecordUndo(frames);
        var delta = new Vector(Crop.X - crop.X, Crop.Y - crop.Y);
        Frames = [.. frames.Select(frame => frame with { Markers = [.. frame.Markers.Select(marker => marker.MovedBy(delta, crop.Size))] })];
        Crop = crop;
        UpdateCapture();
    }

    /// The cropped image, placed where that part of the display is.
    private void UpdateCapture()
    {
        if (Recording == null) return;
        var scale = Source.PixelScale;
        var pixels = new Int32Rect((int)Math.Round(Crop.X * scale), (int)Math.Round(Crop.Y * scale), 0, 0);
        pixels.Width = Math.Min((int)Math.Round(Crop.Width * scale), Image.PixelWidth - pixels.X);
        pixels.Height = Math.Min((int)Math.Round(Crop.Height * scale), Image.PixelHeight - pixels.Y);
        var cropped = new CroppedBitmap(Image, pixels);
        cropped.Freeze();
        Capture = new CapturedWindow(cropped, new Rect(Source.Frame.X + Crop.X, Source.Frame.Y + Crop.Y, Crop.Width, Crop.Height),
                                     Source.AppName, Source.WindowTitle);
    }

    // MARK: Markers

    /// The marker under a point: pins and box badges first, since they're drawn on top,
    /// then the box (anywhere inside it or on its edge) that was added last.
    public Marker? MarkerAt(Point point)
    {
        var reach = Style.PinRadius + 3;
        var markers = Markers;
        return markers.FindLast(marker => (point - Style.BadgeCenter(marker, Bounds)).Length <= reach)
            ?? markers.FindLast(marker => marker.Kind == MarkerKind.Box && Rect.Inflate(marker.Rect, 6, 6).Contains(point));
    }

    /// A resize handle of the selected box under a point.
    public Corner? ResizeHandleAt(Point point)
    {
        if (Selected is not { Kind: MarkerKind.Box } box) return null;
        foreach (var corner in Corners.All)
            if ((point - corner.At(box.Rect)).Length <= 9) return corner;
        return null;
    }

    /// False when it can't go on: a recording keeps at most six frames, so a seventh can't be marked.
    public bool Add(Marker marker)
    {
        if (!CanAnnotate) return false;
        RecordUndo(frames);
        Markers = Markers.Add(marker);
        SelectedId = marker.Id;
        return true;
    }

    /// Does nothing if the marker isn't on the frame on screen, which may have just changed.
    public void Replace(Marker marker)
    {
        var markers = Markers;
        if (markers.FindIndex(other => other.Id == marker.Id) is var index and >= 0) Markers = markers.SetItem(index, marker);
    }

    public void RemoveSelected()
    {
        if (Selected is not { } marker) return;
        RecordUndo(frames);
        Markers = Markers.Remove(marker);
        SelectedId = null;
    }

    // MARK: Undo

    /// Saves the frames as they were before a change.
    public void RecordUndo(ImmutableList<Frame> before)
    {
        undo.Push(new Snapshot(before, Crop, Time));
        redo.Clear();
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    /// Goes back to a snapshot, and to the recording frame it changed so the change can be seen.
    private void Step(Stack<Snapshot> from, Stack<Snapshot> to)
    {
        if (!from.TryPop(out var snapshot)) return;
        to.Push(new Snapshot(frames, Crop, snapshot.Time));
        Frames = snapshot.Frames;
        if (snapshot.Crop != Crop)
        {
            Crop = snapshot.Crop;
            UpdateCapture();
        }
        if (Recording != null && snapshot.Time is { } time && time != Time && Recording.IndexOf(time) is var index and >= 0)
            Show(index);
        if (Selected == null) SelectedId = null;
    }
}
