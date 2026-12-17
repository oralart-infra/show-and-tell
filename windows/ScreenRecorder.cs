using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ShowAndTell;

/// Records one display to an H.264 movie, with the pointer and without Show & Tell's own windows (they're excluded from
/// capture), so the stop pill never shows up in it. Windows only sends a frame when something on screen changed, so
/// frames are uneven and a still screen costs next to nothing. Clicks are logged alongside, to be drawn on the frames.
sealed class ScreenRecorder
{
    /// Longest recording; it stops by itself after this.
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly ID3D11Device device;
    private readonly ID3D11DeviceContext context;
    private readonly ID3D11Texture2D staging;
    private readonly Direct3D11CaptureFramePool pool;
    private readonly GraphicsCaptureSession session;
    private readonly VideoWriter writer;
    private readonly ClickLog clicks;
    private readonly Windows.Graphics.SizeInt32 size;
    private readonly ScreenArea display;
    private readonly object gate = new();
    /// When the movie's first frame was taken, on the clock frames and clicks are timed by. Movie times count from it.
    private TimeSpan? start;
    private bool stopped;
    /// Something went wrong on the capture thread, to be reported when recording stops.
    private Exception? failure;

    public string Path { get; }

    private ScreenRecorder(ScreenArea display, string path)
    {
        Path = path;
        this.display = display;
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, null, out var created).CheckError();
        device = created!;
        context = device.ImmediateContext;
        var item = Interop.CaptureItem(display.Monitor);
        size = item.Size;
        staging = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)size.Width, Height = (uint)size.Height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
        writer = new VideoWriter(path, size.Width, size.Height);
        // Frames arrive on a capture thread, not the UI's.
        pool = Direct3D11CaptureFramePool.CreateFreeThreaded(Interop.WinRTDevice(device), DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
        pool.FrameArrived += (sender, _) => Arrived(sender);
        session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = true;
        // Without the yellow border round the screen, where Windows allows it.
        try { session.IsBorderRequired = false; } catch (Exception error) when (error is COMException or UnauthorizedAccessException) { }
        clicks = new ClickLog();
        session.StartCapture();
    }

    /// Starts recording a display to a temporary movie.
    public static ScreenRecorder Start(ScreenArea display)
    {
        VideoWriter.Startup();
        return new ScreenRecorder(display, System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ShowAndTell-{Guid.NewGuid()}.mp4"));
    }

    /// Stops and finishes the movie. Clicks come back in points from the display's top left, timed from the movie's start.
    public async Task<IReadOnlyList<Click>> Stop()
    {
        var end = Interop.Now;
        lock (gate) stopped = true;
        clicks.Stop();
        session.Dispose();
        pool.Dispose();
        await Task.Run(() =>
        {
            lock (gate)
            {
                staging.Dispose();
                context.Dispose();
                device.Dispose();
                if (failure != null || start == null)
                {
                    writer.Dispose();
                    throw new EmptyRecording(failure);
                }
                writer.Finish(end - start.Value);
            }
        });
        return clicks.Clicks(start!.Value, display);
    }

    /// Copies a frame out of the pool and into the movie. A failure stops recording rather than the app.
    private void Arrived(Direct3D11CaptureFramePool sender)
    {
        lock (gate)
        {
            using var frame = sender.TryGetNextFrame();
            if (stopped || failure != null || frame == null) return;
            // A display that changed resolution partway keeps the frames from before.
            if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height) return;
            try
            {
                start ??= frame.SystemRelativeTime;
                using (var texture = Interop.Texture(frame.Surface)) context.CopyResource(staging, texture);
                var mapped = context.Map(staging, 0, MapMode.Read);
                try
                {
                    writer.Add(frame.SystemRelativeTime - start.Value, mapped.DataPointer, (int)mapped.RowPitch);
                }
                finally
                {
                    context.Unmap(staging, 0);
                }
            }
            catch (Exception error)
            {
                failure = error;
            }
        }
    }

    /// The Windows Runtime and Direct3D handshakes that have no .NET wrapper.
    private static class Interop
    {
        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            nint CreateForWindow(nint window, ref Guid iid);
            nint CreateForMonitor(nint monitor, ref Guid iid);
        }

        [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDirect3DDxgiInterfaceAccess
        {
            nint GetInterface(ref Guid iid);
        }

        [DllImport("d3d11.dll", PreserveSig = false)]
        private static extern void CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

        /// The same clock as frame times, `SystemRelativeTime`.
        public static TimeSpan Now => Stopwatch.GetElapsedTime(0);

        public static GraphicsCaptureItem CaptureItem(nint monitor)
        {
            var interop = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem").AsInterface<IGraphicsCaptureItemInterop>();
            // IGraphicsCaptureItem's: the projected class's own GUID isn't an interface Windows knows.
            var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            var pointer = interop.CreateForMonitor(monitor, ref iid);
            try
            {
                return GraphicsCaptureItem.FromAbi(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }

        public static IDirect3DDevice WinRTDevice(ID3D11Device device)
        {
            using var dxgi = device.QueryInterface<IDXGIDevice>();
            CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var pointer);
            try
            {
                return MarshalInterface<IDirect3DDevice>.FromAbi(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }

        public static ID3D11Texture2D Texture(IDirect3DSurface surface)
        {
            var iid = typeof(ID3D11Texture2D).GUID;
            return new ID3D11Texture2D(surface.As<IDirect3DDxgiInterfaceAccess>().GetInterface(ref iid));
        }
    }
}

/// Writes frames to an H.264 movie as they come, each lasting until the next.
sealed class VideoWriter : IDisposable
{
    private static readonly Guid H264 = new("34363248-0000-0010-8000-00AA00389B71");
    private static bool started;

    private readonly IMFSinkWriter writer;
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

    public VideoWriter(string path, int width, int height)
    {
        this.width = width;
        this.height = height;
        using var attributes = MediaFactory.MFCreateAttributes(2);
        attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        // No reordered frames, so each frame is decoded from the ones before it.
        attributes.Set(SinkWriterAttributeKeys.LowLatency, 1u);
        writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attributes);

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
    }
}

class EmptyRecording(Exception? cause = null) : Exception("Nothing was recorded.", cause);
