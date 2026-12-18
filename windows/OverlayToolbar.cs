using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace ShowAndTell;

/// History arrows, marker colour and size, Copy, and Copy & Open with a dropdown to choose the app, under the screenshot.
class OverlayToolbar : Border
{
    private readonly IOverlayActions actions;

    public OverlayToolbar(IOverlayActions actions)
    {
        this.actions = actions;
        // Room for the 36-point buttons inside the padding and border.
        Height = OverlayWindow.ToolbarHeight;
        CornerRadius = new CornerRadius(26);
        Padding = new Thickness(8);
        Background = Theme.Surface;
        BorderBrush = Theme.Border;
        BorderThickness = new Thickness(1);
        Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.35 };
    }

    /// The dropdown chevron, which the destination list opens above.
    public FrameworkElement? Chevron { get; private set; }

    public void Show(MarkerStyle style, HistoryPosition history, Action<MarkerStyle> restyle, Action chooseTarget)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (history.Count > 0)
        {
            row.Children.Add(Arrow("\uE76B", "Older capture (,)", history.HasOlder, () => actions.Navigate(1)));
            row.Children.Add(new TextBlock
            {
                Text = history.Index is { } index ? $"{index + 1} of {history.Count}" : "New",
                Foreground = Theme.Secondary, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0),
            });
            row.Children.Add(Arrow("\uE76C", "Newer capture (.)", history.HasNewer, () => actions.Navigate(-1)));
            row.Children.Add(Divider());
        }
        foreach (var tint in Enum.GetValues<Tint>())
        {
            var swatch = new Ellipse
            {
                Width = 18, Height = 18, Fill = new SolidColorBrush(MarkerStyle.ColorOf(tint)),
                Stroke = tint == style.Tint ? Theme.Text : null, StrokeThickness = 2,
            };
            row.Children.Add(new SoftButton(Padded(swatch, 4), () => restyle(style with { Tint = tint }), tint.ToString())
                { CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Center });
        }
        row.Children.Add(new Border { Width = 10 });
        foreach (var size in Enum.GetValues<MarkerSize>())
        {
            var dot = new Ellipse
            {
                Width = 14 * MarkerStyle.FactorOf(size), Height = 14 * MarkerStyle.FactorOf(size),
                Fill = size == style.Size ? new SolidColorBrush(style.Color) : Theme.Overlay(0.35),
            };
            var cell = new Grid { Width = 22, Height = 28 };
            cell.Children.Add(dot);
            row.Children.Add(new SoftButton(cell, () => restyle(style with { Size = size }), "Marker size (− +)")
                { CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center });
        }
        row.Children.Add(Divider());
        row.Children.Add(Button("\uE8C8", "Copy", $"Copy the annotated image{Hint(Settings.Current.Copy)}", actions.Copy));
        row.Children.Add(new Border { Width = 10 });
        row.Children.Add(SendControl(chooseTarget));
        row.Children.Add(Divider());
        row.Children.Add(IconButton("\uE722", "Capture this overlay", actions.CaptureOverlay));
        Child = row;
    }

    /// Copy & Open with the chosen app's icon, softly tinted in its colour, and a chevron to choose another.
    private UIElement SendControl(Action chooseTarget)
    {
        var target = SendTarget.Current;
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(AppIcon(target));
        label.Children.Add(new TextBlock
        {
            Text = $"Copy & Open {target.Title}", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var send = new SoftButton(label, () => actions.Send(target),
            $"Copy the annotated image and switch to {target.Title} to paste it with Ctrl+V{Hint(Settings.Current.Send)}")
            { Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(17, 0, 0, 17) };
        var chevron = Theme.Icon("\uE70D", 10);
        chevron.Foreground = Theme.Text;
        var choose = new SoftButton(new Border { Child = chevron, Width = 34, BorderBrush = Theme.Overlay(0.25), BorderThickness = new Thickness(1, 0, 0, 0), Margin = new Thickness(0, 8, 0, 8) },
            chooseTarget, "Change Copy & Open destination") { CornerRadius = new CornerRadius(0, 17, 17, 0) };
        chevron.HorizontalAlignment = HorizontalAlignment.Center;
        Chevron = choose;
        var split = new StackPanel { Orientation = Orientation.Horizontal };
        split.Children.Add(send);
        split.Children.Add(choose);
        return new Border
        {
            Child = split, Height = 36, CornerRadius = new CornerRadius(18), ClipToBounds = true,
            Background = Theme.Tinted(target.Tint, 0.23), BorderBrush = Theme.Tinted(target.Tint, 0.44), BorderThickness = new Thickness(1),
        };
    }

    /// A shortcut after a tooltip, if it has one.
    private static string Hint(KeyShortcut? shortcut) => shortcut == null ? "" : $" ({shortcut})";

    public static Image AppIcon(SendTarget target)
    {
        var icon = new Image { Source = target.IconImage, Width = 17, Height = 17, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        return icon;
    }

    /// The destinations, each tinted in its colour, with a tick by the chosen one.
    public static Border Dropdown(Action<SendTarget> choose)
    {
        var list = new StackPanel();
        foreach (var target in SendTarget.All)
        {
            var row = new DockPanel { Width = 130 };
            var tick = Theme.Icon("\uE73E", 11);
            tick.Foreground = Theme.Text;
            tick.Opacity = target == SendTarget.Current ? 1 : 0;
            DockPanel.SetDock(tick, Dock.Right);
            row.Children.Add(tick);
            row.Children.Add(AppIcon(target));
            row.Children.Add(new TextBlock { Text = target.Title, FontSize = 14, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center });
            // The tint sits under the button, which lightens it on hover.
            list.Children.Add(new Border
            {
                Background = Theme.Tinted(target.Tint, 0.18), CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 2, 0, 2),
                Child = new SoftButton(row, () => choose(target), $"Copy & Open {target.Title}")
                    { CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 7, 12, 7) },
            });
        }
        return new Border
        {
            Child = list, Padding = new Thickness(6), CornerRadius = new CornerRadius(20), Background = Theme.Surface,
            BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Direction = 270, Opacity = 0.3 },
        };
    }

    private static SoftButton Button(string icon, string title, string tooltip, Action click)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        var glyph = Theme.Icon(icon, 14);
        glyph.Foreground = Theme.Text;
        glyph.Margin = new Thickness(0, 0, 8, 0);
        label.Children.Add(glyph);
        label.Children.Add(new TextBlock { Text = title, FontSize = 14, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center });
        return new SoftButton(label, click, tooltip, resting: 0.07)
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(14, 0, 14, 0), Height = 36,
        };
    }

    private static SoftButton IconButton(string glyph, string tooltip, Action click)
    {
        var icon = Theme.Icon(glyph, 14);
        icon.Foreground = Theme.Text;
        return new SoftButton(Padded(icon, 8), click, tooltip) { CornerRadius = new CornerRadius(18), VerticalAlignment = VerticalAlignment.Center };
    }

    private static UIElement Arrow(string glyph, string tooltip, bool enabled, Action click)
    {
        var icon = Theme.Icon(glyph, 12);
        icon.Foreground = Theme.Text;
        var button = new SoftButton(Padded(icon, 8), click, tooltip) { CornerRadius = new CornerRadius(7), Opacity = enabled ? 1 : 0.3, VerticalAlignment = VerticalAlignment.Center };
        button.IsEnabled = enabled;
        button.IsHitTestVisible = enabled;
        return button;
    }

    private static Border Padded(UIElement child, double padding) => new() { Child = child, Padding = new Thickness(padding) };

    private static Border Divider() => new()
    {
        Width = 1, Height = 22, Background = Theme.Border, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
    };
}
