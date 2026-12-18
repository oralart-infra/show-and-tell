using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShowAndTell;

/// Shortcuts, keeping the last 30 seconds, opening at login, Copy & Open's app and the sound, like the Mac app's Settings.
/// One window, brought to the front if it's already open.
class SettingsWindow : Window
{
    private static SettingsWindow? shown;

    private readonly StackPanel content = new() { Margin = new Thickness(20) };

    public static void ShowOrActivate()
    {
        if (shown != null)
        {
            shown.Activate();
            return;
        }
        shown = new SettingsWindow();
        shown.Closed += (_, _) => shown = null;
        shown.Show();
        shown.Activate();
    }

    private SettingsWindow()
    {
        Title = "Show & Tell Settings";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
#pragma warning disable WPF0001 // The Windows 11 look for its controls, in light or dark mode.
        ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(typeof(SettingsWindow).Assembly.GetManifestResourceStream("AppIcon.ico")!);
        Content = content;
        Fill();
        Settings.Changed += Fill;
        Closed += (_, _) =>
        {
            Settings.Changed -= Fill;
            Hotkeys.Paused = false;
        };
    }

    /// Built again after every change, so everything shows the settings as they are.
    private void Fill()
    {
        var settings = Settings.Current;
        content.Children.Clear();
        content.Children.Add(Section(null,
            Row("Capture front window", Shortcut(ShortcutAction.Capture)),
            Row("Record screen", Shortcut(ShortcutAction.Record)),
            Row("Keep the last 30 seconds", Switch(settings.KeepsReplay, on => Settings.Update(current => current with { KeepsReplay = on })),
                "Records all the time, in memory only, so you can replay what just happened."),
            Row("Replay last 30 seconds", Shortcut(ShortcutAction.Replay, enabled: settings.KeepsReplay)),
            Row("Open at login", Switch(LoginItem.IsOn, on => LoginItem.IsOn = on)),
            Row("Copy & Open", Choice(SendTarget.All, SendTarget.Current, target => target.Title, target =>
            {
                SendTarget.Current = target;
                Fill();
            })),
            Row("Sound when copied", Choice(Enum.GetValues<SendSound>(), settings.Sound, Sounds.Title, sound =>
            {
                Settings.Update(current => current with { Sound = sound });
                Sounds.Play(sound);
            }))));
        content.Children.Add(Section("While annotating",
            Row($"Copy and open {SendTarget.Current.Title}", Shortcut(ShortcutAction.Send)),
            Row("Copy image", Shortcut(ShortcutAction.Copy)),
            Row("Close without saving", Shortcut(ShortcutAction.Discard))));
    }

    /// A rounded card of rows, with lines between them.
    private static UIElement Section(string? header, params UIElement[] rows)
    {
        var stack = new StackPanel();
        if (header != null)
            stack.Children.Add(new TextBlock { Text = header, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 16, 0, 8) });
        var list = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) list.Children.Add(new Border { Height = 1, Background = Theme.Overlay(0.08) });
            list.Children.Add(rows[i]);
        }
        stack.Children.Add(new Border
        {
            Child = list, CornerRadius = new CornerRadius(8), Background = Theme.Overlay(0.04), BorderBrush = Theme.Overlay(0.08),
            BorderThickness = new Thickness(1), Padding = new Thickness(16, 4, 16, 4),
        });
        return stack;
    }

    private static UIElement Row(string title, UIElement control, string? detail = null)
    {
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = title, FontSize = 14 });
        if (detail != null)
            labels.Children.Add(new TextBlock { Text = detail, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var row = new DockPanel { MinHeight = 48 };
        DockPanel.SetDock(control, Dock.Right);
        row.Children.Add(control);
        row.Children.Add(labels);
        return row;
    }

    private static CheckBox Switch(bool on, Action<bool> change)
    {
        var box = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        box.Click += (_, _) => change(box.IsChecked == true);
        return box;
    }

    private static ComboBox Choice<T>(IEnumerable<T> options, T selected, Func<T, string> title, Action<T> choose)
    {
        var box = new ComboBox { MinWidth = 160, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        foreach (var option in options) box.Items.Add(new ComboBoxItem { Content = title(option), Tag = option, IsSelected = Equals(option, selected) });
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem { Tag: T option }) choose(option);
        };
        return box;
    }

    /// A shortcut box: click it and type the new shortcut, Esc to stop, or clear it with ×.
    private static UIElement Shortcut(ShortcutAction action, bool enabled = true)
    {
        var shortcut = Settings.Current.ShortcutFor(action);
        var button = new Button { MinWidth = 150, VerticalAlignment = VerticalAlignment.Center, IsEnabled = enabled, Content = shortcut?.ToString() ?? "Record Shortcut" };
        var clear = new Button
        {
            Content = "✕", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsEnabled = enabled,
            Visibility = shortcut == null ? Visibility.Hidden : Visibility.Visible, ToolTip = "Clear shortcut",
        };
        clear.Click += (_, _) => Settings.Update(current => current.WithShortcut(action, null));
        var recording = false;
        button.Click += (_, _) =>
        {
            recording = true;
            button.Content = "Type shortcut…";
            // Global shortcuts set aside, so typing one isn't taken for using it.
            Hotkeys.Paused = true;
        };
        button.LostKeyboardFocus += (_, _) =>
        {
            if (!recording) return;
            recording = false;
            Hotkeys.Paused = false;
            button.Content = shortcut?.ToString() ?? "Record Shortcut";
        };
        button.PreviewKeyDown += (_, e) =>
        {
            if (!recording) return;
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            var modifiers = Keyboard.Modifiers;
            if (key == Key.Escape && modifiers == ModifierKeys.None)
            {
                Keyboard.ClearFocus();
                return;
            }
            // A plain or shifted key would stop that key typing, so a modifier is needed, apart from F1 to F24. Shortcuts
            // that work anywhere need Ctrl, Alt or Win, since Shift alone would stop a capital letter typing in every app.
            // They can also be the Menu key, which types nothing.
            var isGlobal = Hotkeys.Global.Contains(action);
            var needed = isGlobal ? ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows : ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows | ModifierKeys.Shift;
            if ((modifiers & needed) == 0 && key is not (>= Key.F1 and <= Key.F24) && !(isGlobal && key == Key.Apps)) return;
            var typed = new KeyShortcut(modifiers, key);
            recording = false;
            Hotkeys.Paused = false;
            Settings.Update(current => current.WithShortcut(action, typed));
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0) };
        row.Children.Add(button);
        row.Children.Add(clear);
        return row;
    }
}
