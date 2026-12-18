using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using ApiInformation = Windows.Foundation.Metadata.ApiInformation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ShowAndTell;

/// Captures one display with the pointer and without Show & Tell's own windows (they're excluded from capture), handing
/// each frame's BGRA pixels to `frame` on a capture thread. Windows only sends a frame when something on screen changed,
/// so frames are uneven and a still screen costs next to nothing.
sealed class DisplayCapture
{
    public delegate void FrameHandler(TimeSpan time, nint pixels, int pitch);

    private readonly ID3D11Device device;
    private readonly ID3D11DeviceContext context;
    private readonly ID3D11Texture2D staging;
    private readonly GraphicsCaptureItem item;
    private readonly Direct3D11CaptureFramePool pool;
    private readonly GraphicsCaptureSession session;
    private readonly FrameHandler frame;
    private readonly object gate = new();
    private bool stopped;

    /// Frames no closer together than this, where Windows can limit them.
    public DisplayCapture(ScreenArea display, TimeSpan interval, FrameHandler frame)
    {
        this.frame = frame;
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, null, out var created).CheckError();
        device = created!;
        context = device.ImmediateContext;
        item = Interop.CaptureItem(display.Monitor);
        Width = item.Size.Width;
        Height = item.Size.Height;
        staging = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)Width, Height = (uint)Height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
        // Frames arrive on a capture thread, not the UI's.
        pool = Direct3D11CaptureFramePool.CreateFreeThreaded(Interop.WinRTDevice(device), DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        pool.FrameArrived += (sender, _) => Arrived(sender);
        session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = true;
        // Without the yellow border round the screen, where Windows allows it.
        try { session.IsBorderRequired = false; } catch (Exception error) when (error is COMException or UnauthorizedAccessException) { }
        if (ApiInformation.IsPropertyPresent(typeof(GraphicsCaptureSession).FullName, nameof(GraphicsCaptureSession.MinUpdateInterval)))
            session.MinUpdateInterval = interval;
    }

    public int Width { get; }
    public int Height { get; }
    /// Something went wrong on the capture thread; no more frames are handed on.
    public Exception? Failure { get; private set; }
    /// Called once, on the capture thread, when `Failure` is set.
    public event Action<Exception>? Failed;

    /// The same clock as frame times.
    public static TimeSpan Now => Stopwatch.GetElapsedTime(0);

    public void Start() => session.StartCapture();

    /// Stops capturing. No frame is handed on after this returns.
    public void Stop()
    {
        lock (gate)
        {
            if (stopped) return;
            stopped = true;
            session.Dispose();
            pool.Dispose();
            staging.Dispose();
            context.Dispose();
            device.Dispose();
        }
    }

    /// Copies a frame out of the pool and hands it on. A failure stops this capture rather than the app.
    private void Arrived(Direct3D11CaptureFramePool sender)
    {
        Exception? failed = null;
        lock (gate)
        {
            if (stopped || Failure != null) return;
            using var captured = sender.TryGetNextFrame();
            if (captured == null) return;
            // A display that changed resolution partway keeps the frames from before.
            if (captured.ContentSize.Width != Width || captured.ContentSize.Height != Height) return;
            try
            {
                using (var texture = Interop.Texture(captured.Surface)) context.CopyResource(staging, texture);
                var mapped = context.Map(staging, 0, MapMode.Read);
                try
                {
                    frame(captured.SystemRelativeTime, mapped.DataPointer, (int)mapped.RowPitch);
                }
                finally
                {
                    context.Unmap(staging, 0);
                }
            }
            catch (Exception error)
            {
                Failure = failed = error;
            }
        }
        if (failed != null) Failed?.Invoke(failed);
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
