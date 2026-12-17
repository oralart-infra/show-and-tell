using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace ShowAndTell;

/// History arrows, marker colour and size, Copy, and Copy & Open for each app, under the screenshot.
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

    public void Show(MarkerStyle style, HistoryPosition history, Action<MarkerStyle> restyle)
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
        row.Children.Add(Button("\uE8C8", "Copy", "Copy the annotated image (Ctrl+C)", null, actions.Copy));
        foreach (var target in new[] { SendTarget.T3Code, SendTarget.Slack })
        {
            row.Children.Add(new Border { Width = 6 });
            row.Children.Add(Button(null, $"Copy & Open {target.Title}",
                $"Copy the annotated image and switch to {target.Title} to paste it with Ctrl+V ({target.Shortcut})",
                target.Tint, () => actions.Send(target)));
        }
        Child = row;
    }

    private static SoftButton Button(string? icon, string title, string tooltip, Color? tint, Action click)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        var foreground = tint != null ? Brushes.White : Theme.Text;
        if (icon != null) label.Children.Add(new TextBlock { Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 14, Foreground = foreground, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        label.Children.Add(new TextBlock
        {
            Text = title, FontSize = 14, Foreground = foreground, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = tint != null ? FontWeights.SemiBold : FontWeights.Normal,
        });
        return new SoftButton(label, click, tooltip, tint, resting: 0.07)
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(14, 0, 14, 0), Height = 36,
        };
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
