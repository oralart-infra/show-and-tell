using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ShowAndTell;

/// Logs mouse presses and releases anywhere on screen while it's running, through a low-level mouse hook, so recordings
/// can draw them onto their frames. Clicks on Show & Tell's own windows, like the stop pill, are left out.
/// Made and stopped on the UI thread, whose message loop calls the hook.
sealed class ClickLog
{
    private const int WhMouseLowLevel = 14;
    private const int LeftDown = 0x201, LeftUp = 0x202, RightDown = 0x204, RightUp = 0x205, MiddleDown = 0x207, MiddleUp = 0x208,
                      ExtraDown = 0x20B, ExtraUp = 0x20C;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInfo
    {
        public Native.Point Point;
        public uint MouseData, Flags, Time;
        public nint ExtraInfo;
    }

    private delegate nint HookProc(int code, nint message, nint info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int type, HookProc callback, nint module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint info);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Native.Point point);

    [DllImport("kernel32.dll")]
    private static extern nint GetModuleHandle(string? name);

    /// A press in screen pixels, timed on the same clock as captured frames.
    private record Press(TimeSpan Time, Native.Point Point, ClickButton Button)
    {
        public (TimeSpan Time, Native.Point Point)? Release { get; set; }
    }

    private readonly List<Press> presses = [];
    /// The press each held button made, until it's let go.
    private readonly Dictionary<ClickButton, Press> held = [];
    /// Kept in a field, so the hook isn't collected while Windows still calls it.
    private readonly HookProc callback;
    private nint hook;

    public ClickLog()
    {
        callback = Log;
        hook = SetWindowsHookEx(WhMouseLowLevel, callback, GetModuleHandle(null), 0);
    }

    public void Stop()
    {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
    }

    /// The presses on a display from `start` on, in points from its top left and seconds after `start`.
    public IReadOnlyList<Click> Clicks(TimeSpan start, ScreenArea display)
    {
        double X(Native.Point point) => (point.X - display.Bounds.X) / display.Scale;
        double Y(Native.Point point) => (point.Y - display.Bounds.Y) / display.Scale;
        return
        [
            .. presses.Where(press => press.Time >= start && display.Bounds.Contains(press.Point.X, press.Point.Y)).Select(press => new Click(
                (press.Time - start).TotalSeconds, X(press.Point), Y(press.Point), press.Button,
                press.Release is { } release ? new ClickRelease((release.Time - start).TotalSeconds, X(release.Point), Y(release.Point)) : null)),
        ];
    }

    /// Notes the press or release and passes it on straight away: Windows drops a hook that takes too long.
    private nint Log(int code, nint message, nint info)
    {
        if (code >= 0)
        {
            var time = Stopwatch.GetElapsedTime(0);
            var point = Marshal.PtrToStructure<MouseInfo>(info).Point;
            switch ((int)message)
            {
                case LeftDown or RightDown or MiddleDown or ExtraDown when !IsOwnWindow(point):
                    var button = (int)message switch { LeftDown => ClickButton.Left, RightDown => ClickButton.Right, _ => ClickButton.Other };
                    var press = new Press(time, point, button);
                    presses.Add(press);
                    held[button] = press;
                    break;
                case LeftUp or RightUp or MiddleUp or ExtraUp:
                    var released = (int)message switch { LeftUp => ClickButton.Left, RightUp => ClickButton.Right, _ => ClickButton.Other };
                    if (held.Remove(released, out var pressed)) pressed.Release = (time, point);
                    break;
            }
        }
        return CallNextHookEx(hook, code, message, info);
    }

    private static bool IsOwnWindow(Native.Point point)
    {
        Native.GetWindowThreadProcessId(WindowFromPoint(point), out var process);
        return process == Environment.ProcessId;
    }
}
