using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ShowAndTell;

/// Runs one capture: grab the front window, annotate it in place, then save, copy or send it.
class Coordinator : IOverlayActions
{
    public static readonly Coordinator Shared = new();

    private OverlayWindow? overlay;
    private ScreenArea? screen;
    /// The new capture the overlay opened with, kept while stepping through Recent so . can come back to it,
    /// even though it isn't worth saving.
    private AnnotationSession? draft;
    /// A saved capture is being opened; recordings take a moment, and steps shouldn't overtake each other.
    private bool isOpening;
    private Recorder? recorder;

    /// A recording in progress: what's recording, its stop pill, what it stops itself at, and where it started.
    private record Recorder(ScreenRecorder Screen, RecordingPill Pill, System.Windows.Threading.DispatcherTimer Limit, ScreenArea Area,
                            Rect? Window, string AppName, string? WindowTitle);

    private Coordinator()
    {
    }

    public bool IsRecording => recorder != null;

    /// Captures the front window, or closes the open capture on a second press.
    public void ToggleCapture()
    {
        if (overlay != null)
        {
            Dismiss();
            return;
        }
        if (recorder != null || isOpening) return;
        if (WindowCapture.FrontWindow() is not { } front)
        {
            SystemSounds.Beep.Play();
            return;
        }
        Present(new AnnotationSession(front.Capture), front.Screen);
    }

    /// Starts recording the front window's screen, or stops and opens the recording to pick frames from.
    public void ToggleRecording()
    {
        if (recorder != null)
        {
            StopRecording();
            return;
        }
        if (overlay != null || isOpening) return;
        var (area, window, appName, title) = WindowCapture.FrontDisplay();
        // Up before recording starts; it's left out of the recording.
        var pill = new RecordingPill(area, StopRecording);
        pill.Show();
        ScreenRecorder screenRecorder;
        try
        {
            screenRecorder = ScreenRecorder.Start(area);
        }
        catch (Exception error)
        {
            pill.Close();
            AppPaths.LogError(error);
            CopiedToast.Show("Couldn't start recording", area, success: false);
            return;
        }
        var limit = new System.Windows.Threading.DispatcherTimer { Interval = ScreenRecorder.Limit };
        limit.Tick += (_, _) => StopRecording();
        limit.Start();
        recorder = new Recorder(screenRecorder, pill, limit, area, window, appName, title);
    }

    /// Opens the recording at its first frame, cropped to the window that was in front.
    private async void StopRecording()
    {
        if (TakeRecorder() is not { } stopping) return;
        isOpening = true;
        try
        {
            var clicks = await stopping.Screen.Stop();
            await Open(stopping.Screen.Path, clicks, stopping.Area, stopping.Window, stopping.AppName, stopping.WindowTitle, atEnd: false);
        }
        catch (Exception error)
        {
            AppPaths.LogError(error);
            File.Delete(stopping.Screen.Path);
            CopiedToast.Show("Couldn't open the recording", stopping.Area, success: false);
        }
        finally
        {
            isOpening = false;
        }
    }

    /// Opens the last 30 seconds of the front window's screen at the latest frame, to step back from what just happened.
    public async void Replay()
    {
        if (overlay != null || recorder != null || isOpening || !ReplayBuffer.Shared.IsOn)
        {
            SystemSounds.Beep.Play();
            return;
        }
        // The front window now, which the replay is cropped to.
        var (area, window, appName, title) = WindowCapture.FrontDisplay();
        isOpening = true;
        string? path = null;
        try
        {
            var saved = await ReplayBuffer.Shared.Save();
            path = saved.Path;
            await Open(saved.Path, saved.Clicks, saved.Display, saved.Display.Monitor == area.Monitor ? window : null, appName, title, atEnd: true);
        }
        catch (Exception error)
        {
            AppPaths.LogError(error);
            if (path != null) File.Delete(path);
            CopiedToast.Show("Couldn't replay the last 30 seconds", area, success: false);
        }
        finally
        {
            isOpening = false;
        }
    }

    /// Opens a temporary movie in the overlay, cropped to `window` (in the display's points), at its first or last frame.
    private async Task Open(string path, IReadOnlyList<Click> clicks, ScreenArea area, Rect? window, string appName, string? title, bool atEnd)
    {
        var recording = await Recording.Open(path, clicks, deletesFile: true);
        try
        {
            var time = atEnd ? recording.Times[^1] : recording.Times[0];
            var image = await recording.Image(time);
            var display = new CapturedWindow(image, area.Points, appName, title);
            if (overlay != null || recorder != null) throw new EmptyRecording();
            Present(new AnnotationSession(recording, display, window ?? new Rect(display.Frame.Size), [], time), area);
        }
        catch
        {
            recording.Dispose();
            throw;
        }
    }

    /// Ends the recording in progress without opening it, deleting its movie.
    private async Task CancelRecording()
    {
        if (TakeRecorder() is not { } stopping) return;
        try
        {
            await stopping.Screen.Stop();
        }
        catch (EmptyRecording)
        {
        }
        File.Delete(stopping.Screen.Path);
    }

    private Recorder? TakeRecorder()
    {
        if (recorder is not { } taken) return null;
        recorder = null;
        taken.Limit.Stop();
        taken.Pill.Close();
        return taken;
    }

    /// Opens a saved capture to change and copy again, on the screen with the pointer.
    public async void Reopen(SavedCapture saved)
    {
        if (overlay != null || recorder != null || isOpening) return;
        isOpening = true;
        try
        {
            var session = await CaptureStore.Restore(saved);
            if (overlay != null || recorder != null) session.Dispose();
            else Present(session, ScreenArea.WithPointer());
        }
        catch (Exception error)
        {
            AppPaths.LogError(error);
            SystemSounds.Beep.Play();
        }
        finally
        {
            isOpening = false;
        }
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

    /// Steps through Recent while annotating: +1 is older, −1 newer. The capture being left is saved first, as
    /// closing would.
    public async void Navigate(int step)
    {
        if (overlay == null || isOpening) return;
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
        AnnotationSession next;
        isOpening = true;
        try
        {
            // Decoding a recording's frames takes a moment.
            next = backToDraft ? draft! : await CaptureStore.Restore(captures[target]);
        }
        catch (Exception error)
        {
            AppPaths.LogError(error);
            SystemSounds.Beep.Play();
            return;
        }
        finally
        {
            isOpening = false;
        }
        // The overlay may have closed meanwhile.
        if (overlay == null || overlay.Session != session)
        {
            if (next != draft) next.Dispose();
            return;
        }
        // Save the one left behind (only if it changed) before showing the next, so Recent's count is right.
        if (saves) CaptureStore.Save(session, FeedbackImage.Render(session));
        Present(next, screen!);
        if (session != draft) session.Dispose();
    }

    /// Captures the screen with the overlay on it, then opens that screenshot in the overlay so Show & Tell's own UI
    /// can be marked up and sent as feedback. The capture being left is saved first, as closing would.
    public void CaptureOverlay()
    {
        if (overlay == null || isOpening) return;
        var session = overlay.Session;
        var area = screen!;
        var image = WindowCapture.CopyScreen(area.Bounds);
        AnnotationSession?[] left = [session, draft];
        draft = null;
        if (session.HasChanges && session.IsWorthSaving) CaptureStore.Save(session, FeedbackImage.Render(session));
        Present(new AnnotationSession(new CapturedWindow(image, area.Points, "Show & Tell", null)), area);
        Release(left);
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
        var left = CloseOverlay();
        var image = FeedbackImage.Render(session);
        // Saved before copying, so the markers and notes are kept in Recent even if the copy fails.
        CaptureStore.Save(session, image);
        Release(left);
        if (destination == Destination.Recent) return;
        if (!CopyToClipboard(image))
        {
            CopiedToast.Show("Couldn't copy: another app is using the clipboard. It's in Recent.", area, success: false);
            return;
        }
        Sounds.Play(Settings.Current.Sound);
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

    private void Dismiss() => Release(CloseOverlay());

    /// Closes the overlay, returning the captures it had open, to let go of once they're saved.
    private AnnotationSession?[] CloseOverlay()
    {
        AnnotationSession?[] open = [overlay?.Session, draft];
        overlay?.CloseForGood();
        overlay = null;
        draft = null;
        return open;
    }

    /// Closes recordings, deleting temporary ones that weren't kept.
    private static void Release(AnnotationSession?[] sessions)
    {
        foreach (var session in sessions.Distinct()) session?.Dispose();
    }

    /// After something unexpected: stops any recording and closes the overlay, so nothing is left covering the screen.
    public void Reset()
    {
        _ = CancelRecording();
        Dismiss();
    }

    /// Before quitting: a recording in progress is stopped and its movie deleted.
    public async Task Quit()
    {
        await CancelRecording();
        Dismiss();
    }
}
