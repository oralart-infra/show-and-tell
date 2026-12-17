using System.Runtime.InteropServices;

namespace ShowAndTell;

/// The Win32 calls .NET has no wrapper for.
static partial class Native
{
    public const int WmHotKey = 0x0312;
    public const uint ModControl = 0x2, ModShift = 0x4, ModNoRepeat = 0x4000;
    public const int SwRestore = 9;
    public const int DwmExtendedFrameBounds = 9;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    public delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(nint window, [Out] char[] name, int capacity);

    /// The window's bounds in pixels, without the invisible resize border GetWindowRect includes.
    [DllImport("dwmapi.dll", PreserveSig = false)]
    public static extern void DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);
}
