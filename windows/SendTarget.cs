using System.Windows.Media;

namespace ShowAndTell;

/// An app the copied image is pasted into.
/// `ProcessPrefix` is the start of its process name ("T3 Code (Beta)" is also T3 Code). The message box is found by
/// its web page class and the start of its accessible name.
record SendTarget(string Title, string ProcessPrefix, string BoxClass, string BoxName, Color Tint, string Shortcut)
{
    public static readonly SendTarget T3Code =
        new("T3 Code", "T3 Code", "composer-tiptap", "", Color.FromRgb(0x1D, 0x4E, 0xD8), "Ctrl+Enter");

    /// A thread's reply box has the same class but isn't named "Message …".
    public static readonly SendTarget Slack =
        new("Slack", "slack", "ql-editor", "Message", Color.FromRgb(0x61, 0x1F, 0x69), "Ctrl+Shift+Enter");
}
