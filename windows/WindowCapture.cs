using System.Drawing;
using System.Runtime.InteropServices;

namespace ShowAndTell;

static class WindowCapture
{
    /// The front window as it looks on screen, copied from the screen's pixels.
    public static Bitmap FrontWindow()
    {
        var window = Native.GetForegroundWindow();
        if (window == 0) throw new InvalidOperationException("There's no front window.");
        Native.DwmGetWindowAttribute(window, Native.DwmExtendedFrameBounds, out var rect, Marshal.SizeOf<Native.Rect>());
        // A maximized window can reach past the edges of the screens.
        var frame = Rectangle.Intersect(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom),
                                        System.Windows.Forms.SystemInformation.VirtualScreen);
        var image = new Bitmap(frame.Width, frame.Height);
        using var graphics = Graphics.FromImage(image);
        graphics.CopyFromScreen(frame.Location, Point.Empty, frame.Size);
        return image;
    }
}
