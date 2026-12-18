using System.Windows.Input;
using System.Windows.Interop;

namespace ShowAndTell;

/// The global shortcuts from Settings: capture, record and replay. Registered again whenever Settings change, and
/// set aside while a new shortcut is being typed in Settings, so typing one doesn't set it off.
static class Hotkeys
{
    public static readonly ShortcutAction[] Global = [ShortcutAction.Capture, ShortcutAction.Record, ShortcutAction.Replay];

    /// A message-only window to receive them.
    private static readonly HwndSource Receiver = new(new HwndSourceParameters("Show & Tell") { ParentWindow = -3 });
    private static readonly HashSet<ShortcutAction> Taken = [];
    private static bool paused;

    /// Called with each shortcut pressed.
    public static void Start(Action<ShortcutAction> pressed)
    {
        Receiver.AddHook((nint _, int message, nint id, nint _, ref bool handled) =>
        {
            if (message != Native.WmHotKey) return 0;
            handled = true;
            pressed((ShortcutAction)(int)id);
            return 0;
        });
        Register();
        Settings.Changed += Register;
    }

    /// Set aside while a shortcut is being recorded in Settings.
    public static bool Paused
    {
        get => paused;
        set
        {
            if (paused == value) return;
            paused = value;
            Register();
        }
    }

    /// Shown beside its menu item: the shortcut, or that another app has it.
    public static string Label(ShortcutAction action) =>
        Settings.Current.ShortcutFor(action) is not { } shortcut ? "" : Taken.Contains(action) ? $"{shortcut} is taken" : shortcut.ToString();

    /// The shortcuts another app already has.
    public static IEnumerable<KeyShortcut> TakenShortcuts => Taken.Select(Settings.Current.ShortcutFor).OfType<KeyShortcut>();

    private static void Register()
    {
        Taken.Clear();
        HashSet<ModifierKeys> menuKey = [];
        foreach (var action in Global)
        {
            Native.UnregisterHotKey(Receiver.Handle, (int)action);
            // Replay only does something while the last 30 seconds are kept.
            if (paused || Settings.Current.ShortcutFor(action) is not { } shortcut || (action == ShortcutAction.Replay && !Settings.Current.KeepsReplay)) continue;
            var modifiers = (shortcut.Modifiers.HasFlag(ModifierKeys.Alt) ? Native.ModAlt : 0)
                | (shortcut.Modifiers.HasFlag(ModifierKeys.Control) ? Native.ModControl : 0)
                | (shortcut.Modifiers.HasFlag(ModifierKeys.Shift) ? Native.ModShift : 0)
                | (shortcut.Modifiers.HasFlag(ModifierKeys.Windows) ? Native.ModWin : 0);
            // MenuKey blocks the Menu key's repeats itself: with its release blocked, Windows could take every press for one.
            var isMenuKey = shortcut.Key == Key.Apps;
            if (!Native.RegisterHotKey(Receiver.Handle, (int)action, modifiers | (isMenuKey ? 0 : Native.ModNoRepeat), (uint)KeyInterop.VirtualKeyFromKey(shortcut.Key)))
                Taken.Add(action);
            else if (isMenuKey)
                menuKey.Add(shortcut.Modifiers);
        }
        MenuKey.Use(menuKey);
    }
}
