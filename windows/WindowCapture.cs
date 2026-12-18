using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ShowAndTell;

/// A window's picture. `Frame` is where it was on screen, in points.
record CapturedWindow(BitmapSource Image, Rect Frame, string AppName, string? WindowTitle)
{
    public double PixelScale => Image.PixelWidth / Frame.Width;
}

/// A screen in pixels, its pixels per point (1.5 at 150% scaling), and its monitor handle.
record ScreenArea(Drawing.Rectangle Bounds, Drawing.Rectangle WorkArea, double Scale, nint Monitor)
{
    /// The whole screen in points.
    public Rect Points => new(Bounds.X / Scale, Bounds.Y / Scale, Bounds.Width / Scale, Bounds.Height / Scale);

    public static ScreenArea Of(nint window) => From(Forms.Screen.FromHandle(window));
    public static IEnumerable<ScreenArea> All() => Forms.Screen.AllScreens.Select(From);
    public static ScreenArea WithPointer() => From(Forms.Screen.FromPoint(Forms.Cursor.Position));

    private static ScreenArea From(Forms.Screen screen)
    {
        var monitor = Native.MonitorFromPoint(new Native.Point { X = screen.Bounds.X + 1, Y = screen.Bounds.Y + 1 }, 2);
        Marshal.ThrowExceptionForHR(Native.GetDpiForMonitor(monitor, 0, out var dpi, out _));
        return new ScreenArea(screen.Bounds, screen.WorkingArea, dpi / 96.0, monitor);
    }
}

static class WindowCapture
{
    /// The desktop and taskbar.
    private static readonly string[] ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    /// The front window as it looks on screen, and the screen it's on; null when there's no window open.
    public static (CapturedWindow Capture, ScreenArea Screen)? FrontWindow()
    {
        if (Find() is not { } window) return null;
        var screen = ScreenArea.Of(window);
        Native.Rect rect;
        try
        {
            Native.DwmGetWindowAttribute(window, Native.DwmExtendedFrameBounds, out rect, Marshal.SizeOf<Native.Rect>());
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            // It closed just now.
            return null;
        }
        // A window can reach past the edges of the screens.
        var frame = Drawing.Rectangle.Intersect(Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom),
                                                Forms.SystemInformation.VirtualScreen);
        // Windows 11 gives a window rounded corners and a 1-pixel see-through border unless it's maximized, snapped or
        // full screen. The border goes, and the desktop that shows through the corners is made clear.
        var floating = !Native.IsZoomed(window) && !Native.IsWindowArranged(window) && frame != screen.Bounds;
        if (floating) frame.Inflate(-1, -1);
        if (frame.Width < 1 || frame.Height < 1) return null;
        var image = CopyScreen(frame);
        if (floating) image = Rounded(image, 8 * screen.Scale - 1);
        var points = new Rect(frame.X / screen.Scale, frame.Y / screen.Scale, frame.Width / screen.Scale, frame.Height / screen.Scale);
        var title = Native.WindowText(window);
        return (new CapturedWindow(image, points, AppName(window), title.Length == 0 ? null : title), screen);
    }

    /// What a recording starts from: the display the front window is on (or the one with the pointer when there's no
    /// window), and the front window in that display's points, where the crop starts.
    public static (ScreenArea Screen, Rect? Window, string AppName, string? WindowTitle) FrontDisplay()
    {
        if (Find() is not { } window) return (ScreenArea.WithPointer(), null, "Screen", null);
        var screen = ScreenArea.Of(window);
        Rect? area = null;
        try
        {
            Native.DwmGetWindowAttribute(window, Native.DwmExtendedFrameBounds, out Native.Rect rect, Marshal.SizeOf<Native.Rect>());
            var pixels = Drawing.Rectangle.Intersect(Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom), screen.Bounds);
            if (pixels.Width > 0 && pixels.Height > 0)
                area = new Rect((pixels.X - screen.Bounds.X) / screen.Scale, (pixels.Y - screen.Bounds.Y) / screen.Scale,
                                pixels.Width / screen.Scale, pixels.Height / screen.Scale);
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            // It closed just now: the whole screen, then.
        }
        var title = Native.WindowText(window);
        return (screen, area, AppName(window), title.Length == 0 ? null : title);
    }

    /// The window in front, or when that's the taskbar (after using the tray menu), the next one behind it.
    private static nint? Find()
    {
        var front = Native.GetForegroundWindow();
        if (front != 0 && IsAppWindow(front)) return front;
        nint? found = null;
        Native.EnumWindows((window, _) =>
        {
            if (!IsAppWindow(window)) return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    private static bool IsAppWindow(nint window)
    {
        if (!Native.IsWindowVisible(window) || Native.IsIconic(window)) return false;
        // Some apps keep an invisible window of no size in front.
        if (!Native.GetWindowRect(window, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return false;
        if ((Native.GetWindowLong(window, Native.GwlExStyle) & (Native.ExToolWindow | Native.ExNoActivate)) != 0) return false;
        return !ShellClasses.Contains(Native.ClassName(window)) && !Native.IsCloaked(window);
    }

    private static string AppName(nint window)
    {
        using var process = Native.ProcessOf(window);
        if (process == null) return "";
        try
        {
            var description = process.MainModule?.FileVersionInfo.FileDescription;
            return string.IsNullOrWhiteSpace(description) ? process.ProcessName : description;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // An app running as administrator doesn't let others look at its files; one that just ended has none.
            return process.ProcessName;
        }
    }

    public static BitmapSource CopyScreen(Drawing.Rectangle area)
    {
        using var bitmap = new Drawing.Bitmap(area.Width, area.Height, Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(area.Location, Drawing.Point.Empty, area.Size);
        var data = bitmap.LockBits(new Drawing.Rectangle(Drawing.Point.Empty, area.Size), Drawing.Imaging.ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            var image = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * data.Height, data.Stride);
            image.Freeze();
            return image;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static BitmapSource Rounded(BitmapSource image, double radius)
    {
        var area = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
        return Images.Render(image.PixelWidth, image.PixelHeight, dc =>
        {
            dc.PushClip(new RectangleGeometry(area, radius, radius));
            dc.DrawImage(image, area);
        });
    }
}

static class Images
{
    /// Draws a picture in pixels.
    public static BitmapSource Render(int width, int height, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        return Render(width, height, visual);
    }

    public static BitmapSource Render(int width, int height, params Visual[] visuals)
    {
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        foreach (var visual in visuals) target.Render(visual);
        target.Freeze();
        return target;
    }

    public static byte[] Png(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// Loads the whole file now, so it isn't kept open.
    public static BitmapSource Load(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
