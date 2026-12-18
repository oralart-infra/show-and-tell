namespace ShowAndTell;

/// Records one display to an H.264 movie in the temporary folder, so the stop pill (one of Show & Tell's own windows)
/// never shows up in it. Clicks are logged alongside, to be drawn on the frames.
sealed class ScreenRecorder
{
    /// Longest recording; it stops by itself after this.
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly DisplayCapture capture;
    private readonly VideoWriter writer;
    private readonly ClickLog clicks = new();
    private readonly ScreenArea display;
    /// When the movie's first frame was taken, on the clock frames and clicks are timed by. Movie times count from it.
    /// Only touched on the capture thread until it's stopped.
    private TimeSpan? start;

    public string Path { get; }

    private ScreenRecorder(ScreenArea display)
    {
        this.display = display;
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ShowAndTell-{Guid.NewGuid()}.mp4");
        VideoWriter.Startup();
        capture = new DisplayCapture(display, TimeSpan.FromSeconds(1.0 / 60), (time, pixels, pitch) =>
        {
            start ??= time;
            writer!.Add(time - start.Value, pixels, pitch);
        });
        writer = new VideoWriter(Path, capture.Width, capture.Height);
        capture.Start();
    }

    /// Starts recording a display to a temporary movie.
    public static ScreenRecorder Start(ScreenArea display) => new(display);

    /// Stops and finishes the movie. Clicks come back in points from the display's top left, timed from the movie's start.
    public async Task<IReadOnlyList<Click>> Stop()
    {
        var end = DisplayCapture.Now;
        clicks.Stop();
        capture.Stop();
        await Task.Run(() =>
        {
            if (capture.Failure != null || start == null)
            {
                writer.Dispose();
                throw new EmptyRecording(capture.Failure);
            }
            writer.Finish(end - start.Value);
        });
        return clicks.Clicks(start!.Value, display);
    }
}
