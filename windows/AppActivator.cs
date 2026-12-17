using System.Diagnostics;
using System.Windows.Automation;

namespace ShowAndTell;

/// Switches to T3 Code or Slack for the user to paste the copied image.
static class AppActivator
{
    /// The app's frontmost window; both are Electron apps, so it has Chromium's window class.
    public static nint? FindWindow(SendTarget target)
    {
        nint? found = null;
        Native.EnumWindows((window, _) =>
        {
            if (!Native.IsWindowVisible(window) || Native.ClassName(window) != "Chrome_WidgetWin_1") return true;
            Native.GetWindowThreadProcessId(window, out var id);
            using var process = Process.GetProcessById((int)id);
            if (!process.ProcessName.StartsWith(target.ProcessPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    /// Brings the window to the front and puts the cursor in its message box, so Ctrl+V pastes there.
    public static Task Activate(nint window, SendTarget target)
    {
        if (Native.IsIconic(window)) Native.ShowWindow(window, Native.SwRestore);
        Native.SetForegroundWindow(window);
        // UI Automation must be called off the UI thread.
        return Task.Run(() => FocusMessageBox(window, target));
    }

    /// Electron only builds its accessibility tree once something asks for it, so this tries for a few seconds.
    private static void FocusMessageBox(nint window, SendTarget target)
    {
        var editable = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.IsKeyboardFocusableProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            // Moved on to another window meanwhile: leave the focus there.
            if (clock.Elapsed > TimeSpan.FromSeconds(0.5) && Native.GetForegroundWindow() != window) return;
            try
            {
                foreach (AutomationElement box in AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants, editable))
                {
                    if (!box.Current.ClassName.Contains(target.BoxClass) || !box.Current.Name.StartsWith(target.BoxName)) continue;
                    box.SetFocus();
                    return;
                }
            }
            catch (ElementNotAvailableException)
            {
                // The page redrew while it was being searched.
            }
            Thread.Sleep(100);
        }
    }
}
