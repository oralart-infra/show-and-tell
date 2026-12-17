using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShowAndTell;

record SavedMarker(MarkerKind Kind, Rect Rect, string Note);

record SavedStyle(Tint Tint, int Size);

/// A frame kept from a recording, saved as `{timeValue, timescale, markers}` like the Mac app's: its time in the movie,
/// exactly, so the same frame comes back. Windows writes times in 100-nanosecond ticks.
record SavedFrame(long TimeValue, int Timescale, SavedMarker[] Markers)
{
    public long Ticks => (long)((Int128)TimeValue * TimeSpan.TicksPerSecond / Timescale);
}

/// The frames picked from a screen recording, how they're cropped (in display points), and the clicks drawn on them.
record SavedRecording(Rect Crop, SavedFrame[] Frames, Click[]? Clicks);

/// A capture on disk, in the Mac app's `capture.json` format. `Frame` is where the window (or the recorded display) was.
/// `Markers` is a screenshot's; a recording's are on its frames. `Style` is missing from captures the Mac app saved
/// before marker styles existed.
record SavedCapture(Guid Id, DateTime Date, string AppName, string? WindowTitle, Rect Frame, SavedMarker[] Markers, SavedStyle? Style,
                    SavedRecording? Recording = null)
{
    [JsonIgnore]
    public string DisplayDate => Date.ToLocalTime() is var local && local.Date == DateTime.Today ? $"{local:t}" : $"{local:d MMM}, {local:t}";
}

/// Keeps the 20 most recent captures in %LOCALAPPDATA%\Show & Tell\Captures, one folder each: `window.png` (unannotated)
/// or `recording.mp4` (a screen recording), `capture.json` (markers and notes) and `thumbnail.png` (the sent image, small).
static class CaptureStore
{
    private const int Limit = 20;

    private static readonly string Root = Path.Combine(AppPaths.Folder, "Captures");

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new RectConverter(), new DateConverter(), new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// Newest first.
    public static List<SavedCapture> Captures { get; } = Load();

    /// Saves a capture as it's sent. Reopened captures update their existing entry and keep their date.
    public static void Save(AnnotationSession session, BitmapSource sent)
    {
        var id = session.SavedId ??= Guid.NewGuid();
        var index = Captures.FindIndex(capture => capture.Id == id);
        var source = session.Source;
        var saved = new SavedCapture(
            id, index >= 0 ? Captures[index].Date : DateTime.UtcNow, source.AppName, source.WindowTitle, source.Frame,
            session.Recording == null ? Saved(session.Frames[0].Markers) : [],
            new SavedStyle(session.Style.Tint, (int)session.Style.Size),
            session.Recording is { } recording
                ? new SavedRecording(session.Crop, [.. session.Frames.Select(frame => new SavedFrame(frame.Time!.Value, (int)TimeSpan.TicksPerSecond, Saved(frame.Markers)))],
                                     [.. recording.Clicks])
                : null);

        var folder = FolderOf(id);
        Directory.CreateDirectory(folder);
        if (session.Recording is { } movie)
        {
            var file = Path.Combine(folder, "recording.mp4");
            if (!File.Exists(file)) File.Copy(movie.Path, file);
        }
        else
        {
            var window = Path.Combine(folder, "window.png");
            if (!File.Exists(window)) File.WriteAllBytes(window, Images.Png(source.Image));
        }
        var shrink = Math.Min(480.0 / Math.Max(sent.PixelWidth, sent.PixelHeight), 1);
        File.WriteAllBytes(ThumbnailOf(id), Images.Png(new TransformedBitmap(sent, new ScaleTransform(shrink, shrink))));
        AppPaths.WriteAllText(Path.Combine(folder, "capture.json"), JsonSerializer.Serialize(saved, Json));

        if (index >= 0) Captures[index] = saved;
        else Captures.Insert(0, saved);
        foreach (var old in Captures.Skip(Limit).ToList()) Delete(old.Id);
    }

    private static SavedMarker[] Saved(IEnumerable<Marker> markers) => [.. markers.Select(marker => new SavedMarker(marker.Kind, marker.Rect, marker.Note))];

    private static IEnumerable<Marker> Restored(IEnumerable<SavedMarker> markers) => markers.Select(marker => new Marker(marker.Kind, marker.Rect, marker.Note));

    private static MarkerStyle StyleOf(SavedCapture saved) =>
        saved.Style is { } style ? new MarkerStyle(style.Tint, (MarkerSize)style.Size) : MarkerStyle.LastUsed;

    /// The saved capture ready to annotate again; a recording has its kept frames decoded again from the movie.
    public static async Task<AnnotationSession> Restore(SavedCapture saved)
    {
        var folder = FolderOf(saved.Id);
        if (saved.Recording is not { } savedRecording)
        {
            var window = new CapturedWindow(Images.Load(Path.Combine(folder, "window.png")), saved.Frame, saved.AppName, saved.WindowTitle);
            return new AnnotationSession(window, Restored(saved.Markers), saved.Id, StyleOf(saved));
        }
        var recording = await Recording.Open(Path.Combine(folder, "recording.mp4"), savedRecording.Clicks ?? [], deletesFile: false);
        try
        {
            var frames = ImmutableList.CreateBuilder<Frame>();
            foreach (var frame in savedRecording.Frames)
                frames.Add(new Frame(frame.Ticks, await recording.Image(frame.Ticks), [.. Restored(frame.Markers)]));
            var time = frames.Count > 0 ? frames[0].Time!.Value : recording.Times[0];
            var image = frames.Count > 0 ? frames[0].Image : await recording.Image(time);
            var display = new CapturedWindow(image, saved.Frame, saved.AppName, saved.WindowTitle);
            return new AnnotationSession(recording, display, savedRecording.Crop, frames.ToImmutable(), time, saved.Id, StyleOf(saved));
        }
        catch
        {
            recording.Dispose();
            throw;
        }
    }

    public static void Delete(Guid id)
    {
        try
        {
            if (Directory.Exists(FolderOf(id))) Directory.Delete(FolderOf(id), recursive: true);
        }
        catch (IOException)
        {
            // Open in the overlay right now; its folder stays on disk.
        }
        Captures.RemoveAll(capture => capture.Id == id);
    }

    public static string FolderOf(Guid id) => Path.Combine(Root, id.ToString().ToUpperInvariant());
    public static string ThumbnailOf(Guid id) => Path.Combine(FolderOf(id), "thumbnail.png");

    /// Each capture on its own, so a damaged one is left out instead of keeping the rest from loading.
    /// A folder without its picture or movie wasn't finished being saved, or is from the Mac, whose recordings are .mov.
    private static List<SavedCapture> Load()
    {
        Directory.CreateDirectory(Root);
        var captures = new List<SavedCapture>();
        foreach (var folder in Directory.GetDirectories(Root))
        {
            var file = Path.Combine(folder, "capture.json");
            if (!File.Exists(file)) continue;
            try
            {
                if (JsonSerializer.Deserialize<SavedCapture>(File.ReadAllText(file), Json) is { } capture
                    && File.Exists(Path.Combine(folder, capture.Recording == null ? "window.png" : "recording.mp4")))
                    captures.Add(capture);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                // Left out of Recent; its folder stays on disk.
            }
        }
        return [.. captures.OrderByDescending(capture => capture.Date)];
    }

    /// `[[x, y], [width, height]]`, as Swift writes a CGRect.
    private class RectConverter : JsonConverter<Rect>
    {
        public override Rect Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (JsonSerializer.Deserialize<double[][]>(ref reader) is not [[var x, var y], [var width, var height]] || width < 0 || height < 0)
                throw new JsonException("A rect is [[x, y], [width, height]].");
            return new Rect(x, y, width, height);
        }

        public override void Write(Utf8JsonWriter writer, Rect rect, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new double[][] { [rect.X, rect.Y], [rect.Width, rect.Height] });
    }

    /// Seconds since 2001, as Swift writes a Date.
    private class DateConverter : JsonConverter<DateTime>
    {
        private static readonly DateTime Reference = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            Reference.AddSeconds(reader.GetDouble());

        public override void Write(Utf8JsonWriter writer, DateTime date, JsonSerializerOptions options) =>
            writer.WriteNumberValue((date - Reference).TotalSeconds);
    }
}
