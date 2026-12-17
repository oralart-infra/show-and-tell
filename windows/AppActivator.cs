using System.Diagnostics;
using System.Windows.Automation;

namespace ShowAndTell;

/// Switches to T3 Code or Slack for the user to paste the copied image.
static class AppActivator
{
    /// Brings the app's window to the front and puts the cursor in its message box, so Ctrl+V pastes there.
    public static async Task Activate(SendTarget target)
    {
        var window = FrontmostWindow(target) ?? throw new InvalidOperationException($"{target.Title} has no open window.");
        if (Native.IsIconic(window)) Native.ShowWindow(window, Native.SwRestore);
        Log.Write($"SetForegroundWindow: {Native.SetForegroundWindow(window)}");
        // UI Automation must be called off the UI thread.
        await Task.Run(() => FocusMessageBox(window));
    }

    /// The app's frontmost window; both are Electron apps, so it has Chromium's window class.
    private static nint? FrontmostWindow(SendTarget target)
    {
        nint? found = null;
        Native.EnumWindows((window, _) =>
        {
            if (!Native.IsWindowVisible(window) || ClassName(window) != "Chrome_WidgetWin_1") return true;
            Native.GetWindowThreadProcessId(window, out var id);
            using var process = Process.GetProcessById((int)id);
            if (!process.ProcessName.StartsWith(target.ProcessPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    private static string ClassName(nint window)
    {
        var name = new char[256];
        return new string(name, 0, Native.GetClassName(window, name, name.Length));
    }

    /// Electron only builds its accessibility tree once something asks for it, so this tries for a few seconds.
    private static void FocusMessageBox(nint window)
    {
        var editable = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.IsKeyboardFocusableProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(4))
        {
            var boxes = AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants, editable);
            if (boxes.Count > 0)
            {
                foreach (AutomationElement box in boxes)
                    Log.Write($"Text box: \"{box.Current.Name}\" class \"{box.Current.ClassName}\" at {box.Current.BoundingRectangle}");
                // The message box comes last, after the conversation.
                var messageBox = boxes[boxes.Count - 1];
                messageBox.SetFocus();
                Thread.Sleep(100);
                Log.Write($"Focused after {clock.ElapsedMilliseconds} ms: {messageBox.Current.HasKeyboardFocus}");
                return;
            }
            Thread.Sleep(100);
        }
        Log.Write("No text box found in the window.");
    }
}
