using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using OpenChute.Core;

namespace OpenChute;

public partial class MainWindow : Window
{
    private const int ShowWindowShortcutId = 1;
    private const int TextShortcutId = 2;
    private enum Panel { None, Text, Settings, Response, Review }
    private enum Connection { Demo, ApiKey, ChatGpt }

    private sealed record Review(long Turn, TaskCompletionSource<bool> Decision);

    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(120)
    };
    private readonly WindowSession session = new();
    private TurnGate Gate => session.Gate;
    private readonly HighlightWindow highlight = new();
    private readonly DrawingOverlay drawings = new();
    private readonly ConversationOverlay conversation = new();
    private readonly TakeoverHook takeover;
    private DesktopPreferences Preferences => settings.Preferences ?? new();
    private bool switchingApp;
    private bool requestingPermission;
    private readonly DispatcherTimer overlayTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly DispatcherTimer microphoneTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly EscapeShortcut escapeShortcut;
    private readonly Stopwatch listeningTime = new();
    private readonly Native.WinEventProc foregroundChanged;
    private LocalSettings settings = LocalSettings.Create();
    private CancellationTokenSource? work;
    private Microphone? microphone;
    private DesktopWindow? monitoredTarget;
    private PixelBounds? monitoredBounds;
    private DesktopWindow? visualSurface;
    private PixelBounds? visualSurfaceBounds;
    private FrameRectangle? highlightBounds;
    private string? highlightLabel;
    private string? replyNote;
    private bool voiceSession;
    private Panel visiblePanel;
    private Task? stoppingRecording;
    private (DesktopWindow Target, Connection Connection)? sharing;
    private Review? review;
    private nint foregroundHook;
    private Task<bool>? dispatch;
    private HwndSource? shortcutSource;
    private readonly nint initialForeground = Native.GetForegroundWindow();
    private nint lastExternalForeground;
    private bool refreshingWindows;
    private const string IdleState = "Ready";

    public MainWindow()
    {
        InitializeComponent();
        lastExternalForeground = initialForeground;
        var workArea = SystemParameters.WorkArea;
        MaxWidth = Math.Min(410, workArea.Width);
        MaxHeight = Math.Max(160, workArea.Height - 30);
        escapeShortcut = new(Dispatcher, () => Stop_Click(this, new RoutedEventArgs()));
        takeover = new(Dispatcher, InterruptForUser);
        SizeChanged += (_, _) =>
        {
            if (IsLoaded && WindowState != WindowState.Minimized)
                Dispatcher.InvokeAsync(PositionIndicator, DispatcherPriority.Render);
        };
        foregroundChanged = ForegroundChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
        overlayTimer.Tick += (_, _) => CheckTarget();
        hoverDismiss.Tick += (_, _) => DismissHoverControls();
        microphoneTimer.Tick += async (_, _) =>
        {
            if (microphone is { } capture && (capture.UtteranceEnded || listeningTime.Elapsed >= TimeSpan.FromSeconds(30)))
                await FinishRecordingAsync();
        };
    }

    private Connection SelectedConnection => (Connection)Math.Max(0, ProviderPicker.SelectedIndex);

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);

        const uint alt = 0x0001;
        const uint control = 0x0002;
        const uint noRepeat = 0x4000;
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (source is null)
            return;

        Native.RegisterHotKey(source.Handle, ShowWindowShortcutId, alt | control | noRepeat, 0x20);
        Native.RegisterHotKey(source.Handle, TextShortcutId, alt | control | noRepeat, 0x54);
        shortcutSource = source;
        source.AddHook(HandleShortcut);
    }

    private nint HandleShortcut(nint window, int message, nint id, nint modifiersAndKey, ref bool handled)
    {
        const int hotKeyMessage = 0x0312;
        if (message != hotKeyMessage || (id != ShowWindowShortcutId && id != TextShortcutId))
            return 0;

        handled = true;
        if (requestingPermission)
            return 0;
        if (id == TextShortcutId)
            OpenText_Click(this, new RoutedEventArgs());
        else if (InterruptSpokenReply())
            return 0;
        else if (voiceSession || work is not null || review is not null)
            Stop_Click(this, new RoutedEventArgs());
        else
            BeginVoiceSession();
        return 0;
    }

    private void SelectActiveWindow()
    {
        nint foreground = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(foreground, out int pid);
        if (pid != Environment.ProcessId && pid != 0)
            lastExternalForeground = foreground;
        RefreshWindows(Native.RootOwner(lastExternalForeground), activeOnly: lastExternalForeground != 0);
        WindowState = WindowState.Normal;
        PositionIndicator();
    }

    private void PositionIndicator()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle != 0)
            Native.PositionOverlay(handle, (TargetPicker.SelectedItem as DesktopWindow)?.Handle ??
                (lastExternalForeground == 0 ? handle : lastExternalForeground), Preferences.Position);
    }

    private bool RequestPermission(string message, string title)
    {
        if (requestingPermission)
            return false;
        requestingPermission = true;
        try
        {
            Activate();
            return MessageBox.Show(this, message, title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        finally
        {
            requestingPermission = false;
            RestoreTargetFocus();
        }
    }

    private void RestoreTargetFocus()
    {
        if (TargetPicker.SelectedItem is DesktopWindow target && target.TryGetBounds(out _))
        {
            nint foreground = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(foreground, out int pid);
            // A click on the layered indicator can briefly leave Windows without a
            // foreground HWND. Return to the authorized app in that case as well.
            if (foreground == 0 || pid == Environment.ProcessId)
                Native.SetForegroundWindow(Native.BelongsToWindow(target, lastExternalForeground) &&
                    Native.TryBounds(lastExternalForeground, out _) ? lastExternalForeground : target.Handle);
        }
    }

    private void ShowPanel(Panel panel)
    {
        visiblePanel = panel;
        AuxPanel.Visibility = panel == Panel.None ? Visibility.Collapsed : Visibility.Visible;
        TextPanel.Visibility = panel == Panel.Text ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = panel == Panel.Settings ? Visibility.Visible : Visibility.Collapsed;
        FeedbackPanel.Visibility = panel is Panel.Response or Panel.Review ? Visibility.Visible : Visibility.Collapsed;
        PanelTitle.Text = panel switch
        {
            Panel.Text => "OpenChute",
            Panel.Settings => "Settings",
            Panel.Review => "Review action",
            Panel.Response => "Last response",
            _ => ""
        };
        if (panel != Panel.None)
            Activate();
        else
            RestoreTargetFocus();
    }

    private void Indicator_Click(object sender, RoutedEventArgs args)
    {
        if (indicatorDragged)
        {
            indicatorDragged = false;
            return;
        }
        if (review is not null)
            OpenReview_Click(sender, args);
        else if (InterruptSpokenReply())
            return;
        else if (voiceSession || work is not null)
            Stop_Click(sender, args);
        else
            BeginVoiceSession();
    }

    private void IndicatorMenu_Opened(object sender, RoutedEventArgs args)
    {
        PendingReviewMenu.IsEnabled = review is not null;
        LastResponseMenu.IsEnabled = !string.IsNullOrWhiteSpace(StatusText.Text);
        UpdateMicrophoneControl();
        TypeMenu.InputGestureText = Preferences.TextShortcut;
    }

    private void OpenText_Click(object sender, RoutedEventArgs args)
    {
        bool keepLive = HasContinuousVoice;
        CancelTurn(preserveVoice: keepLive);
        if (!keepLive)
            SelectActiveWindow();
        else
        {
            capturePausedForText = true;
            ApplyCaptureMute();
        }
        ShowPanel(Panel.Text);
        SetPhase("Typing");
        PromptBox.Focus();
    }

    private void OpenReview_Click(object sender, RoutedEventArgs args)
    {
        if (review is null)
            return;
        ShowPanel(Panel.Review);
    }

    private void OpenResponse_Click(object sender, RoutedEventArgs args)
    {
        if (review is not null)
            OpenReview_Click(sender, args);
        else if (StatusText.Text.Length > 0)
        {
            if (voiceSession || work is not null)
                CancelTurn();
            AnswerTools.Visibility = Visibility.Visible;
            ShowPanel(Panel.Response);
            SetPhase("Reply");
        }
    }

    private void ToggleSettings_Click(object sender, RoutedEventArgs args)
    {
        CancelTurn();
        SelectActiveWindow();
        LoadPreferenceControls();
        ShowPanel(Panel.Settings);
        SetPhase("Settings");
        ProviderPicker.BringIntoView();
    }

    private void ClosePanel_Click(object sender, RoutedEventArgs args)
    {
        ShowPanel(Panel.None);
        capturePausedForText = false;
        ApplyCaptureMute();
        SetPhase(review is not null ? "Review" : voiceSession ? (liveMuted ? "Muted" : "Listening") : IdleState);
    }

    private void MinimizeOverlay()
    {
        CancelTurn();
        ShowPanel(Panel.None);
        WindowState = WindowState.Minimized;
    }

    private void Minimize_Click(object sender, RoutedEventArgs args) => MinimizeOverlay();
    private void Quit_Click(object sender, RoutedEventArgs args) => Close();

    private void SetPhase(string phase)
    {
        SessionState.Text = phase;
        System.Windows.Automation.AutomationProperties.SetItemStatus(IndicatorButton, phase);
        IndicatorButton.ToolTip = phase == "Speaking" ? "Interrupt reply and keep listening" :
            "Click to start or stop voice";
        UpdateMicrophoneControl();
    }

    private void CopyAnswer_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            Clipboard.SetText(StatusText.Text);
            SetPhase("Copied");
        }
        catch (ExternalException)
        {
            SetPhase("Clipboard busy");
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (foregroundHook != 0)
            return;

        try
        {
            settings = SettingsStore.Load();
            refreshingWindows = true;
            try
            {
                Connection preferred = Enum.TryParse(settings.PreferredConnection, out Connection saved)
                    ? saved
                    : settings.Session is { CanUsePlan: true } ? Connection.ChatGpt
                    : settings.Key is not null ? Connection.ApiKey : Connection.Demo;
                ProviderPicker.SelectedIndex = (int)preferred;
            }
            finally { refreshingWindows = false; }
            SettingsStore.Save(settings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            CryptographicException or JsonException)
        {
            Status("Windows could not read or save protected settings. The offline demo remains available.");
        }

        foregroundHook = Native.SetWinEventHook(3, 3, 0, foregroundChanged, 0, 0, 0);
        overlayTimer.Start();
        RefreshWindows(initialForeground);
        LoadPreferenceControls();
        RegisterConfiguredShortcuts();
        UpdateConnections();
        SetPhase(IdleState);
        PositionIndicator();
        StartUpdateChecks();
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (shortcutSource is { IsDisposed: false } source)
        {
            Native.UnregisterHotKey(source.Handle, ShowWindowShortcutId);
            Native.UnregisterHotKey(source.Handle, TextShortcutId);
            source.RemoveHook(HandleShortcut);
        }
        updateTimer.Stop();
        updateLifetime.Cancel();
        CancelTurn();
        escapeShortcut.Dispose();
        takeover.Dispose();
        microphoneTimer.Stop();
        overlayTimer.Stop();
        hoverDismiss.Stop();
        if (foregroundHook != 0)
            Native.UnhookWinEvent(foregroundHook);
        highlight.Close();
        drawings.Close();
        conversation.Close();
        http.Dispose();
    }

    private void RefreshWindows(nint prefer = 0, bool activeOnly = false)
    {
        var previous = TargetPicker.SelectedItem as DesktopWindow;
        var windows = DesktopWindow.Enumerate();
        var next = windows.FirstOrDefault(window => window.Handle == prefer);
        if (next is null && !activeOnly)
            next = windows.FirstOrDefault(window => window.Handle == previous?.Handle && window.ProcessStart == previous?.ProcessStart);
        refreshingWindows = true;
        try
        {
            TargetPicker.ItemsSource = windows;
            TargetPicker.SelectedItem = next;
        }
        finally
        {
            refreshingWindows = false;
        }

        if (previous?.Handle != next?.Handle || previous?.ProcessStart != next?.ProcessStart)
            ContextChanged(TargetPicker, new RoutedEventArgs());
    }

    private void Refresh_Click(object sender, RoutedEventArgs args) => RefreshWindows();

    private void TargetPicker_DropDownOpened(object sender, EventArgs args) => RefreshWindows();

    private void ContextChanged(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || refreshingWindows)
            return;

        // Loading the discovered model list changes its selection inside the current sign-in.
        if (sender == ChatGptModels && workingOnAccount)
            return;

        CancelTurn();
        session.Select(TargetPicker.SelectedItem as DesktopWindow, connectionChanged: sender != TargetPicker);
        sharing = null;
        Status("");
        UpdateConnections();
        if (sender == ProviderPicker)
            SaveSettings(settings with { PreferredConnection = SelectedConnection.ToString() });
        SetPhase(visiblePanel == Panel.Settings ? "Settings" : IdleState);
    }

    private async void WindowKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            Stop_Click(sender, args);
        }
        else if (args.Key == Key.Enter && PromptBox.IsKeyboardFocusWithin &&
            (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            args.Handled = true;
            if (work is null && microphone is null)
                await AskAsync();
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs args)
    {
        var inFlight = dispatch is { IsCompleted: false };
        CancelTurn();
        ShowPanel(Panel.None);
        SetPhase("Paused");
        if (inFlight)
            Notice("A click or edit already sent to Windows may still finish. Check the selected window.");
        else
            Status("Stopped.");
    }

    private void ForegroundChanged(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint timestamp)
    {
        Native.GetWindowThreadProcessId(window, out int pid);
        if (pid == Environment.ProcessId)
            return;

        lastExternalForeground = window;
        if (switchingApp)
            return;
        if (monitoredTarget is not { } target || Native.BelongsToWindow(target, window))
            return;

        if (HasContinuousVoice && voiceSession && work is null && review is null &&
            session.DesktopAuthorized && session.Choices().Values.FirstOrDefault(item => item.Handle == window) is { } next)
        {
            AdoptWindow(next);
            return;
        }

        // Windows can focus the task switcher on the way to the selected window.
        // Keep finished guidance available, while hiding it whenever the target isn't foreground.
        if (work is null && microphone is null && !voiceSession && review is null &&
            (highlightBounds is not null || replyNote is not null || drawings.HasDrawings || conversation.HasReply))
        {
            if (highlight.IsShowing)
                highlight.HideMark();
            if (drawings.IsVisible)
                drawings.Hide();
            if (conversation.IsVisible)
                conversation.Hide();
            return;
        }

        Gate.Invalidate();
        Dispatcher.InvokeAsync(() =>
        {
            if (monitoredTarget == target)
            {
                bool inFlight = dispatch is { IsCompleted: false };
                CancelTurn();
                ShowPanel(Panel.None);
                SetPhase("Paused");
                Status(inFlight ? "Focus changed. An action already sent to Windows may still finish."
                    : "Focus moved to another app. Ask again when you’re ready.");
            }
        });
    }

    private void CheckTarget()
    {
        if (monitoredTarget is not { } target || monitoredBounds is not { } bounds)
            return;

        if (!target.TryGetBounds(out var current) || current != bounds)
        {
            bool inFlight = dispatch is { IsCompleted: false };
            CancelTurn();
            ShowPanel(Panel.None);
            SetPhase("Paused");
            Status(inFlight ? "The selected window changed. Check whether the action finished."
                : "The selected window moved, resized, or closed. Ask again for a fresh view.");
            return;
        }

        // A successful menu selection may close its owned surface. Hide stale marks
        // while the next workflow observation moves back to the document.
        if (visualSurface is { } surface && visualSurfaceBounds is { } surfaceBounds)
        {
            if (surface.TryGetBounds(out var measured) && measured == surfaceBounds &&
                Native.ActiveSurface(target).Handle == surface.Handle)
                bounds = surfaceBounds;
            else
            {
                if (highlight.IsShowing) highlight.HideMark();
                if (drawings.IsVisible) drawings.Hide();
                if (conversation.IsVisible) conversation.Hide();
                return;
            }
        }

        if (highlightBounds is { } rect && CanShowHighlight(target) && WindowState != WindowState.Minimized)
            highlight.Position(bounds, rect, highlightLabel);
        else if (replyNote is { } note && CanShowHighlight(target) && WindowState != WindowState.Minimized)
            highlight.Reply(bounds, note);
        else if (highlight.IsShowing)
            highlight.HideMark();

        if (drawings.HasDrawings && CanShowHighlight(target) && WindowState != WindowState.Minimized)
            drawings.Position(bounds);
        else if (drawings.IsVisible)
            drawings.Hide();

        if (conversation.HasReply && CanShowHighlight(target) && WindowState != WindowState.Minimized && visiblePanel == Panel.None)
            conversation.Position(bounds);
        else if (conversation.IsVisible)
            conversation.Hide();
    }

    private bool CanShowHighlight(DesktopWindow target) =>
        Native.BelongsToWindow(target, Native.GetForegroundWindow()) ||
        (IsActive && Native.BelongsToWindow(target, lastExternalForeground));

    private sealed record Operation(long Turn, CancellationTokenSource Source)
    {
        // Capture the token separately so an expired automation worker never reads a disposed source.
        internal CancellationToken Token { get; } = Source.Token;
    }

    private Operation StartOperation(int seconds = 80, bool preserveVoice = false)
    {
        CancelTurn(preserveVoice);
        escapeShortcut.Start();
        var source = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        work = source;
        return new(Gate.Begin(), source);
    }

    private void FinishOperation(Operation operation)
    {
        if (work == operation.Source)
        {
            work = null;
            takeover.Stop();
            if (review is null && !voiceSession && (SessionState.Text is "Thinking" or "Transcribing" or "Working"))
                SetPhase(IdleState);
        }
        operation.Source.Dispose();
    }

    private void CancelTurn(bool preserveVoice = false)
    {
        Gate.Invalidate();
        work?.Cancel();
        work = null;
        takeover.Stop();
        if (!preserveVoice)
        {
            voiceSession = false;
            EndLiveSession();
            escapeShortcut.Stop();
        }
        SetPhase(IdleState);
        microphoneTimer.Stop();
        if (microphone is { } recording)
        {
            microphone = null;
            stoppingRecording = DiscardRecordingAsync(recording);
        }
        CancelVisuals();
    }

    private void CancelVisuals()
    {
        monitoredTarget = null;
        monitoredBounds = null;
        visualSurface = null;
        visualSurfaceBounds = null;
        ClearReview();
        SnapshotImage.Source = null;
        SnapshotPanel.Visibility = Visibility.Collapsed;
        SnapshotPanel.IsExpanded = false;
        AnswerTools.Visibility = Visibility.Collapsed;
    }

    private void ClearReview(bool clearDrawings = true)
    {
        review = null;
        if (clearDrawings)
        {
            drawings.Clear();
            conversation.Clear();
        }
        highlightBounds = null;
        highlightLabel = null;
        replyNote = null;
        if (highlight.IsShowing)
            highlight.HideMark();
        ReviewPanel.Visibility = Visibility.Collapsed;
        ReviewTarget.Text = "";
        ReviewValue.Text = "";
        ReplacementPreview.Text = "";
    }

    private void Status(string message)
    {
        StatusText.Text = message;
        ResponseScroll.ScrollToTop();
    }

    private static string Brief(string message)
    {
        message = message.Replace("**", "").Replace("##", "").Trim();
        const int max = 155;
        if (message.Length <= max)
            return message;
        int end = message.LastIndexOf(' ', max);
        if (end <= 0)
            end = max;
        return message[..end] + "… (Last response)";
    }

    private void Notice(string message)
    {
        Status(message);
        if (TargetPicker.SelectedItem is DesktopWindow target && target.TryGetBounds(out var bounds))
        {
            monitoredTarget = target;
            monitoredBounds = bounds;
            replyNote = Brief(message);
            CheckTarget();
        }
    }

    private void ReportError(Exception error, Operation operation)
    {
        if (Gate.IsCurrent(operation.Turn))
        {
            CancelTurn();
            Notice(ErrorMessage(error));
            SetPhase("Paused");
        }
    }

    private static string ErrorMessage(Exception error) => error switch
    {
        ProviderException or InvalidDataException or InvalidOperationException => error.Message,
        OperationCanceledException or TimeoutException => "The request timed out. Try again.",
        HttpRequestException => "The model connection failed. Check your connection and try again.",
        JsonException => "The provider returned an unexpected response.",
        COMException => "Windows could not read or control this window. Restore it and try again.",
        _ => "OpenChute could not complete this operation."
    };
}
