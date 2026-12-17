using System.Collections.Immutable;
using System.Windows;

namespace ShowAndTell;

/// The window being annotated: its markers, with selection and undo.
class AnnotationSession(CapturedWindow capture)
{
    private readonly Stack<ImmutableList<Marker>> undo = new(), redo = new();
    private ImmutableList<Marker> markers = [];
    private MarkerStyle style = MarkerStyle.LastUsed;

    public CapturedWindow Capture { get; } = capture;
    public Size Bounds => Capture.Frame.Size;
    public Guid? SelectedId { get; set; }
    /// Box being dragged out, before it becomes a marker.
    public Rect? Draft { get; set; }
    /// Set once the capture is saved, or when it was reopened from history.
    public Guid? SavedId { get; set; }
    /// Whether anything changed since this capture was opened, so unchanged ones aren't saved again.
    public bool HasChanges { get; private set; }
    public bool IsWorthSaving => markers.Count > 0;

    public ImmutableList<Marker> Markers
    {
        get => markers;
        set { markers = value; HasChanges = true; }
    }

    /// Colour and size of every marker on this capture; also becomes the default for the next one.
    public MarkerStyle Style
    {
        get => style;
        set { style = MarkerStyle.LastUsed = value; HasChanges = true; }
    }

    public Marker? Selected => markers.Find(marker => marker.Id == SelectedId);

    public static AnnotationSession Reopened(CapturedWindow capture, Guid id, IEnumerable<Marker> markers, MarkerStyle style) =>
        new(capture) { SavedId = id, markers = [.. markers], style = style };

    /// The marker under a point: pins and box badges first, since they're drawn on top,
    /// then the box (anywhere inside it or on its edge) that was added last.
    public Marker? MarkerAt(Point point)
    {
        var reach = Style.PinRadius + 3;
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

    public void Add(Marker marker)
    {
        RecordUndo(markers);
        Markers = markers.Add(marker);
        SelectedId = marker.Id;
    }

    public void Replace(Marker marker) =>
        Markers = markers.SetItem(markers.FindIndex(other => other.Id == marker.Id), marker);

    public void RemoveSelected()
    {
        if (Selected is not { } marker) return;
        RecordUndo(markers);
        Markers = markers.Remove(marker);
        SelectedId = null;
    }

    /// Saves the markers as they were before a change.
    public void RecordUndo(ImmutableList<Marker> before)
    {
        undo.Push(before);
        redo.Clear();
    }

    public void Undo() => Step(undo, redo);
    public void Redo() => Step(redo, undo);

    private void Step(Stack<ImmutableList<Marker>> from, Stack<ImmutableList<Marker>> to)
    {
        if (!from.TryPop(out var snapshot)) return;
        to.Push(markers);
        Markers = snapshot;
        if (Selected == null) SelectedId = null;
    }
}
