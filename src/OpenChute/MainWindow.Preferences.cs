using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using OpenChute.Core;

namespace OpenChute;

public partial class MainWindow
{
    private Point indicatorDown;
    private bool indicatorDragged;

    private void LoadPreferenceControls()
    {
        var preferences = Preferences;
        AutoActionsSetting.IsChecked = preferences.AutomaticActions;
        MultipleAppsSetting.IsChecked = preferences.MultipleApps;
        RealtimeSetting.IsChecked = preferences.RealtimeVoice;
        MemorySetting.IsChecked = preferences.RememberConversations;
        InstructionsSetting.Text = preferences.CustomInstructions;
        SelectPreference(ActionSpeedSetting, preferences.ActionSpeed);
        SelectPreference(ModelSpeedSetting, preferences.ModelSpeed);
        SelectPreference(PositionSetting, preferences.Position);
        SelectPreference(VoiceShortcutSetting, preferences.VoiceShortcut);
        SelectPreference(TextShortcutSetting, preferences.TextShortcut);
    }

    private static void SelectPreference(ComboBox box, string value)
    {
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Content?.ToString() == value)
            ?? box.Items[0];
    }

    private static string Choice(ComboBox box) => ((ComboBoxItem)box.SelectedItem).Content.ToString()!;

    private void SavePreferences_Click(object sender, RoutedEventArgs args)
    {
        var preferences = new DesktopPreferences(
            AutoActionsSetting.IsChecked == true, MultipleAppsSetting.IsChecked == true,
            RealtimeSetting.IsChecked == true, MemorySetting.IsChecked == true,
            InstructionsSetting.Text, Choice(ActionSpeedSetting), Choice(ModelSpeedSetting),
            Choice(PositionSetting), Choice(VoiceShortcutSetting), Choice(TextShortcutSetting));
        CancelTurn();
        session.ClearScope();
        if (SaveSettings(settings with
            {
                Preferences = preferences,
                Memories = preferences.RememberConversations ? settings.Memories : []
            }))
        {
            if (!preferences.RememberConversations)
                session.ClearMemory();
            bool registered = RegisterConfiguredShortcuts();
            PositionIndicator();
            SetPhase("Settings");
            Status(registered ? "Preferences saved." : "One of the shortcuts is unavailable. Choose a different shortcut.");
        }
    }

    private void ResetMemory_Click(object sender, RoutedEventArgs args)
    {
        session.ClearMemory();
        SaveSettings(settings with { Memories = [] });
        Status("Conversation memory cleared.");
    }

    private void VoiceRuntime_Click(object sender, RoutedEventArgs args)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist/") { UseShellExecute = true });
    }

    private bool RegisterConfiguredShortcuts()
    {
        if (shortcutSource is not { } source)
            return false;
        const uint noRepeat = 0x4000;
        const uint control = 0x0002;
        const uint alt = 0x0001;
        const uint shift = 0x0004;
        var preferences = Preferences;
        Native.UnregisterHotKey(source.Handle, ShowWindowShortcutId);
        Native.UnregisterHotKey(source.Handle, TextShortcutId);
        bool voiceRegistered = Native.RegisterHotKey(source.Handle, ShowWindowShortcutId,
            control | noRepeat | (preferences.VoiceShortcut.Contains("Shift") ? shift : alt), 0x20);
        bool textRegistered = Native.RegisterHotKey(source.Handle, TextShortcutId,
            control | noRepeat | (preferences.TextShortcut.Contains("Shift") ? shift : alt), 0x54);
        return voiceRegistered && textRegistered;
    }

    private void IndicatorPointerDown(object sender, MouseButtonEventArgs args)
    {
        indicatorDown = args.GetPosition(this);
        indicatorDragged = false;
    }

    private void IndicatorPointerMove(object sender, MouseEventArgs args)
    {
        if (args.LeftButton != MouseButtonState.Pressed || indicatorDragged)
            return;
        Point current = args.GetPosition(this);
        if ((current - indicatorDown).Length < 8)
            return;
        indicatorDragged = true;
        try
        {
            DragMove();
            var anchor = Native.ClosestAnchor(new WindowInteropHelper(this).Handle);
            SaveSettings(settings with { Preferences = Preferences with { Position = anchor } });
            PositionIndicator();
            args.Handled = true;
        }
        catch (InvalidOperationException) { }
    }
}
