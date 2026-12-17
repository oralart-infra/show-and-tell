using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace ShowAndTell;

/// Switches to T3 Code or Slack for the user to paste the copied image.
static class AppActivator
{
    /// The app's frontmost window on this desktop; both are Electron apps, so it has Chromium's window class.
    public static nint? FindWindow(SendTarget target)
    {
        nint? found = null;
        Native.EnumWindows((window, _) =>
        {
            if (!Native.IsWindowVisible(window) || Native.ClassName(window) != "Chrome_WidgetWin_1" || Native.IsCloaked(window)) return true;
            using var process = Native.ProcessOf(window);
            if (process == null || !process.ProcessName.StartsWith(target.ProcessPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    /// The latest switch; a newer one stops it, so an old search can't move the cursor later.
    private static CancellationTokenSource? attempt;

    /// Brings the window to the front and puts the cursor in its message box, so Ctrl+V pastes there.
    public static Task<Activation> Activate(nint window, SendTarget target)
    {
        attempt?.Cancel();
        attempt = new CancellationTokenSource();
        var token = attempt.Token;
        if (Native.IsIconic(window)) Native.ShowWindow(window, Native.SwRestore);
        // Windows only lets an app take the foreground in some cases, such as just after the user pressed one of its keys.
        if (!Native.SetForegroundWindow(window)) return Task.FromResult(Activation.NotInFront);
        // UI Automation must be called off the UI thread.
        return Task.Run(() => FocusMessageBox(window, target, token));
    }

    /// Electron only builds its accessibility tree once something asks for it, so this tries for a few seconds.
    /// It gives up as soon as the window isn't in front, so the cursor is never moved in an app you've gone back to.
    private static Activation FocusMessageBox(nint window, SendTarget target, CancellationToken token)
    {
        var editable = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.IsKeyboardFocusableProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            if (token.IsCancellationRequested) return Activation.Cancelled;
            // Just after a switch, Windows can say no window is in front for a moment.
            var front = Native.GetForegroundWindow();
            if (front == 0)
            {
                Thread.Sleep(20);
                continue;
            }
            if (front != window) return Activation.NotInFront;
            try
            {
                foreach (AutomationElement box in AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants, editable))
                {
                    if (!box.Current.ClassName.Contains(target.BoxClass) || !box.Current.Name.StartsWith(target.BoxName)) continue;
                    // The search can take a moment; check again just before moving the cursor.
                    if (token.IsCancellationRequested) return Activation.Cancelled;
                    if (Native.GetForegroundWindow() != window) return Activation.NotInFront;
                    box.SetFocus();
                    return Activation.Focused;
                }
            }
            catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException)
            {
                // The page redrew while it was being searched, or the box stopped taking focus: look again.
            }
            Thread.Sleep(100);
        }
        return Activation.NoMessageBox;
    }
}

enum Activation { Focused, NoMessageBox, NotInFront, Cancelled }
