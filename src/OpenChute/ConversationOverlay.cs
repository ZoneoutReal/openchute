using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenChute;

// A reply is part of the work surface. It appears only when the assistant has something
// to say and leaves the foreground application active.
internal sealed class ConversationOverlay : Window
{
    private readonly TextBlock text = new()
    {
        FontSize = 14,
        Foreground = Brushes.White,
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 20
    };
    private readonly ScrollViewer scroll;
    private readonly Button dismiss;
    private bool dismissed;

    internal ConversationOverlay()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.Height;
        Width = 340;
        AutomationProperties.SetName(this, "OpenChute reply");
        AutomationProperties.SetAutomationId(text, "ConversationReply");
        dismiss = new Button
        {
            Content = "×", Width = 23, Height = 23, FontSize = 17,
            Background = Brushes.Transparent, Foreground = Brushes.White,
            BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false, MinHeight = 0,
            Padding = new Thickness(0), Margin = new Thickness(0)
        };
        AutomationProperties.SetName(dismiss, "Dismiss reply");
        dismiss.Click += (_, _) => { dismissed = true; Hide(); };

        scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 250,
            Content = text
        };
        var body = new DockPanel();
        DockPanel.SetDock(dismiss, Dock.Right);
        dismiss.VerticalAlignment = VerticalAlignment.Top;
        body.Children.Add(dismiss);
        body.Children.Add(scroll);
        var brandOrange = (SolidColorBrush)Application.Current.FindResource("BrandOrange");
        var replyBackground = brandOrange.Clone();
        replyBackground.Opacity = .95;
        Content = new Border
        {
            Background = replyBackground,
            BorderBrush = brandOrange,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(13, 11, 8, 11),
            Child = body
        };
        SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(handle, -20, Native.GetWindowLong(handle, -20) | 0x08000000 | 0x80);
        };
    }

    internal bool HasReply => text.Text.Length > 0 && !dismissed;

    internal void UpdateReply(string value, bool streaming)
    {
        if (dismissed)
            return;

        AutomationProperties.SetItemStatus(text, streaming ? "Typing" : "Complete");
        if (text.Text == value)
            return;
        text.Text = value;
        if (streaming)
            scroll.ScrollToEnd();
    }

    internal void Position(PixelBounds bounds)
    {
        if (!HasReply)
            return;
        if (!IsVisible)
            Show();
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        var work = Native.MonitorWorkArea(bounds);
        var dpi = VisualTreeHelper.GetDpi(this);
        int gutter = (int)Math.Ceiling(8 * dpi.DpiScaleX);
        int visibleLeft = Math.Max(work.Left, bounds.Left);
        int visibleRight = Math.Min(work.Right, bounds.Right);
        int width = Math.Max(0, visibleRight - visibleLeft);
        // Keep the reply readable for a narrow dialog and fully on the monitor when
        // the selected window is partially offscreen or moves across different DPIs.
        Width = Math.Min(340, Math.Min(Math.Max(180, (width - 2 * gutter) / dpi.DpiScaleX),
            Math.Max(80, (work.Width - 2 * gutter) / dpi.DpiScaleX)));
        scroll.MaxHeight = Math.Min(250, Math.Max(40, (work.Height - 48 * dpi.DpiScaleY) / dpi.DpiScaleY));
        UpdateLayout();
        if (Native.GetWindowRect(handle, out var own))
        {
            int x = Math.Clamp(visibleRight - own.Width - gutter, work.Left + gutter,
                Math.Max(work.Left + gutter, work.Right - own.Width - gutter));
            int top = Math.Max(work.Top + gutter, bounds.Top + gutter);
            int bottom = Math.Min(work.Bottom, bounds.Bottom);
            int y = Math.Clamp(bounds.Top + (int)(96 * dpi.DpiScaleY), top,
                Math.Max(top, bottom - own.Height - gutter));
            y = Math.Clamp(y, work.Top + gutter, Math.Max(work.Top + gutter, work.Bottom - own.Height - gutter));
            Native.SetWindowPos(handle, -1, x, y, 0, 0, 0x0001 | 0x0010 | 0x0040);
        }
    }

    internal void Clear()
    {
        text.Text = "";
        dismissed = false;
        scroll.ScrollToTop();
        Hide();
    }
}
