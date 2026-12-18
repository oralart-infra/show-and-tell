using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ShowAndTell;

/// The Win32 calls .NET has no wrapper for.
static class Native
{
    public const int WmHotKey = 0x0312;
    public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;
    public const int SwRestore = 9;
    public const int DwmExtendedFrameBounds = 9, DwmCloaked = 14;
    public const int GwlExStyle = -20;
    public const int ExTransparent = 0x20, ExToolWindow = 0x80, ExNoActivate = 0x08000000;
    public const uint SwpNoSize = 0x1, SwpNoActivate = 0x10;
    public static readonly nint HwndTopmost = -1;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }

    public delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(nint window, int id);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    public static extern bool IsZoomed(nint window);

    /// Whether the window is snapped to part of the screen.
    [DllImport("user32.dll")]
    public static extern bool IsWindowArranged(nint window);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, [Out] char[] name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, [Out] char[] text, int capacity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static extern nint GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static extern nint SetWindowLong(nint window, int index, nint value);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    [DllImport("dwmapi.dll", PreserveSig = false)]
    public static extern void DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);

    [DllImport("dwmapi.dll", PreserveSig = false)]
    public static extern void DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    /// The window's process, or null if the window or its process has gone since it was found.
    public static Process? ProcessOf(nint window)
    {
        GetWindowThreadProcessId(window, out var id);
        if (id == 0) return null;
        try
        {
            var process = Process.GetProcessById((int)id);
            // Reading the name now, so a process that ends straight after is found out here.
            _ = process.ProcessName;
            return process;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// Windows on other virtual desktops and suspended Store apps count as visible, but are cloaked.
    /// A window that has gone counts as cloaked.
    public static bool IsCloaked(nint window)
    {
        try
        {
            DwmGetWindowAttribute(window, DwmCloaked, out int cloaked, sizeof(int));
            return cloaked != 0;
        }
        // Failures come back as HRESULTs, which .NET turns into COMException or, for E_INVALIDARG, ArgumentException.
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public Point Point;
        public uint Private;
    }

    public delegate nint HookProc(int code, nint message, nint info);

    [DllImport("user32.dll")]
    public static extern int GetMessage(out Message message, nint window, uint first, uint last);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern nint SetWindowsHookEx(int type, HookProc callback, nint module, uint thread);

    [DllImport("user32.dll")]
    public static extern nint CallNextHookEx(nint hook, int code, nint message, nint info);

    [DllImport("kernel32.dll")]
    public static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int key);

    public static string ClassName(nint window)
    {
        var name = new char[256];
        return new string(name, 0, GetClassName(window, name, name.Length));
    }

    public static string WindowText(nint window)
    {
        var text = new char[512];
        return new string(text, 0, GetWindowText(window, text, text.Length));
    }
}
