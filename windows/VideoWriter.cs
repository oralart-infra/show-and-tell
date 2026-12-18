using Vortice.MediaFoundation;

namespace ShowAndTell;

/// Writes frames to an H.264 movie as they come, each lasting until the next.
sealed class VideoWriter : IDisposable
{
    private static readonly Guid H264 = new("34363248-0000-0010-8000-00AA00389B71");
    private static bool started;

    private readonly IMFSinkWriter writer;
    /// For a movie written to memory.
    private readonly MFByteStream? bytes;
    private readonly int stream, width, height;
    /// The latest frame, written once the next one says how long it lasted.
    private IMFSample? pending;

    /// Media Foundation, once per run.
    public static void Startup()
    {
        if (started) return;
        MediaFactory.MFStartup().CheckError();
        started = true;
    }

    /// Writes a movie file.
    public VideoWriter(string path, int width, int height) : this(path, null, width, height) { }

    /// Writes an MP4 movie into `stream`, in memory.
    public VideoWriter(Stream stream, int width, int height) : this(null, new MFByteStream(stream, false), width, height) { }

    private VideoWriter(string? path, MFByteStream? bytes, int width, int height)
    {
        this.width = width;
        this.height = height;
        this.bytes = bytes;
        using var attributes = MediaFactory.MFCreateAttributes(3);
        attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        // No reordered frames, so each frame is decoded from the ones before it.
        attributes.Set(SinkWriterAttributeKeys.LowLatency, 1u);
        // Without a file name to go by.
        attributes.Set(TranscodeAttributeKeys.TranscodeContainertype, TranscodeContainerTypeGuids.Mpeg4);
        writer = MediaFactory.MFCreateSinkWriterFromURL(path, bytes, attributes);

        using var output = VideoType(H264);
        // Sharp enough for text: about 12 Mbit/s for 1920 × 1080.
        output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)Math.Min((long)width * height * 6, 60_000_000));
        stream = writer.AddStream(output);
        using var input = VideoType(VideoFormatGuids.Rgb32);
        // Rows top to bottom, as the screen gives them.
        input.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(width * 4));
        writer.SetInputMediaType(stream, input, null);
        using (var extended = writer.QueryInterface<IMFSinkWriterEx>())
            KeepFrameTimes((int index, out Guid category, out IMFTransform? transform) => extended.GetTransformForStream(stream, index, out category, out transform));
        writer.BeginWriting();
    }

    public delegate void TransformAt(int index, out Guid category, out IMFTransform? transform);

    /// Converting between the screen's RGB and the codec's YUV, Media Foundation's video processor also converts to the
    /// nominal frame rate by default, repeating frames on the way in and spacing them evenly on the way out. That's
    /// turned off, so a movie keeps only the frames Windows sent, at their own times.
    public static void KeepFrameTimes(TransformAt transformAt)
    {
        var videoProcessor = new Guid("302EA3FC-AA5F-47F9-9F7A-C2188BB16302"); // MFT_CATEGORY_VIDEO_PROCESSOR
        var disableFrameRateConversion = new Guid("2C0AFA19-7A97-4D5A-9EE8-16D4FC518D8C"); // MF_XVP_DISABLE_FRC
        for (var index = 0; ; index++)
        {
            Guid category;
            IMFTransform? transform;
            try
            {
                transformAt(index, out category, out transform);
            }
            catch (SharpGen.Runtime.SharpGenException)
            {
                // Past the last one.
                return;
            }
            if (transform == null) return;
            using (transform)
            {
                if (category != videoProcessor) continue;
                using var attributes = transform.Attributes;
                attributes.Set(disableFrameRateConversion, 1u);
            }
        }
    }

    private IMFMediaType VideoType(Guid subtype)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, subtype);
        type.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)width << 32) | (uint)height);
        // Nominal: each frame carries its own time and duration.
        type.Set(MediaTypeAttributeKeys.FrameRate, (60UL << 32) | 1);
        type.Set(MediaTypeAttributeKeys.PixelAspectRatio, (1UL << 32) | 1);
        type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u); // Progressive
        return type;
    }

    /// Adds a frame `time` into the movie from BGRA pixels, `pitch` bytes per row.
    public void Add(TimeSpan time, nint pixels, int pitch)
    {
        if (pending != null && time.Ticks <= pending.SampleTime) return;
        var rowBytes = width * 4;
        var buffer = MediaFactory.MFCreateMemoryBuffer(rowBytes * height);
        buffer.Lock(out var destination, out _, out _);
        unsafe
        {
            for (var row = 0; row < height; row++)
                Buffer.MemoryCopy((void*)(pixels + row * pitch), (void*)(destination + row * rowBytes), rowBytes, rowBytes);
        }
        buffer.Unlock();
        buffer.CurrentLength = rowBytes * height;
        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        buffer.Dispose();
        sample.SampleTime = time.Ticks;
        WritePending(until: time.Ticks);
        pending = sample;
    }

    /// Writes the last frame, lasting until `end` (at least a frame), and closes the movie.
    public void Finish(TimeSpan end)
    {
        if (pending != null) WritePending(until: Math.Max(end.Ticks, pending.SampleTime + TimeSpan.TicksPerSecond / 60));
        writer.Finalize();
        writer.Dispose();
        bytes?.Dispose();
    }

    private void WritePending(long until)
    {
        if (pending == null) return;
        pending.SampleDuration = until - pending.SampleTime;
        writer.WriteSample(stream, pending);
        pending.Dispose();
        pending = null;
    }

    public void Dispose()
    {
        pending?.Dispose();
        writer.Dispose();
        bytes?.Dispose();
    }
}

class EmptyRecording(Exception? cause = null) : Exception("Nothing was recorded.", cause);
