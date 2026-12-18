using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace ShowAndTell;

/// A key with modifiers, written like "Ctrl+Alt+Shift+R".
record KeyShortcut(ModifierKeys Modifiers, Key Key)
{
    private static readonly (ModifierKeys Modifier, string Name)[] Names =
        [(ModifierKeys.Control, "Ctrl"), (ModifierKeys.Alt, "Alt"), (ModifierKeys.Shift, "Shift"), (ModifierKeys.Windows, "Win")];

    public override string ToString() =>
        string.Concat(Names.Where(name => Modifiers.HasFlag(name.Modifier)).Select(name => name.Name + "+")) + KeyName(Key);

    public static KeyShortcut? Parse(string text)
    {
        var parts = text.Split('+');
        var modifiers = ModifierKeys.None;
        foreach (var part in parts[..^1])
        {
            if (Names.FirstOrDefault(name => name.Name == part) is not { Name: not null } match) return null;
            modifiers |= match.Modifier;
        }
        var key = Enum.GetValues<Key>().FirstOrDefault(key => KeyName(key) == parts[^1]);
        return key == Key.None ? null : new KeyShortcut(modifiers, key);
    }

    public bool Matches(Key key, ModifierKeys modifiers) => key == Key && modifiers == Modifiers;

    /// Digits and punctuation as they're printed on the key.
    private static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        Key.Return => "Enter",
        Key.Back => "Backspace",
        Key.Apps => "Menu",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemQuestion => "/",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\",
        Key.OemTilde => "`",
        _ => key.ToString(),
    };
}

/// The sound played when a capture is copied: SND01 "sine" by Yasuhiro Tsuchiya (https://snd.dev), used unmodified.
enum SendSound { Off, Button, Tap3, Tap4, Tap5 }

/// The actions with a shortcut: the first three anywhere, the rest while annotating.
enum ShortcutAction { Capture, Record, Replay, Send, Copy, Discard }

/// What can be changed in Settings, kept in settings.json. Shortcuts are null when cleared.
record Settings
{
    public KeyShortcut? Capture { get; init; } = new(ModifierKeys.Control | ModifierKeys.Shift, Key.D2);
    public KeyShortcut? Record { get; init; } = new(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.R);
    public KeyShortcut? Replay { get; init; } = new(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.L);
    // While annotating.
    public KeyShortcut? Send { get; init; } = new(ModifierKeys.Control, Key.Return);
    public KeyShortcut? Copy { get; init; } = new(ModifierKeys.Control, Key.C);
    public KeyShortcut? Discard { get; init; } = new(ModifierKeys.Control, Key.Back);
    /// Off by default, since it records all the time.
    public bool KeepsReplay { get; init; }
    public SendSound Sound { get; init; } = SendSound.Button;

    public KeyShortcut? ShortcutFor(ShortcutAction action) => action switch
    {
        ShortcutAction.Capture => Capture,
        ShortcutAction.Record => Record,
        ShortcutAction.Replay => Replay,
        ShortcutAction.Send => Send,
        ShortcutAction.Copy => Copy,
        _ => Discard,
    };

    /// With `action`'s shortcut changed, and taken from whichever other action had it, so one key never does two things.
    public Settings WithShortcut(ShortcutAction action, KeyShortcut? shortcut)
    {
        KeyShortcut? For(ShortcutAction other) => other == action ? shortcut : ShortcutFor(other) is var existing && existing == shortcut ? null : existing;
        return this with
        {
            Capture = For(ShortcutAction.Capture),
            Record = For(ShortcutAction.Record),
            Replay = For(ShortcutAction.Replay),
            Send = For(ShortcutAction.Send),
            Copy = For(ShortcutAction.Copy),
            Discard = For(ShortcutAction.Discard),
        };
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        // "Ctrl+Shift+2" rather than "Ctrl\u002BShift\u002B2".
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new ShortcutConverter(), new JsonStringEnumConverter() },
    };

    private static string File => AppPaths.File("settings.json");

    public static Settings Current { get; private set; } = Load();

    /// After a change is saved, on the UI thread.
    public static event Action? Changed;

    public static void Update(Func<Settings, Settings> change)
    {
        Current = change(Current);
        AppPaths.WriteAllText(File, JsonSerializer.Serialize(Current, Json));
        Changed?.Invoke();
    }

    private static Settings Load()
    {
        try
        {
            return System.IO.File.Exists(File) ? JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File), Json) ?? new() : new();
        }
        catch (JsonException)
        {
            // A damaged file starts again from the defaults.
            return new();
        }
    }

    private class ShortcutConverter : JsonConverter<KeyShortcut>
    {
        public override KeyShortcut? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            KeyShortcut.Parse(reader.GetString() ?? "");

        public override void Write(Utf8JsonWriter writer, KeyShortcut shortcut, JsonSerializerOptions options) =>
            writer.WriteStringValue(shortcut.ToString());
    }
}
