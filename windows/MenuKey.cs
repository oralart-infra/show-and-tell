using System.Runtime.InteropServices;
using System.Windows.Input;

namespace ShowAndTell;

/// Keeps a shortcut using the Menu key from also opening the right-click menu. Registering the shortcut only takes the
/// key's press, and apps open the menu when it's let go, so a low-level keyboard hook blocks that too.
/// The hook has a thread of its own, so typing never waits on Show & Tell's UI.
static class MenuKey
{
    private const int WhKeyboardLowLevel = 13, KeyDown = 0x100, KeyUp = 0x101, SystemKeyDown = 0x104, SystemKeyUp = 0x105;
    private const int VkApps = 0x5D;

    /// Kept in a field, so the hook isn't collected while Windows still calls it.
    private static readonly Native.HookProc Callback = OnKey;
    private static bool started;
    /// The modifiers of each shortcut registered with the Menu key.
    private static volatile HashSet<ModifierKeys> shortcuts = [];
    private static bool isDown, isShortcut;

    /// Called whenever shortcuts are registered. The hook starts the first time one uses the Menu key.
    public static void Use(HashSet<ModifierKeys> modifiers)
    {
        shortcuts = modifiers;
        if (started || modifiers.Count == 0) return;
        started = true;
        new Thread(() =>
        {
            Native.SetWindowsHookEx(WhKeyboardLowLevel, Callback, Native.GetModuleHandle(null), 0);
            // Windows calls the hook from this loop.
            while (Native.GetMessage(out _, 0, 0, 0) > 0) { }
        }) { IsBackground = true, Name = "Show & Tell Menu key" }.Start();
    }

    private static nint OnKey(int code, nint message, nint info)
    {
        // The key's code comes first in the info.
        if (code >= 0 && Marshal.ReadInt32(info) == VkApps)
        {
            switch ((int)message)
            {
                case KeyDown or SystemKeyDown when isDown:
                    // Repeats while it's held.
                    if (isShortcut) return 1;
                    break;
                case KeyDown or SystemKeyDown:
                    isDown = true;
                    // Passed on, for the registered shortcut to take.
                    isShortcut = shortcuts.Contains(HeldModifiers());
                    break;
                case KeyUp or SystemKeyUp:
                    isDown = false;
                    if (isShortcut) return 1;
                    break;
            }
        }
        return Native.CallNextHookEx(0, code, message, info);
    }

    private static ModifierKeys HeldModifiers()
    {
        static bool Held(int key) => Native.GetAsyncKeyState(key) < 0;
        return (Held(0x11) ? ModifierKeys.Control : 0) | (Held(0x12) ? ModifierKeys.Alt : 0) | (Held(0x10) ? ModifierKeys.Shift : 0)
            | (Held(0x5B) || Held(0x5C) ? ModifierKeys.Windows : 0);
    }
}
