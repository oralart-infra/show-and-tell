using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace ShowAndTell;

/// A small pill confirming a copy, low in the middle of the screen. It fades in, stays briefly and fades out;
/// it never takes focus or clicks, so it doesn't get in the way of pasting.
class CopiedToast : Window
{
    private static CopiedToast? shown;

    public static void Show(string message, ScreenArea screen, bool success = true)
    {
        shown?.Close();
        var toast = new CopiedToast(message, success);
        shown = toast;
        toast.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(toast).Handle;
            Native.SetWindowLong(handle, Native.GwlExStyle,
                Native.GetWindowLong(handle, Native.GwlExStyle) | Native.ExNoActivate | Native.ExTransparent | Native.ExToolWindow);
        };
        // Centred, a fifth of the way up the screen: above the taskbar, below where you're looking. Placed again when
        // its size changes, which it does once more after it moves to a screen with other scaling.
        void Place()
        {
            var handle = new WindowInteropHelper(toast).Handle;
            Native.GetWindowRect(handle, out var bounds);
            var area = screen.WorkArea;
            var width = bounds.Right - bounds.Left;
            var height = bounds.Bottom - bounds.Top;
            Native.SetWindowPos(handle, Native.HwndTopmost, area.X + (area.Width - width) / 2, area.Bottom - area.Height / 5 - height, 0, 0,
                Native.SwpNoSize | Native.SwpNoActivate);
        }
        toast.SizeChanged += (_, _) => Place();
        toast.Loaded += (_, _) =>
        {
            Place();
            // In and out as one animation: a second one on the same property would replace the first.
            var fade = new DoubleAnimationUsingKeyFrames
            {
                KeyFrames =
                {
                    new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.15))),
                    new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.55))),
                    new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.85))),
                },
            };
            fade.Completed += (_, _) => toast.Close();
            toast.BeginAnimation(OpacityProperty, fade);
        };
        toast.Show();
    }

    private CopiedToast(string message, bool success)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Opacity = 0;
        Closed += (_, _) => { if (shown == this) shown = null; };
        var icon = Theme.Icon(success ? "\uE73E" : "\uE7BA", 18);
        icon.Foreground = new SolidColorBrush(success ? Color.FromRgb(0x10, 0xA0, 0x50) : Color.FromRgb(0xD8, 0x8A, 0x00));
        icon.Margin = new Thickness(0, 0, 10, 0);
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(icon);
        label.Children.Add(new TextBlock { Text = message, FontSize = 16, Foreground = Theme.Text });
        Content = new Border
        {
            Child = label, Background = Theme.Surface, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(22), Padding = new Thickness(20, 11, 20, 11), Margin = new Thickness(16),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Direction = 270, Opacity = 0.3 },
        };
    }
}
