using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ShowAndTell;

/// Runs one capture: grab the front window, annotate it in place, then save, copy or send it.
class Coordinator : IOverlayActions
{
    // Before `Shared`: static fields are set in order, and the constructor loads the sound.
    private static readonly SoundPlayer Sound = new(typeof(Coordinator).Assembly.GetManifestResourceStream("button.wav"));

    public static readonly Coordinator Shared = new();

    private OverlayWindow? overlay;
    private ScreenArea? screen;
    /// The new capture the overlay opened with, kept while stepping through Recent so . can come back to it,
    /// even though it isn't worth saving.
    private AnnotationSession? draft;

    private Coordinator() => Sound.Load();

    /// Captures the front window, or closes the open capture on a second press.
    public void ToggleCapture()
    {
        if (overlay != null)
        {
            Dismiss();
            return;
        }
        if (WindowCapture.FrontWindow() is not { } front)
        {
            SystemSounds.Beep.Play();
            return;
        }
        Present(new AnnotationSession(front.Capture), front.Screen);
    }

    /// Opens a saved capture to change and copy again, on the screen with the pointer.
    public void Reopen(SavedCapture saved)
    {
        if (overlay != null) return;
        Present(CaptureStore.Restore(saved), ScreenArea.WithPointer());
    }

    private void Present(AnnotationSession session, ScreenArea area)
    {
        if (overlay == null)
        {
            screen = area;
            // The desktop as it is now, blurred behind the screenshot.
            overlay = new OverlayWindow(area, WindowCapture.CopyScreen(area.Bounds), this);
        }
        var captures = CaptureStore.Captures;
        var index = captures.FindIndex(capture => capture.Id == session.SavedId);
        overlay.Show(session, new HistoryPosition(index >= 0 ? index : null, captures.Count, draft != null));
    }

    public void Navigate(int step)
    {
        if (overlay == null) return;
        var session = overlay.Session;
        var captures = CaptureStore.Captures;
        // An unsaved capture sits just before the newest saved one.
        var current = captures.FindIndex(capture => capture.Id == session.SavedId);
        var target = current + step;
        var backToDraft = target == -1 && draft != null;
        if (!backToDraft && (target < 0 || target >= captures.Count)) return;
        var saves = session.HasChanges && session.IsWorthSaving;
        // Leaving the new capture: it goes into Recent if it's worth saving, otherwise it's kept here.
        if (session.SavedId == null) draft = saves ? null : session;
        var next = backToDraft ? draft! : CaptureStore.Restore(captures[target]);
        // Save the one left behind (only if it changed) before showing the next, so Recent's count is right.
        if (saves) CaptureStore.Save(session, FeedbackImage.Render(session));
        Present(next, screen!);
    }

    public void Finish() => Close(Destination.Recent);
    public void Copy() => Close(Destination.Clipboard);
    public void Send(SendTarget target) => Close(Destination.App, target);

    public void Discard() => Dismiss();

    /// Where a capture goes when the overlay closes. It's always kept in Recent as well.
    private enum Destination { Recent, Clipboard, App }

    private void Close(Destination destination, SendTarget? target = null)
    {
        if (overlay == null) return;
        var session = overlay.Session;
        var area = screen!;
        if (destination == Destination.Recent && !(session.HasChanges && session.IsWorthSaving))
        {
            Dismiss();
            return;
        }
        var window = target != null ? AppActivator.FindWindow(target) : null;
        // Close first so the overlay is gone the moment you press the button.
        Dismiss();
        var image = FeedbackImage.Render(session);
        // Saved before copying, so the markers and notes are kept in Recent even if the copy fails.
        CaptureStore.Save(session, image);
        if (destination == Destination.Recent) return;
        if (!CopyToClipboard(image))
        {
            CopiedToast.Show("Couldn't copy: another app is using the clipboard. It's in Recent.", area, success: false);
            return;
        }
        Sound.Play();
        if (target == null)
            CopiedToast.Show("Copied to clipboard", area);
        else if (window is { } found)
            SwitchTo(found, target, area);
        else
            CopiedToast.Show($"Copied, but {target.Title} isn't open", area, success: false);
    }

    /// Says what happened once the switch is done: the message is only "paste" when the cursor is in the message box.
    /// Async void, so anything unexpected reaches the app's error handler.
    private static async void SwitchTo(nint window, SendTarget target, ScreenArea area)
    {
        switch (await AppActivator.Activate(window, target))
        {
            case Activation.Focused:
                CopiedToast.Show("Copied — paste with Ctrl+V", area);
                break;
            case Activation.NoMessageBox:
                CopiedToast.Show($"Copied — click {target.Title}'s message box, then Ctrl+V", area);
                break;
            case Activation.NotInFront:
                CopiedToast.Show($"Copied, but {target.Title} didn't come to the front", area, success: false);
                break;
        }
    }

    /// As PNG, which keeps the transparent margin and is what Electron apps paste, and as a bitmap on white for
    /// apps that only take that. False when another app is holding the clipboard, even after WPF's retries.
    private static bool CopyToClipboard(BitmapSource image)
    {
        var data = new DataObject();
        data.SetData("PNG", new MemoryStream(Images.Png(image)));
        data.SetImage(Images.Render(image.PixelWidth, image.PixelHeight, dc =>
        {
            var area = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, area);
            dc.DrawImage(image, area);
        }));
        try
        {
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    private void Dismiss()
    {
        overlay?.CloseForGood();
        overlay = null;
        draft = null;
    }
}
