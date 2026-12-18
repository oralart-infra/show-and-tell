using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ShowAndTell;

/// Logs mouse presses and releases anywhere on screen while it's running, through a low-level mouse hook, so recordings
/// can draw them onto their frames. Clicks on Show & Tell's own windows, like the stop pill, are left out.
/// The hook has a thread of its own, so the pointer never waits on Show & Tell's UI.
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

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public Native.Point Point;
        public uint Private;
    }

    private delegate nint HookProc(int code, nint message, nint info);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Message message, nint window, uint first, uint last);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint thread, uint message, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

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
    private uint thread;
    /// Presses older than this are forgotten, so an always-on log stays small. Null keeps them all.
    private readonly TimeSpan? keeps;

    public ClickLog(TimeSpan? keeps = null)
    {
        this.keeps = keeps;
        callback = Log;
        using var ready = new ManualResetEventSlim();
        new Thread(() =>
        {
            thread = GetCurrentThreadId();
            hook = SetWindowsHookEx(WhMouseLowLevel, callback, GetModuleHandle(null), 0);
            ready.Set();
            // Windows calls the hook from this loop, until Stop ends it.
            while (GetMessage(out _, 0, 0, 0) > 0) { }
            UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "Show & Tell clicks" }.Start();
        ready.Wait();
    }

    public void Stop() => PostThreadMessage(thread, 0x12 /* WM_QUIT */, 0, 0);

    /// The presses on a display from `start` on, in points from its top left and seconds after `start`.
    public IReadOnlyList<Click> Clicks(TimeSpan start, ScreenArea display)
    {
        double X(Native.Point point) => (point.X - display.Bounds.X) / display.Scale;
        double Y(Native.Point point) => (point.Y - display.Bounds.Y) / display.Scale;
        lock (presses)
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
            lock (presses)
            switch ((int)message)
            {
                case LeftDown or RightDown or MiddleDown or ExtraDown when !IsOwnWindow(point):
                    var button = (int)message switch { LeftDown => ClickButton.Left, RightDown => ClickButton.Right, _ => ClickButton.Other };
                    // Forgotten only while no button is held, so a held press keeps its place.
                    if (keeps is { } kept && held.Count == 0) presses.RemoveAll(old => time - old.Time > kept);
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
