using System.ComponentModel;
using System.Drawing.Imaging;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace ShowAndTell;

/// Test app for the risky parts: Ctrl+Shift+2 captures the front window, copies it and switches to
/// T3 Code; Ctrl+Shift+3 does the same for Slack.
static class Program
{
    [STAThread]
    static void Main()
    {
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };

        using var tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "Show & Tell",
            ContextMenuStrip = new Forms.ContextMenuStrip(),
            Visible = true,
        };
        tray.ContextMenuStrip.Items.Add("Quit", null, (_, _) => app.Shutdown());

        // A message-only window to receive the shortcut.
        using var receiver = new HwndSource(new HwndSourceParameters("Show & Tell") { ParentWindow = -3 });
        receiver.AddHook((nint _, int message, nint id, nint _, ref bool handled) =>
        {
            if (message == Native.WmHotKey)
            {
                handled = true;
                CaptureAndSend(id == 1 ? SendTarget.T3Code : SendTarget.Slack);
            }
            return 0;
        });
        foreach (var (id, key) in new[] { (1, '2'), (2, '3') })
        {
            if (!Native.RegisterHotKey(receiver.Handle, id, Native.ModControl | Native.ModShift | Native.ModNoRepeat, key))
                throw new Win32Exception();
        }

        Log.Write("Started");
        app.Run();
    }

    private static async void CaptureAndSend(SendTarget target)
    {
        try
        {
            using var image = WindowCapture.FrontWindow();
            var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            // Electron reads the PNG; the bitmap is for apps that don't.
            var data = new Forms.DataObject();
            data.SetData("PNG", false, png);
            data.SetImage(image);
            Forms.Clipboard.SetDataObject(data, copy: true);
            Log.Write($"Copied {image.Width}x{image.Height}");
            await AppActivator.Activate(target);
        }
        catch (Exception error)
        {
            Log.Write($"Failed: {error}");
        }
    }
}
