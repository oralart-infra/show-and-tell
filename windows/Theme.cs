using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace ShowAndTell;

/// Colours matching Windows' light or dark app mode.
static class Theme
{
    public static bool IsDark =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    public static Color SurfaceColor => IsDark ? Color.FromRgb(0x2B, 0x2B, 0x2B) : Color.FromRgb(0xF9, 0xF9, 0xF9);
    public static Brush Surface => new SolidColorBrush(SurfaceColor);
    public static Brush Text => Grey(IsDark ? (byte)0xF2 : (byte)0x1B);
    public static Brush Secondary => Grey(IsDark ? (byte)0xA0 : (byte)0x70);
    public static Brush Border => Overlay(0.15);

    /// A faint layer over the surface, for buttons and hovering.
    public static Brush Overlay(double opacity) => new SolidColorBrush(IsDark ? Colors.White : Colors.Black) { Opacity = opacity };

    /// The surface with `amount` of `tint` mixed in, for the Copy & Open button's soft colour.
    public static Brush Tinted(Color tint, double amount)
    {
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * amount);
        var surface = SurfaceColor;
        return new SolidColorBrush(Color.FromRgb(Mix(surface.R, tint.R), Mix(surface.G, tint.G), Mix(surface.B, tint.B)));
    }

    private static SolidColorBrush Grey(byte value) => new(Color.FromRgb(value, value, value));

    public static TextBlock Icon(string glyph, double size) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = size, VerticalAlignment = VerticalAlignment.Center,
    };
}

/// A rounded button that lightens on hover. It never takes the keyboard, which stays with the markers and notes.
class SoftButton : Border
{
    private readonly Color? tint;
    private readonly double resting;

    /// Filled with `tint`, or a faint grey of `resting` opacity.
    public SoftButton(UIElement content, Action click, string tooltip, Color? tint = null, double resting = 0)
    {
        this.tint = tint;
        this.resting = resting;
        Child = content;
        ToolTip = tooltip;
        Cursor = Cursors.Arrow;
        MouseEnter += (_, _) => Fill();
        MouseLeave += (_, _) => Fill();
        MouseLeftButtonDown += (_, e) => { e.Handled = true; Opacity = 0.75; CaptureMouse(); };
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!IsMouseCaptured) return;
            Opacity = 1;
            ReleaseMouseCapture();
            if (new Rect(RenderSize).Contains(e.GetPosition(this))) click();
        };
        Fill();
    }

    private void Fill()
    {
        if (tint is { } color)
        {
            var lift = IsMouseOver ? 0.12f : 0;
            Background = new SolidColorBrush(Color.FromRgb(Lift(color.R), Lift(color.G), Lift(color.B)));
            byte Lift(byte value) => (byte)(value + (255 - value) * lift);
        }
        else
        {
            Background = Theme.Overlay(IsMouseOver ? resting + 0.08 : resting);
        }
    }
}
