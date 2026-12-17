using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.MediaFoundation;

namespace ShowAndTell;

enum ClickButton { Left, Right, Other }

/// A mouse click during a recording, saved as `{time, x, y, button, release: {time, x, y}}` like the Mac app's:
/// seconds into the movie, and display points from the top left. `Release` is missing if the button was still held
/// when recording stopped.
record Click(double Time, double X, double Y, ClickButton Button, ClickRelease? Release = null);

/// When and where the button was let go: somewhere else after a drag.
record ClickRelease(double Time, double X, double Y);

/// A click as one frame shows it: held down where it was pressed, or let go where it was released.
record ShownClick(Point Point, ClickButton Button, bool IsDown);

/// A screen recording to pick frames from: the time of every frame, and the image at any of them. It never changes
/// after opening, and frames are decoded off the UI thread. Times are in 100-nanosecond ticks, as the movie has them.
sealed class Recording : IDisposable
{
    /// How long a click stays on the frames after it.
    private const double ClickShown = 0.5;

    private readonly FrameReader frames, thumbnails;
    /// A temporary recording that hasn't been kept is deleted once it's closed.
    private readonly bool deletesFile;

    public string Path { get; }
    /// Every frame's time, in order. Windows only sends a frame when something changes, so these are uneven, and
    /// stepping goes by index rather than by a fixed interval.
    public IReadOnlyList<long> Times { get; }
    public IReadOnlyList<Click> Clicks { get; }

    private Recording(string path, IReadOnlyList<long> times, IReadOnlyList<Click> clicks, bool deletesFile)
    {
        Path = path;
        Times = times;
        Clicks = clicks;
        this.deletesFile = deletesFile;
        frames = new FrameReader(path);
        thumbnails = new FrameReader(path);
    }

    /// Reads every frame's time without decoding any of them.
    public static Task<Recording> Open(string path, IReadOnlyList<Click> clicks, bool deletesFile) => Task.Run(() =>
    {
        VideoWriter.Startup();
        var times = new List<long>();
        using (var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null))
        {
            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            while (true)
            {
                using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out var time);
                if (sample != null) times.Add(time);
                if ((flags & SourceReaderFlag.EndOfStream) != 0) break;
            }
        }
        if (times.Count == 0) throw new EmptyRecording();
        times.Sort();
        return new Recording(path, times, clicks, deletesFile);
    });

    public void Dispose()
    {
        frames.Dispose();
        thumbnails.Dispose();
        if (deletesFile)
        {
            try { File.Delete(Path); } catch (IOException) { }
        }
    }

    /// Seconds from the first frame.
    public double Seconds(long time) => (time - Times[0]) / (double)TimeSpan.TicksPerSecond;

    public double Duration => Seconds(Times[^1]);

    /// The frame closest to a point in the recording, in seconds from the start.
    public int IndexNear(double seconds)
    {
        var target = Times[0] + (long)(seconds * TimeSpan.TicksPerSecond);
        var after = FirstAtOrAfter(target);
        if (after == 0) return 0;
        if (after == Times.Count) return Times.Count - 1;
        return target - Times[after - 1] <= Times[after] - target ? after - 1 : after;
    }

    public int IndexOf(long time)
    {
        var index = FirstAtOrAfter(time);
        return index < Times.Count && Times[index] == time ? index : -1;
    }

    private int FirstAtOrAfter(long time)
    {
        var index = ((List<long>)Times).BinarySearch(time);
        return index >= 0 ? index : ~index;
    }

    /// The frame at `time`, with the time of the frame it actually is. Rough is the nearest quick-to-decode frame
    /// before it, for dragging along the timeline.
    public async Task<(BitmapSource Image, long Time)> Image(long time, bool exact)
    {
        var (image, found) = await frames.Read(time, exact);
        return (image, Times[IndexNear(Seconds(found))]);
    }

    /// The clicks shown on the frame at `time`: buttons held down then, and releases in the half second before it,
    /// or since the frame before it, since a click that changes nothing on screen doesn't add a frame of its own.
    /// Times are a frame ahead, in case the click times are slightly off.
    public IReadOnlyList<ShownClick> ClicksAt(long time)
    {
        var index = FirstAtOrAfter(time);
        var previous = index > 0 ? Times[index - 1] / (double)TimeSpan.TicksPerSecond : double.NegativeInfinity;
        var now = time / (double)TimeSpan.TicksPerSecond + 1.0 / 60;
        var shown = new List<ShownClick>();
        foreach (var click in Clicks)
        {
            if (click.Time > now) continue;
            if (click.Release is not { } release || release.Time > now)
                shown.Add(new ShownClick(new Point(click.X, click.Y), click.Button, IsDown: true));
            else if (release.Time > previous || release.Time >= now - ClickShown)
                shown.Add(new ShownClick(new Point(release.X, release.Y), click.Button, IsDown: false));
        }
        return shown;
    }

    /// Small images spread evenly in time through the recording, for the timeline.
    public async Task<IReadOnlyList<BitmapSource>> Thumbnails(int count, double height)
    {
        var images = new List<BitmapSource>();
        for (var slot = 0; slot < count; slot++)
        {
            // By time, matching the timeline: the middle of each slot.
            var (image, _) = await thumbnails.Read(Times[IndexNear(Duration * (slot + 0.5) / count)], exact: false);
            images.Add(await Task.Run(() => Shrunk(image, height)));
        }
        return images;
    }

    private static BitmapSource Shrunk(BitmapSource image, double height)
    {
        var scale = height / image.PixelHeight;
        var small = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        var stride = small.PixelWidth * 4;
        var pixels = new byte[stride * small.PixelHeight];
        small.CopyPixels(pixels, stride, 0);
        var copy = BitmapSource.Create(small.PixelWidth, small.PixelHeight, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        copy.Freeze();
        return copy;
    }

    /// Draws rings where the clicks shown at `time` were, on a frame drawn `scale` pixels per point: white on dark rather
    /// than the marker colour, so a click isn't mistaken for a pin. Filled while held down, hollow once let go; right
    /// clicks are dashed.
    public void PaintClicks(DrawingContext dc, long time, double scale)
    {
        foreach (var click in ClicksAt(time))
        {
            var center = new Point(click.Point.X * scale, click.Point.Y * scale);
            var radius = 16 * scale;
            var dashes = click.Button == ClickButton.Right ? new DashStyle([2, 1.2], 0) : DashStyles.Solid;
            if (click.IsDown) dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(64, 0, 0, 0)), null, center, radius, radius);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(153, 0, 0, 0)), 5 * scale) { DashStyle = dashes }, center, radius, radius);
            dc.DrawEllipse(null, new Pen(Brushes.White, 2.5 * scale) { DashStyle = dashes }, center, radius, radius);
        }
    }

    /// Decodes frames from one movie, one at a time.
    private sealed class FrameReader(string path) : IDisposable
    {
        private readonly SemaphoreSlim turn = new(1, 1);
        /// The same frame's time can be a tick apart between reads (the movie counts in 60,000ths of a second);
        /// a millisecond is well under the gap between frames.
        private const long Tolerance = TimeSpan.TicksPerMillisecond;

        private IMFSourceReader? reader;
        private int width, height, stride;
        /// The last frame decoded, so stepping forward a little carries on from it instead of seeking.
        private long? last;

        public async Task<(BitmapSource Image, long Time)> Read(long time, bool exact)
        {
            await turn.WaitAsync();
            try
            {
                return await Task.Run(() => Decode(time, exact));
            }
            finally
            {
                turn.Release();
            }
        }

        private (BitmapSource, long) Decode(long time, bool exact)
        {
            var reader = Opened();
            // Seeking lands on the keyframe before; from there, frames are decoded up to the one asked for.
            if (last is not { } position || time <= position + Tolerance || time - position > TimeSpan.TicksPerSecond)
            {
                reader.SetCurrentPosition(time);
                last = null;
            }
            BitmapSource? image = null;
            long found = 0;
            while (true)
            {
                using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out var sampleTime);
                if (sample != null)
                {
                    last = sampleTime;
                    found = sampleTime;
                    // Rough takes the first frame there is; exact carries on until the one asked for.
                    if (!exact || sampleTime >= time - Tolerance) image = Bitmap(sample);
                    else if ((flags & SourceReaderFlag.EndOfStream) == 0) continue;
                }
                if (image != null || (flags & SourceReaderFlag.EndOfStream) != 0) break;
            }
            if (image == null)
            {
                last = null;
                throw new EmptyRecording();
            }
            return (image, found);
        }

        /// Opened on first use, on a background thread, giving frames as top-down BGRA.
        private IMFSourceReader Opened()
        {
            if (reader != null) return reader;
            using var attributes = MediaFactory.MFCreateAttributes(1);
            attributes.Set(SourceReaderAttributeKeys.EnableAdvancedVideoProcessing, 1u);
            reader = MediaFactory.MFCreateSourceReaderFromURL(path, attributes);
            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            using (var type = MediaFactory.MFCreateMediaType())
            {
                type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                type.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
                reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
            }
            using (var extended = reader.QueryInterface<IMFSourceReaderEx>())
                VideoWriter.KeepFrameTimes((int index, out Guid category, out IMFTransform? transform) =>
                    extended.GetTransformForStream(unchecked((int)SourceReaderIndex.FirstVideoStream), index, out category, out transform));
            using var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
            var size = current.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            width = (int)(size >> 32);
            height = (int)(size & 0xFFFFFFFF);
            try
            {
                stride = (int)current.GetUInt32(MediaTypeAttributeKeys.DefaultStride);
            }
            catch (SharpGen.Runtime.SharpGenException)
            {
                stride = width * 4;
            }
            return reader;
        }

        private BitmapSource Bitmap(IMFSample sample)
        {
            using var buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out var pixels, out _, out _);
            try
            {
                // A negative stride is rows bottom to top.
                var rowBytes = width * 4;
                var copy = new byte[rowBytes * height];
                for (var row = 0; row < height; row++)
                {
                    var source = stride >= 0 ? pixels + row * stride : pixels + (height - 1 - row) * -stride;
                    System.Runtime.InteropServices.Marshal.Copy(source, copy, row * rowBytes, rowBytes);
                }
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, copy, rowBytes);
                image.Freeze();
                return image;
            }
            finally
            {
                buffer.Unlock();
            }
        }

        public void Dispose()
        {
            turn.Wait();
            reader?.Dispose();
            reader = null;
            turn.Release();
        }
    }
}
