using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenChute;

public partial class MainWindow
{
    private readonly DispatcherTimer hoverDismiss = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private static readonly Brush MicrophoneGray = new SolidColorBrush(Color.FromRgb(107, 115, 112));
    private static readonly Brush MicrophoneRed = new SolidColorBrush(Color.FromRgb(194, 43, 48));

    private bool PointerOverControls => IndicatorButton.IsMouseOver || HoverMicButton.IsMouseOver || HoverCloseButton.IsMouseOver;

    private void HoverControls_Enter(object sender, MouseEventArgs args)
    {
        hoverDismiss.Stop();
        HoverMicButton.Visibility = Visibility.Visible;
        HoverCloseButton.Visibility = Visibility.Visible;
    }

    private void HoverControls_Leave(object sender, MouseEventArgs args)
    {
        // Crossing the transparent gap to a sibling control must not dismiss it.
        hoverDismiss.Stop();
        hoverDismiss.Start();
    }

    private void DismissHoverControls()
    {
        hoverDismiss.Stop();
        if (PointerOverControls)
            return;
        HoverMicButton.Visibility = Visibility.Hidden;
        HoverCloseButton.Visibility = Visibility.Hidden;
    }

    private void UpdateMicrophoneControl()
    {
        bool muted = voiceSession && liveMuted;
        string label = !voiceSession ? "Start microphone" : muted ? "Unmute microphone" : "Mute microphone";
        HoverMicButton.Foreground = muted ? MicrophoneRed : MicrophoneGray;
        MicSlash.Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
        HoverMicButton.ToolTip = label;
        AutomationProperties.SetName(HoverMicButton, label);
        AutomationProperties.SetItemStatus(HoverMicButton, muted ? "Muted" : voiceSession ? "On" : "Off");
        MuteMenu.Header = label;
    }
}
