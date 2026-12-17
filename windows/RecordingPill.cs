using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ShowAndTell;

/// The floating stop button shown while recording, near the bottom of the recorded screen. It never takes focus, so
/// the app being recorded keeps its hover and pressed states, and it's left out of the recording.
class RecordingPill : Window
{
    private const uint ExcludeFromCapture = 0x11;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    private readonly ScreenArea screen;
    private readonly DispatcherTimer ticker;

    public RecordingPill(ScreenArea screen, Action stop)
    {
        this.screen = screen;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Show & Tell recording";

        var dot = new Ellipse { Width = 9, Height = 9, Fill = Red, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.8))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        var started = DateTime.Now;
        var timer = new TextBlock { Text = "0:00", FontSize = 14, Foreground = Theme.Text, MinWidth = 36, VerticalAlignment = VerticalAlignment.Center };
        // Digits of equal width, so the counting time doesn't jiggle.
        Typography.SetNumeralAlignment(timer, FontNumeralAlignment.Tabular);
        ticker = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal,
            (_, _) => timer.Text = $"{(DateTime.Now - started):m\\:ss}", Dispatcher);
        var square = new Rectangle { Width = 9, Height = 9, RadiusX = 1.5, RadiusY = 1.5, Fill = Brushes.White };
        var button = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Red, Child = square,
            // No tooltip: it would be a window of its own, and in the recording.
            Cursor = Cursors.Arrow,
        };
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            stop();
        };
        button.MouseLeftButtonDown += (_, e) => e.Handled = true;

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot);
        row.Children.Add(timer);
        row.Children.Add(button);
        Content = new Border
        {
            Child = row, Padding = new Thickness(14, 6, 6, 6), Margin = new Thickness(12), CornerRadius = new CornerRadius(19),
            Background = Theme.Surface, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.3 },
        };
        // Drag it out of the way by its background.
        MouseLeftButtonDown += (_, _) => DragMove();

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(handle, Native.GwlExStyle, Native.GetWindowLong(handle, Native.GwlExStyle) | Native.ExNoActivate | Native.ExToolWindow);
            if (!SetWindowDisplayAffinity(handle, ExcludeFromCapture))
                AppPaths.LogError(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "The recording pill can't be left out of recordings"));
        };
        Loaded += (_, _) => Place();
        Closed += (_, _) => ticker.Stop();
    }

    private static Brush Red => new SolidColorBrush(Color.FromRgb(235, 64, 52));

    /// Centred near the bottom of the screen, clear of the taskbar.
    private void Place()
    {
        var handle = new WindowInteropHelper(this).Handle;
        Native.GetWindowRect(handle, out var rect);
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        var area = screen.WorkArea;
        Native.SetWindowPos(handle, Native.HwndTopmost, area.X + (area.Width - width) / 2, area.Bottom - height - (int)(12 * screen.Scale), 0, 0,
                            Native.SwpNoSize | Native.SwpNoActivate);
    }
}
