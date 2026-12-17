using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShowAndTell;

/// Recent captures. Clicking one reopens it in the overlay to change and copy again.
class HistoryWindow : Window
{
    private static HistoryWindow? shown;
    private readonly WrapPanel grid = new() { Margin = new Thickness(12) };

    public static void ShowOrActivate()
    {
        shown ??= new HistoryWindow();
        shown.Fill();
        shown.Show();
        shown.Activate();
    }

    private HistoryWindow()
    {
        Title = "Show & Tell History";
        Width = 780;
        Height = 560;
        Background = Theme.Surface;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(typeof(Program).Assembly.GetManifestResourceStream("AppIcon.ico")!);
        Content = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Closed += (_, _) => shown = null;
    }

    private void Fill()
    {
        grid.Children.Clear();
        if (CaptureStore.Captures.Count == 0)
        {
            grid.Children.Add(new TextBlock { Text = "No captures yet", Foreground = Theme.Secondary, FontSize = 16, Margin = new Thickness(20) });
            return;
        }
        foreach (var saved in CaptureStore.Captures) grid.Children.Add(Card(saved));
    }

    private UIElement Card(SavedCapture saved)
    {
        var thumbnail = new Image { Height = 150, Stretch = Stretch.Uniform };
        try
        {
            if (File.Exists(CaptureStore.ThumbnailOf(saved.Id))) thumbnail.Source = Images.Load(CaptureStore.ThumbnailOf(saved.Id));
        }
        catch (Exception error) when (error is NotSupportedException or FileFormatException or IOException)
        {
            // A damaged thumbnail leaves the card without a picture; the capture itself may still open.
        }
        RenderOptions.SetBitmapScalingMode(thumbnail, BitmapScalingMode.HighQuality);
        var stack = new StackPanel { Width = 220 };
        stack.Children.Add(new Border { Child = thumbnail, Background = Theme.Overlay(0.05), CornerRadius = new CornerRadius(10), Padding = new Thickness(6) });
        stack.Children.Add(new TextBlock
        {
            Text = saved.WindowTitle ?? saved.AppName, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = Theme.Text,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 2, 0),
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"{saved.AppName} · {saved.DisplayDate}", FontSize = 12, Foreground = Theme.Secondary,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 2, 2, 0),
        });

        var card = new SoftButton(stack, () => { Close(); Coordinator.Shared.Reopen(saved); }, "Open to change and copy again")
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(8), Margin = new Thickness(8), Cursor = Cursors.Hand,
        };
        var explorer = new MenuItem { Header = "Show in File Explorer" };
        explorer.Click += (_, _) => Process.Start("explorer.exe", $"\"{CaptureStore.FolderOf(saved.Id)}\"");
        var delete = new MenuItem { Header = "Delete" };
        delete.Click += (_, _) =>
        {
            CaptureStore.Delete(saved.Id);
            Fill();
        };
        card.ContextMenu = new ContextMenu { Items = { explorer, delete } };
        return card;
    }
}
