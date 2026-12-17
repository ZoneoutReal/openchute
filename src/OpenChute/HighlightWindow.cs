using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using OpenChute.Core;

namespace OpenChute;

internal sealed class HighlightWindow : Window
{
    internal HighlightWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Focusable = false;
        Background = Brushes.Transparent;
        Content = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(14, 112, 76)),
            BorderThickness = new Thickness(4),
            Background = new SolidColorBrush(Color.FromArgb(39, 59, 215, 150)),
            CornerRadius = new CornerRadius(4)
        };

        SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(this).Handle;
            const int extendedStyle = -20;
            const int clickThrough = 0x20;
            const int noActivate = 0x08000000;
            const int toolWindow = 0x80;
            Native.SetWindowLong(handle, extendedStyle,
                Native.GetWindowLong(handle, extendedStyle) | clickThrough | noActivate | toolWindow);
        };
    }

    internal void Position(PixelBounds window, FrameRectangle rect)
    {
        int x = window.Left + window.Width * rect.X / 1000;
        int y = window.Top + window.Height * rect.Y / 1000;
        int width = Math.Max(1, window.Width * rect.Width / 1000);
        int height = Math.Max(1, window.Height * rect.Height / 1000);
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        const uint noActivate = 0x0010;
        const uint showWindow = 0x0040;
        if (!IsVisible)
            Show();
        Native.SetWindowPos(handle, -1, x, y, width, height, noActivate | showWindow);
    }
}
