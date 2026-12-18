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
        UpdateLayout();
        if (Native.GetWindowRect(handle, out var own))
        {
            int x = Math.Max(bounds.Left + 8, bounds.Right - own.Width - 18);
            int y = Math.Clamp(bounds.Top + 96, bounds.Top + 8, Math.Max(bounds.Top + 8, bounds.Bottom - own.Height - 12));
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
