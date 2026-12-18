using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ShowAndTell;

/// A tray app: Ctrl+Shift+2 captures the front window to annotate, Ctrl+Alt+Shift+R records the screen to pick frames
/// from, and with the last 30 seconds kept, Ctrl+Alt+Shift+L replays them. Shortcuts can be changed in Settings.
static class Program
{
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
            AppPaths.LogError(e.Exception);
            Coordinator.Shared.Reset();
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

        Hotkeys.Start(action =>
        {
            switch (action)
            {
                case ShortcutAction.Capture: Coordinator.Shared.ToggleCapture(); break;
                case ShortcutAction.Record: Coordinator.Shared.ToggleRecording(); break;
                case ShortcutAction.Replay: Coordinator.Shared.Replay(); break;
            }
        });
        // Another app may already have a shortcut: then it's still there in the tray menu, and can be changed in Settings.
        if (Hotkeys.TakenShortcuts.Select(shortcut => shortcut.ToString()).ToList() is [_, ..] taken)
        {
            tray.ShowBalloonTip(10_000, $"{string.Join(" and ", taken)} {(taken.Count > 1 ? "are" : "is")} taken",
                "Another app is using Show & Tell's shortcut. Use this icon's menu, or choose another in Settings.", Forms.ToolTipIcon.Warning);
        }
        ReplayBuffer.Shared.Restart();

        app.Run();
    }

    private static void FillMenu(Forms.ContextMenuStrip menu, System.Windows.Application app)
    {
        // Once the menu has gone, so the window behind it is in front again.
        EventHandler Later(Action action) => (_, _) => app.Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        menu.Items.Clear();
        menu.Items.Add(new Forms.ToolStripMenuItem("Capture Front Window", null, Later(Coordinator.Shared.ToggleCapture))
            { ShortcutKeyDisplayString = Hotkeys.Label(ShortcutAction.Capture) });
        menu.Items.Add(new Forms.ToolStripMenuItem(Coordinator.Shared.IsRecording ? "Stop Recording" : "Record Screen", null, Later(Coordinator.Shared.ToggleRecording))
            { ShortcutKeyDisplayString = Hotkeys.Label(ShortcutAction.Record) });
        menu.Items.Add(new Forms.ToolStripMenuItem("Replay Last 30 Seconds", null, Later(Coordinator.Shared.Replay))
            { ShortcutKeyDisplayString = Hotkeys.Label(ShortcutAction.Replay), Enabled = ReplayBuffer.Shared.IsOn });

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
        menu.Items.Add("Settings…", null, (_, _) => SettingsWindow.ShowOrActivate());
        menu.Items.Add("Quit Show && Tell", null, async (_, _) =>
        {
            await Coordinator.Shared.Quit();
            app.Shutdown();
        });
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
