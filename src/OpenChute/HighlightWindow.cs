using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using OpenChute.Core;

namespace OpenChute;

internal sealed class HighlightWindow : Window
{
    private const uint NoActivateAndShow = 0x0010 | 0x0040;
    private readonly Window callout;
    private readonly TextBlock label = new()
    {
        Foreground = Brushes.White,
        FontSize = 13,
        FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 278
    };

    internal HighlightWindow()
    {
        ConfigureOverlay(this);
        Content = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(176, 67, 34)),
            BorderThickness = new Thickness(3),
            Background = new SolidColorBrush(Color.FromArgb(35, 255, 137, 84)),
            CornerRadius = new CornerRadius(4)
        };
        callout = new Window
        {
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(25, 59, 48)),
                Padding = new Thickness(8, 4, 8, 4),
                CornerRadius = new CornerRadius(4),
                Child = label
            }
        };
        ConfigureOverlay(callout);
        Closed += (_, _) => callout.Close();
    }

    private static void ConfigureOverlay(Window window)
    {
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        window.AllowsTransparency = true;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Topmost = true;
        window.Focusable = false;
        window.Background = Brushes.Transparent;
        window.SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(window).Handle;
            const int extendedStyle = -20;
            const int clickThrough = 0x20;
            const int noActivate = 0x08000000;
            const int toolWindow = 0x80;
            Native.SetWindowLong(handle, extendedStyle,
                Native.GetWindowLong(handle, extendedStyle) | clickThrough | noActivate | toolWindow);
        };
    }

    internal bool IsShowing => IsVisible || callout.IsVisible;

    internal void Position(PixelBounds window, FrameRectangle rect, string? caption = null)
    {
        int x = window.Left + window.Width * rect.X / 1000;
        int y = window.Top + window.Height * rect.Y / 1000;
        int width = Math.Max(1, window.Width * rect.Width / 1000);
        int height = Math.Max(1, window.Height * rect.Height / 1000);
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        if (!IsVisible)
            Show();
        Native.SetWindowPos(handle, -1, x, y, width, height, NoActivateAndShow);

        PlaceCallout(window, caption, x, y, height);
    }

    internal void Reply(PixelBounds window, string caption)
    {
        if (IsVisible)
            Hide();
        int inset = 16;
        PlaceCallout(window, caption, window.Left + inset, window.Top + 52, 0);
    }

    private void PlaceCallout(PixelBounds window, string? caption, int x, int y, int height)
    {
        if (string.IsNullOrWhiteSpace(caption))
        {
            if (callout.IsVisible)
                callout.Hide();
            return;
        }

        if (label.Text != caption)
        {
            label.Text = caption;
            callout.UpdateLayout();
        }
        nint note = new WindowInteropHelper(callout).EnsureHandle();
        if (!callout.IsVisible)
            callout.Show();
        if (Native.GetWindowRect(note, out var noteBounds))
        {
            const int gap = 5;
            int noteX = Math.Clamp(x, window.Left, Math.Max(window.Left, window.Right - noteBounds.Width));
            int noteY = y - noteBounds.Height - gap;
            if (noteY < window.Top + 30)
                noteY = Math.Min(y + height + gap, Math.Max(window.Top + 30, window.Bottom - noteBounds.Height));
            Native.SetWindowPos(note, -1, noteX, noteY, 0, 0, 0x0001 | NoActivateAndShow);
        }
    }

    internal void HideMark()
    {
        callout.Hide();
        Hide();
    }
}
