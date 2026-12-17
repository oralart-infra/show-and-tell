using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShowAndTell;

record SavedMarker(MarkerKind Kind, Rect Rect, string Note);

record SavedStyle(Tint Tint, int Size);

/// A capture on disk, in the Mac app's `capture.json` format.
/// `Style` is missing from captures the Mac app saved before marker styles existed.
record SavedCapture(Guid Id, DateTime Date, string AppName, string? WindowTitle, Rect Frame, SavedMarker[] Markers, SavedStyle? Style)
{
    [JsonIgnore]
    public string DisplayDate => Date.ToLocalTime() is var local && local.Date == DateTime.Today ? $"{local:t}" : $"{local:d MMM}, {local:t}";
}

/// Keeps the 20 most recent captures in %LOCALAPPDATA%\Show & Tell\Captures, one folder each:
/// `window.png` (unannotated), `capture.json` (markers and notes) and `thumbnail.png` (the sent image, small).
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
        var saved = new SavedCapture(
            id, index >= 0 ? Captures[index].Date : DateTime.UtcNow, session.Capture.AppName, session.Capture.WindowTitle, session.Capture.Frame,
            [.. session.Markers.Select(marker => new SavedMarker(marker.Kind, marker.Rect, marker.Note))],
            new SavedStyle(session.Style.Tint, (int)session.Style.Size));

        var folder = FolderOf(id);
        Directory.CreateDirectory(folder);
        var window = Path.Combine(folder, "window.png");
        if (!File.Exists(window)) File.WriteAllBytes(window, Images.Png(session.Capture.Image));
        var shrink = Math.Min(480.0 / Math.Max(sent.PixelWidth, sent.PixelHeight), 1);
        File.WriteAllBytes(ThumbnailOf(id), Images.Png(new TransformedBitmap(sent, new ScaleTransform(shrink, shrink))));
        AppPaths.WriteAllText(Path.Combine(folder, "capture.json"), JsonSerializer.Serialize(saved, Json));

        if (index >= 0) Captures[index] = saved;
        else Captures.Insert(0, saved);
        foreach (var old in Captures.Skip(Limit).ToList()) Delete(old.Id);
    }

    /// The saved capture ready to annotate again.
    public static AnnotationSession Restore(SavedCapture saved) => AnnotationSession.Reopened(
        new CapturedWindow(Images.Load(Path.Combine(FolderOf(saved.Id), "window.png")), saved.Frame, saved.AppName, saved.WindowTitle),
        saved.Id,
        saved.Markers.Select(marker => new Marker(marker.Kind, marker.Rect, marker.Note)),
        saved.Style is { } style ? new MarkerStyle(style.Tint, (MarkerSize)style.Size) : MarkerStyle.LastUsed);

    public static void Delete(Guid id)
    {
        if (Directory.Exists(FolderOf(id))) Directory.Delete(FolderOf(id), recursive: true);
        Captures.RemoveAll(capture => capture.Id == id);
    }

    public static string FolderOf(Guid id) => Path.Combine(Root, id.ToString().ToUpperInvariant());
    public static string ThumbnailOf(Guid id) => Path.Combine(FolderOf(id), "thumbnail.png");

    /// Each capture on its own, so a damaged one is left out instead of keeping the rest from loading.
    /// A folder without both files wasn't finished being saved, or is a Mac screen recording, which has no window.png.
    private static List<SavedCapture> Load()
    {
        Directory.CreateDirectory(Root);
        var captures = new List<SavedCapture>();
        foreach (var folder in Directory.GetDirectories(Root))
        {
            var file = Path.Combine(folder, "capture.json");
            if (!File.Exists(file) || !File.Exists(Path.Combine(folder, "window.png"))) continue;
            try
            {
                if (JsonSerializer.Deserialize<SavedCapture>(File.ReadAllText(file), Json) is { } capture) captures.Add(capture);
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
