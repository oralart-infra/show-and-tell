using System.Windows.Threading;
using Microsoft.Win32;
using Vortice.MediaFoundation;

namespace ShowAndTell;

/// A replay written to a temporary movie: the display it's from, and its clicks.
record SavedReplay(string Path, ScreenArea Display, IReadOnlyList<Click> Clicks);

/// Keeps the last 30 seconds of every display while it's on, encoded in memory, so a bug can be looked at after it
/// happened. Nothing is written to disk until it's saved. A screen that isn't changing sends no frames, so it costs
/// next to nothing. Show & Tell's own windows only appear after a save, apart from the recording pill.
sealed class ReplayBuffer
{
    public static readonly ReplayBuffer Shared = new();
    public static readonly TimeSpan Length = TimeSpan.FromSeconds(30);

    private readonly List<DisplayReplay> displays = [];
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private ClickLog? clicks;
    private DispatcherTimer? retry;
    /// A failure that keeps happening is noted once, not every few seconds.
    private bool loggedFailure;

    private ReplayBuffer()
    {
        // Displays added, removed or rearranged: their streams start again.
        SystemEvents.DisplaySettingsChanged += (_, _) => dispatcher.BeginInvoke(Restart);
        Settings.Changed += () =>
        {
            if (Settings.Current.KeepsReplay == (clicks != null)) return;
            loggedFailure = false;
            Restart();
        };
    }

    public bool IsOn => Settings.Current.KeepsReplay;

    /// Starts or stops the streams to match the setting, one per display, from scratch.
    public void Restart()
    {
        StopAll();
        if (!IsOn) return;
        try
        {
            VideoWriter.Startup();
            clicks = new ClickLog(keeps: Length * 2);
            foreach (var display in ScreenArea.All())
                displays.Add(new DisplayReplay(display, Length, error => dispatcher.BeginInvoke(() => Failed(error))));
        }
        catch (Exception error)
        {
            Failed(error);
        }
    }

    /// Writes the last 30 seconds of the front window's display to a temporary movie.
    public async Task<SavedReplay> Save()
    {
        var now = DisplayCapture.Now;
        var (screen, _, _, _) = WindowCapture.FrontDisplay();
        if (displays.Find(display => display.Area.Monitor == screen.Monitor) is not { } replay || clicks == null) throw new EmptyRecording();
        var path = Path.Combine(Path.GetTempPath(), $"ShowAndTell-{Guid.NewGuid()}.mp4");
        var start = await Task.Run(() => replay.Write(path, now));
        return new SavedReplay(path, replay.Area, clicks.Clicks(start, replay.Area));
    }

    private void StopAll()
    {
        foreach (var display in displays) display.Stop();
        displays.Clear();
        clicks?.Stop();
        clicks = null;
        retry?.Stop();
    }

    /// Noted and tried again in a few seconds, however many streams stopped.
    private void Failed(Exception error)
    {
        if (retry?.IsEnabled == true || !IsOn) return;
        if (!loggedFailure) AppPaths.LogError(error);
        loggedFailure = true;
        StopAll();
        retry = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal, (_, _) => Restart(), dispatcher);
    }
}

/// One display's capture, encoded into short movies in memory, each starting with a keyframe. Movies older than the
/// length kept are dropped, except the one showing on screen at its start.
sealed class DisplayReplay
{
    /// Each movie in memory is this long, so dropping a whole one at a time keeps memory to about 30 + 10 seconds.
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(10);

    /// A short movie and when its frames start and stop being on screen, on the capture clock. `End` is set when
    /// it's finished.
    private sealed class Segment(MemoryStream bytes, VideoWriter writer)
    {
        public MemoryStream Bytes { get; } = bytes;
        public VideoWriter Writer { get; } = writer;
        public TimeSpan Start { get; set; }
        public TimeSpan? End { get; set; }
    }

    private readonly TimeSpan length;
    private readonly DisplayCapture capture;
    private readonly object gate = new();
    private readonly List<Segment> segments = [];
    /// The next movie's writer, made ahead on another thread so starting it doesn't hold up frames.
    private Task<Segment> next;

    public DisplayReplay(ScreenArea area, TimeSpan length, Action<Exception> failed)
    {
        Area = area;
        this.length = length;
        // The Mac app keeps 30 frames a second.
        capture = new DisplayCapture(area, TimeSpan.FromSeconds(1.0 / 30), Add);
        capture.Failed += failed;
        next = Task.Run(NewSegment);
        capture.Start();
    }

    public ScreenArea Area { get; }

    public void Stop()
    {
        capture.Stop();
        next.ContinueWith(made => made.Result.Writer.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        lock (gate)
        {
            foreach (var segment in segments.Where(segment => segment.End == null)) segment.Writer.Dispose();
            segments.Clear();
        }
    }

    private Segment NewSegment()
    {
        var bytes = new MemoryStream();
        return new Segment(bytes, new VideoWriter(bytes, capture.Width, capture.Height));
    }

    /// On the capture thread.
    private void Add(TimeSpan time, nint pixels, int pitch)
    {
        lock (gate)
        {
            if (segments.Count > 0 && segments[^1] is { End: null } open && time - open.Start >= SegmentLength) Finish(open, time);
            if (segments.Count == 0 || segments[^1].End != null)
            {
                var segment = next.Result;
                segment.Start = time;
                segments.Add(segment);
                next = Task.Run(NewSegment);
            }
            segments[^1].Writer.Add(time - segments[^1].Start, pixels, pitch);
            DropOld(time - length);
        }
    }

    private static void Finish(Segment segment, TimeSpan end)
    {
        segment.Writer.Finish(end - segment.Start);
        segment.End = end;
    }

    /// Drops the oldest movie once the next one starts before `cutoff`, so the frame on screen at the cutoff is always
    /// kept, however long the screen has been still.
    private void DropOld(TimeSpan cutoff)
    {
        while (segments.Count > 1 && segments[1].Start <= cutoff) segments.RemoveAt(0);
    }

    /// Writes the kept frames up to `end` to a movie file, from the last keyframe at or before `end` − 30 seconds, the
    /// last frame lasting until `end`. Returns when the movie starts, on the capture clock.
    public TimeSpan Write(string path, TimeSpan end)
    {
        List<(byte[] Bytes, TimeSpan Start)> kept;
        lock (gate)
        {
            // The open movie is finished here; the next frame starts another.
            if (segments.Count > 0 && segments[^1] is { End: null } open) Finish(open, end);
            DropOld(end - length);
            kept = [.. segments.Select(segment => (segment.Bytes.ToArray(), segment.Start))];
        }
        if (kept.Count == 0) throw new EmptyRecording();
        return MovieJoiner.Join(kept, end - length, end, path);
    }
}

/// Copies the frames of several in-memory movies into one movie file as they are, without encoding them again.
static class MovieJoiner
{
    /// Frames before `cutoff` are left out, apart from what's needed to decode the one on screen at the cutoff.
    /// Returns when the movie starts, on the clock the movies' `Start`s are on.
    public static TimeSpan Join(IReadOnlyList<(byte[] Bytes, TimeSpan Start)> movies, TimeSpan cutoff, TimeSpan end, string path)
    {
        var frames = new List<(IMFSample Sample, long Time)>();
        IMFMediaType? type = null;
        try
        {
            foreach (var (bytes, start) in movies)
            {
                using var stream = new MFByteStream(new MemoryStream(bytes), true);
                using (var attributes = stream.QueryInterface<IMFAttributes>()) attributes.Set(ByteStreamAttributeKeys.ContentType, "video/mp4");
                using var reader = MediaFactory.MFCreateSourceReaderFromByteStream(stream, null);
                type ??= reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0);
                while (true)
                {
                    var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out var time);
                    if (sample != null)
                    {
                        var at = start.Ticks + time;
                        // A keyframe at or before the cutoff starts over: what came before isn't needed.
                        if (at <= cutoff.Ticks && IsKeyframe(sample))
                        {
                            foreach (var (old, _) in frames) old.Dispose();
                            frames.Clear();
                        }
                        frames.Add((sample, at));
                    }
                    if ((flags & SourceReaderFlag.EndOfStream) != 0) break;
                }
            }
            if (frames.Count == 0 || type == null) throw new EmptyRecording();
            // The frame on screen at the cutoff starts the movie, and the ones before it, only there to decode it, are
            // squeezed into the moment before. Otherwise a still screen, whose keyframe can be ten seconds older, would
            // give a movie up to 40 seconds long.
            var onScreen = frames.FindLastIndex(frame => frame.Time <= cutoff.Ticks);
            for (var i = onScreen; i >= 0; i--) frames[i] = (frames[i].Sample, cutoff.Ticks - (onScreen - i) * TimeSpan.TicksPerMillisecond);

            using var writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, null);
            // Already encoded: the frames go into the movie as they are.
            var output = writer.AddStream(type);
            writer.SetInputMediaType(output, type, null);
            writer.BeginWriting();
            var first = frames[0].Time;
            for (var i = 0; i < frames.Count; i++)
            {
                var (sample, time) = frames[i];
                // Each frame lasts until the next, as the screen didn't change in between; the last one until `end`.
                var until = i + 1 < frames.Count ? frames[i + 1].Time : Math.Max(end.Ticks, time + TimeSpan.TicksPerSecond / 30);
                sample.SampleTime = time - first;
                sample.SampleDuration = until - time;
                writer.WriteSample(output, sample);
            }
            writer.Finalize();
            return TimeSpan.FromTicks(first);
        }
        finally
        {
            foreach (var (sample, _) in frames) sample.Dispose();
            type?.Dispose();
        }
    }

    private static bool IsKeyframe(IMFSample sample)
    {
        try
        {
            return sample.GetUInt32(SampleAttributeKeys.CleanPoint) != 0;
        }
        catch (SharpGen.Runtime.SharpGenException)
        {
            return false;
        }
    }
}
