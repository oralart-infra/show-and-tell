using System.Windows.Interop;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ShowAndTell;

/// A tray app: Ctrl+Shift+2 captures the front window to annotate.
static class Program
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// Whether Ctrl+Shift+2 is Show & Tell's, rather than another app's.
    private static bool hasShortcut;

    [STAThread]
    static void Main()
    {
        // One copy at a time; a second would fail to take the shortcut.
        using var single = new Mutex(true, "Show & Tell", out var isFirst);
        if (!isFirst) return;

        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        // Something unexpected: note it, and keep running rather than leave the screen covered.
        app.DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            File.AppendAllText(AppPaths.File("errors.txt"), $"{DateTime.Now:s} {e.Exception}\n\n");
            Coordinator.Shared.Discard();
        };

        using var tray = new Forms.NotifyIcon
        {
            Icon = new Drawing.Icon(typeof(Program).Assembly.GetManifestResourceStream("AppIcon.ico")!, Forms.SystemInformation.SmallIconSize),
            Text = "Show & Tell",
            ContextMenuStrip = new Forms.ContextMenuStrip(),
            Visible = true,
        };
        var menu = tray.ContextMenuStrip;
        menu.Opening += (_, _) => FillMenu(menu, app);
        FillMenu(menu, app);
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) HistoryWindow.ShowOrActivate();
        };

        // A message-only window to receive the shortcut.
        using var receiver = new HwndSource(new HwndSourceParameters("Show & Tell") { ParentWindow = -3 });
        receiver.AddHook((nint _, int message, nint _, nint _, ref bool handled) =>
        {
            if (message == Native.WmHotKey)
            {
                handled = true;
                Coordinator.Shared.ToggleCapture();
            }
            return 0;
        });
        // Another app may already have the shortcut: then capturing is still there in the tray menu.
        hasShortcut = Native.RegisterHotKey(receiver.Handle, 1, Native.ModControl | Native.ModShift | Native.ModNoRepeat, '2');
        if (!hasShortcut)
        {
            tray.ShowBalloonTip(10_000, "Ctrl+Shift+2 is taken",
                "Another app is using Show & Tell's shortcut. Capture from this icon's menu instead.", Forms.ToolTipIcon.Warning);
        }

        app.Run();
    }

    private static void FillMenu(Forms.ContextMenuStrip menu, System.Windows.Application app)
    {
        menu.Items.Clear();
        menu.Items.Add(new Forms.ToolStripMenuItem("Capture Front Window", null,
            // Once the menu has gone, so the window behind it is in front again.
            (_, _) => app.Dispatcher.BeginInvoke(Coordinator.Shared.ToggleCapture, System.Windows.Threading.DispatcherPriority.ApplicationIdle))
        { ShortcutKeyDisplayString = hasShortcut ? "Ctrl+Shift+2" : "Ctrl+Shift+2 is taken" });

        var recent = new Forms.ToolStripMenuItem("Recent");
        foreach (var saved in CaptureStore.Captures)
        {
            // Menus take & as the mark for the underlined shortcut letter; && shows one.
            recent.DropDownItems.Add(new Forms.ToolStripMenuItem($"{saved.AppName} — {saved.DisplayDate}".Replace("&", "&&"), Thumbnail(saved),
                (_, _) => Coordinator.Shared.Reopen(saved))
            { ImageScaling = Forms.ToolStripItemImageScaling.None });
        }
        if (CaptureStore.Captures.Count > 0) recent.DropDownItems.Add(new Forms.ToolStripSeparator());
        recent.DropDownItems.Add("Show All…", null, (_, _) => HistoryWindow.ShowOrActivate());
        menu.Items.Add(recent);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var exe = Environment.ProcessPath!;
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)!;
        var login = new Forms.ToolStripMenuItem("Open at Login") { Checked = key.GetValue("Show & Tell") is string path && path.Contains(exe) };
        login.Click += (_, _) =>
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)!;
            if (login.Checked) run.DeleteValue("Show & Tell", throwOnMissingValue: false);
            else run.SetValue("Show & Tell", $"\"{exe}\"");
        };
        menu.Items.Add(login);
        menu.Items.Add("Quit Show && Tell", null, (_, _) => app.Shutdown());
    }

    /// Shrunk to fit a row 32 pixels tall and at most 64 wide, keeping its shape. The row shows it at this size
    /// rather than squeezing it to an icon.
    private static Drawing.Image? Thumbnail(SavedCapture saved)
    {
        var path = CaptureStore.ThumbnailOf(saved.Id);
        if (!File.Exists(path)) return null;
        try
        {
            using var image = Drawing.Image.FromFile(path);
            var scale = Math.Min(32.0 / image.Height, 64.0 / image.Width);
            return new Drawing.Bitmap(image, Math.Max((int)(image.Width * scale), 1), Math.Max((int)(image.Height * scale), 1));
        }
        catch (OutOfMemoryException)
        {
            // GDI+'s way of saying the file isn't an image it can read: the row goes without a picture.
            return null;
        }
    }
}
