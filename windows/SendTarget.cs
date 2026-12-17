using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShowAndTell;

/// An app Copy & Open switches to, chosen from the dropdown beside the button and kept for next time.
/// `ProcessPrefix` is the start of its process name ("T3 Code (Beta)" is also T3 Code). The message box is found by
/// its web page class and the start of its accessible name.
record SendTarget(string Id, string Title, string ProcessPrefix, string BoxClass, string BoxName, Color Tint, string Icon, string? DarkIcon = null)
{
    /// Tints and icons are the Mac app's.
    public static readonly SendTarget T3Code =
        new("t3Code", "T3 Code", "T3 Code", "composer-tiptap", "", Color.FromRgb(0x52, 0x52, 0x5B), "T3Code.png", "T3CodeDark.png");

    /// A thread's reply box has the same class but isn't named "Message …".
    public static readonly SendTarget Slack =
        new("slack", "Slack", "slack", "ql-editor", "Message", Color.FromRgb(0x61, 0x1F, 0x69), "Slack.png");

    public static readonly SendTarget[] All = [T3Code, Slack];

    private static readonly string CurrentFile = Path.Combine(CaptureStore.AppFolder, "send-target.txt");

    public static SendTarget Current
    {
        get => File.Exists(CurrentFile) && All.FirstOrDefault(target => target.Id == File.ReadAllText(CurrentFile).Trim()) is { } saved ? saved : T3Code;
        set
        {
            Directory.CreateDirectory(CaptureStore.AppFolder);
            File.WriteAllText(CurrentFile, value.Id);
        }
    }

    public BitmapSource IconImage
    {
        get
        {
            var name = Theme.IsDark && DarkIcon != null ? DarkIcon : Icon;
            var image = BitmapFrame.Create(typeof(SendTarget).Assembly.GetManifestResourceStream(name)!);
            image.Freeze();
            return image;
        }
    }
}
