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

    private sealed record Review(long Turn, DesktopWindow Target, PixelBounds Bounds, string WindowTitle,
        string Request, Proposal Proposal, ControlSnapshot Control);

    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(40)
    };
    private readonly WindowSession session = new();
    private TurnGate Gate => session.Gate;
    private readonly HighlightWindow highlight = new();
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
        SizeChanged += (_, _) =>
        {
            if (IsLoaded && WindowState != WindowState.Minimized)
                Dispatcher.InvokeAsync(PositionIndicator, DispatcherPriority.Render);
        };
        foregroundChanged = ForegroundChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
        overlayTimer.Tick += (_, _) => CheckTarget();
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
        if (id == TextShortcutId)
            OpenText_Click(this, new RoutedEventArgs());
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
        RefreshWindows(lastExternalForeground, activeOnly: lastExternalForeground != 0);
        WindowState = WindowState.Normal;
        PositionIndicator();
    }

    private void PositionIndicator()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle != 0)
            Native.PositionOverlay(handle, (TargetPicker.SelectedItem as DesktopWindow)?.Handle ??
                (lastExternalForeground == 0 ? handle : lastExternalForeground));
    }

    private bool RequestPermission(string message, string title)
    {
        Activate();
        var result = MessageBox.Show(this, message, title,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        RestoreTargetFocus();
        return result == MessageBoxResult.Yes;
    }

    private void RestoreTargetFocus()
    {
        if (TargetPicker.SelectedItem is DesktopWindow target && target.TryGetBounds(out _))
        {
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out int pid);
            if (pid == Environment.ProcessId)
                Native.SetForegroundWindow(target.Handle);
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
        if (review is not null)
            OpenReview_Click(sender, args);
        else if (voiceSession || work is not null)
            Stop_Click(sender, args);
        else
            BeginVoiceSession();
    }

    private void IndicatorMenu_Opened(object sender, RoutedEventArgs args)
    {
        PendingReviewMenu.IsEnabled = review is not null;
        LastResponseMenu.IsEnabled = !string.IsNullOrWhiteSpace(StatusText.Text);
    }

    private void OpenText_Click(object sender, RoutedEventArgs args)
    {
        CancelTurn();
        SelectActiveWindow();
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
        ShowPanel(Panel.Settings);
        SetPhase("Settings");
        ProviderPicker.BringIntoView();
    }

    private void ClosePanel_Click(object sender, RoutedEventArgs args)
    {
        ShowPanel(Panel.None);
        SetPhase(review is not null ? "Review" : voiceSession ? "Listening" : IdleState);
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
        UpdateConnections();
        SetPhase(IdleState);
        PositionIndicator();
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (shortcutSource is { IsDisposed: false } source)
        {
            Native.UnregisterHotKey(source.Handle, ShowWindowShortcutId);
            Native.UnregisterHotKey(source.Handle, TextShortcutId);
            source.RemoveHook(HandleShortcut);
        }
        CancelTurn();
        escapeShortcut.Dispose();
        microphoneTimer.Stop();
        overlayTimer.Stop();
        if (foregroundHook != 0)
            Native.UnhookWinEvent(foregroundHook);
        highlight.Close();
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

    private async Task AskAsync(bool fromVoice = false)
    {
        if (workingOnAccount)
        {
            Notice("Finish connecting your account or choose Stop.");
            return;
        }

        if (TargetPicker.SelectedItem is not DesktopWindow target)
        {
            Notice("Choose a window in Settings first.");
            return;
        }

        string prompt = PromptBox.Text;
        if (string.IsNullOrWhiteSpace(prompt))
        {
            if (visiblePanel == Panel.Text)
                PromptBox.Focus();
            Notice("Say or type a request.");
            return;
        }

        var connection = SelectedConnection;
        if (connection == Connection.ApiKey && string.IsNullOrWhiteSpace(settings.Key))
        {
            voiceSession = false;
            SetPhase("Setup");
            Notice("Save an OpenAI API key in Settings.");
            return;
        }
        if (connection == Connection.ChatGpt && settings.Session is not { CanUsePlan: true })
        {
            voiceSession = false;
            SetPhase("Setup");
            Notice("Connect an eligible ChatGPT account in Settings.");
            return;
        }

        var operation = StartOperation(preserveVoice: fromVoice);
        ShowPanel(Panel.None);
        monitoredTarget = target;
        SetPhase("Thinking");
        bool completed = false;
        try
        {
            if (!target.TryGetBounds(out var bounds))
                throw new InvalidOperationException("Restore the selected window and try again.");

            if (!Native.IsExpectedForeground(target))
                throw new InvalidOperationException("Focus the selected window or OpenChute and try again.");

            monitoredBounds = bounds;
            string title = Native.Title(target.Handle);
            bool captureImage = connection != Connection.Demo;
            if (captureImage && sharing != (target, connection))
            {
                string destination = connection == Connection.ApiKey ? "your OpenAI API account" : "your ChatGPT plan";
                bool permission = RequestPermission(
                    $"Share an image of “{title}”, the visible control labels, and your request with {destination} when you make a request?",
                    "Share the selected window");
                if (!permission)
                {
                    voiceSession = false;
                    Notice("Window sharing was declined.");
                    SetPhase("Paused");
                    return;
                }
                sharing = (target, connection);
            }

            Status("Reading the selected window…");
            var observation = await WindowObservation.ReadAsync(target, bounds, captureImage, operation.Token);
            if (!Native.IsExpectedForeground(target))
                throw new InvalidOperationException("Focus the selected window or OpenChute and try again.");

            var frame = observation.Frame;
            var controls = observation.Controls;
            var request = new TurnRequest(prompt, AssistantMode.Assist, frame?.Encode(),
                [.. controls.Select(item => item.Control)], session.PreviousTurn);
            IAssistant assistant = connection switch
            {
                Connection.Demo => new OfflineAssistant(),
                Connection.ApiKey => new OpenAiAssistant(http, settings.Key!, ApiModelInput.Text.Trim()),
                _ => await ChatGptAssistantAsync(operation.Token)
            };
            operation.Token.ThrowIfCancellationRequested();
            if (!target.TryGetBounds(out var current) || current != bounds || Native.Title(target.Handle) != title)
                throw new InvalidOperationException("The selected window changed. Send a fresh request.");

            Status("Waiting for a response…");
            Proposal proposal = await assistant.ProposeAsync(request, operation.Token);
            if (!Gate.IsCurrent(operation.Turn))
                return;
            if (!target.TryGetBounds(out var latest) || latest != bounds || Native.Title(target.Handle) != title)
                throw new InvalidOperationException("The selected window changed. Send a fresh request.");

            var control = controls.SingleOrDefault(item => item.Control.Id == proposal.ControlId);
            highlightBounds = control?.Control.Bounds ?? proposal.Rectangle;
            highlightLabel = proposal.Kind == "point" ? Brief(proposal.Message) : null;
            if (frame is not null)
            {
                SnapshotImage.Source = frame.Image;
                SnapshotPanel.Visibility = Visibility.Visible;
            }
            if (PromptBox.Text == prompt)
                PromptBox.Clear();
            Status(proposal.Message);

            if (proposal.IsAction && control is not null)
            {
                if (foregroundHook == 0)
                    throw new InvalidOperationException("Windows could not monitor focus changes. Use Guide mode.");
                review = new(operation.Turn, target, bounds, title, prompt, proposal, control);
                ReviewTarget.Text = $"{title} · {control.Control.Name}";
                ReviewValue.Text = proposal.Kind == "invoke" ? "Click this button once." :
                    "Replace the contents of this field with the exact text below.";
                ReplacementPreview.Text = proposal.Text ?? "";
                ReplacementPreview.Visibility = proposal.Text is null ? Visibility.Collapsed : Visibility.Visible;
                ReviewPanel.Visibility = Visibility.Visible;
                highlightLabel = proposal.Kind == "invoke" ? "Click the OpenChute icon to review this action."
                    : "Click the OpenChute icon to review this edit.";
                SetPhase("Review");
            }
            else
            {
                session.Remember(prompt, proposal.Message);
                AnswerTools.Visibility = proposal.Kind == "answer" ? Visibility.Visible : Visibility.Collapsed;
                if (proposal.Kind == "answer")
                    replyNote = Brief(proposal.Message);
                SetPhase("Done");
            }
            completed = true;
            CheckTarget();
        }
        catch (Exception error)
        {
            ReportError(error, operation);
        }
        finally
        {
            if (highlightBounds is null && replyNote is null && review is null && Gate.IsCurrent(operation.Turn))
            {
                monitoredTarget = null;
                monitoredBounds = null;
            }
            FinishOperation(operation);
        }

        if (completed && voiceSession && review is null && Gate.IsCurrent(operation.Turn))
            await StartVoiceCaptureAsync();
    }

    private async void Approve_Click(object sender, RoutedEventArgs args)
    {
        if (review is not { } selected || !Gate.IsCurrent(selected.Turn))
            return;
        if (dispatch is { IsCompleted: false })
        {
            Status("Windows is still processing the previous action.");
            return;
        }

        ClearReview();
        ShowPanel(Panel.None);
        var operation = new Operation(selected.Turn, new CancellationTokenSource(TimeSpan.FromSeconds(12)));
        work = operation.Source;
        SetPhase("Working");
        int claimed = 0;
        bool completed = false;
        try
        {
            Status("Checking the target and applying the approved action…");
            var task = Task.Run(() =>
            {
                return WindowAutomation.Dispatch(selected.Target, selected.Bounds, selected.WindowTitle, selected.Control,
                    selected.Proposal, () =>
                    {
                        if (!Gate.TryDispatch(selected.Turn))
                            return false;
                        Interlocked.Exchange(ref claimed, 1);
                        return true;
                    }, operation.Token);
            }, operation.Token);
            dispatch = task;
            _ = task.ContinueWith(finished => { _ = finished.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            bool applied = await task.WaitAsync(operation.Token);
            if (Gate.IsCurrent(operation.Turn))
            {
                completed = applied;
                if (applied)
                {
                    session.Remember(selected.Request, $"Applied the approved {selected.Proposal.Kind} to {selected.Control.Control.Name}.");
                    Status("Action applied.");
                    SetPhase("Done");
                }
                else
                {
                    voiceSession = false;
                    Notice("The control or window changed. Ask again for a fresh action.");
                    SetPhase("Paused");
                }
            }
        }
        catch (Exception error)
        {
            if (Gate.IsCurrent(operation.Turn))
            {
                voiceSession = false;
                Notice(Volatile.Read(ref claimed) == 1 ? "Windows did not confirm the result. Check the selected window before trying again."
                    : ErrorMessage(error));
                SetPhase("Paused");
            }
        }
        finally
        {
            if (Gate.IsCurrent(operation.Turn) && completed)
                CancelVisuals();
            FinishOperation(operation);
        }

        if (completed && voiceSession && Gate.IsCurrent(operation.Turn))
            await StartVoiceCaptureAsync();
    }

    private void ForegroundChanged(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint timestamp)
    {
        Native.GetWindowThreadProcessId(window, out int pid);
        if (pid == Environment.ProcessId)
            return;

        lastExternalForeground = window;
        if (monitoredTarget is not { } target || window == target.Handle)
            return;

        // Windows can focus the task switcher on the way to the selected window.
        // Keep finished guidance available, while hiding it whenever the target isn't foreground.
        if (work is null && microphone is null && !voiceSession && review is null &&
            (highlightBounds is not null || replyNote is not null))
        {
            if (highlight.IsShowing)
                highlight.HideMark();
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

        if (highlightBounds is { } rect && CanShowHighlight(target) && WindowState != WindowState.Minimized)
            highlight.Position(bounds, rect, highlightLabel);
        else if (replyNote is { } note && CanShowHighlight(target) && WindowState != WindowState.Minimized)
            highlight.Reply(bounds, note);
        else if (highlight.IsShowing)
            highlight.HideMark();
    }

    private bool CanShowHighlight(DesktopWindow target) =>
        Native.GetForegroundWindow() == target.Handle ||
        (IsActive && lastExternalForeground == target.Handle);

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
        if (!preserveVoice)
        {
            voiceSession = false;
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
        ClearReview();
        SnapshotImage.Source = null;
        SnapshotPanel.Visibility = Visibility.Collapsed;
        SnapshotPanel.IsExpanded = false;
        AnswerTools.Visibility = Visibility.Collapsed;
    }

    private void ClearReview()
    {
        review = null;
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
        const int max = 370;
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
            voiceSession = false;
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
