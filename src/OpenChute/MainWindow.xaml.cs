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
    private readonly DispatcherTimer microphoneTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly Native.WinEventProc foregroundChanged;
    private LocalSettings settings = LocalSettings.Create();
    private CancellationTokenSource? work;
    private Microphone? microphone;
    private DesktopWindow? monitoredTarget;
    private PixelBounds? monitoredBounds;
    private FrameRectangle? highlightBounds;
    private string? highlightLabel;
    private (DesktopWindow Target, Connection Connection)? sharing;
    private Review? review;
    private nint foregroundHook;
    private Task<bool>? dispatch;
    private HwndSource? shortcutSource;
    private readonly nint initialForeground = Native.GetForegroundWindow();
    private nint lastExternalForeground;
    private bool refreshingWindows;
    private string IdleState => SelectedConnection == Connection.Demo ? "Offline" : "";

    public MainWindow()
    {
        InitializeComponent();
        lastExternalForeground = initialForeground;
        var workArea = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, workArea.Width);
        Width = Math.Min(Width, workArea.Width);
        MaxHeight = Math.Max(160, workArea.Height - 44);
        foregroundChanged = ForegroundChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
        overlayTimer.Tick += (_, _) => CheckTarget();
        microphoneTimer.Tick += async (_, _) => await FinishRecordingAsync();
    }

    private Connection SelectedConnection => (Connection)Math.Max(0, ProviderPicker.SelectedIndex);

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);

        const uint alt = 0x0001;
        const uint control = 0x0002;
        const uint noRepeat = 0x4000;
        const uint space = 0x20;
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (source is null || !Native.RegisterHotKey(source.Handle, ShowWindowShortcutId, alt | control | noRepeat, space))
            return;

        shortcutSource = source;
        source.AddHook(HandleShortcut);
    }

    private nint HandleShortcut(nint window, int message, nint id, nint modifiersAndKey, ref bool handled)
    {
        const int hotKeyMessage = 0x0312;
        if (message != hotKeyMessage || id != ShowWindowShortcutId)
            return 0;

        handled = true;
        nint foreground = Native.GetForegroundWindow();
        if (foreground == window && WindowState != WindowState.Minimized)
        {
            MinimizeOverlay();
            return 0;
        }

        if (foreground != 0 && foreground != window)
            lastExternalForeground = foreground;
        RefreshWindows(foreground);
        WindowState = WindowState.Normal;
        Activate();
        if (TargetPicker.SelectedItem is DesktopWindow target && target.Handle == foreground)
            Native.PositionOverlay(window, target.Handle);
        PromptBox.Focus();
        return 0;
    }

    private void MinimizeOverlay()
    {
        if (work is not null || microphone is not null || review is not null)
            Stop_Click(this, new RoutedEventArgs());
        WindowState = WindowState.Minimized;
    }

    private void Minimize_Click(object sender, RoutedEventArgs args) => MinimizeOverlay();

    private void DragHeader(object sender, MouseButtonEventArgs args)
    {
        if (args.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void ToggleSettings_Click(object sender, RoutedEventArgs args)
    {
        bool opening = SettingsPanel.Visibility != Visibility.Visible;
        SettingsPanel.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        if (opening)
            ProviderPicker.BringIntoView();
        else
            PromptBox.Focus();
    }

    private void CopyAnswer_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            Clipboard.SetText(StatusText.Text);
            SessionState.Text = "Copied";
        }
        catch (ExternalException)
        {
            SessionState.Text = "Clipboard unavailable";
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (foregroundHook != 0)
            return;

        try
        {
            settings = SettingsStore.Load();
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
        SessionState.Text = IdleState;
        nint handle = new WindowInteropHelper(this).Handle;
        Native.PositionOverlay(handle, initialForeground != 0 ? initialForeground : handle);
        PromptBox.Focus();
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (shortcutSource is { IsDisposed: false } source)
        {
            Native.UnregisterHotKey(source.Handle, ShowWindowShortcutId);
            source.RemoveHook(HandleShortcut);
        }
        CancelTurn();
        microphoneTimer.Stop();
        overlayTimer.Stop();
        if (foregroundHook != 0)
            Native.UnhookWinEvent(foregroundHook);
        highlight.Close();
        http.Dispose();
    }

    private void RefreshWindows(nint prefer = 0)
    {
        var previous = TargetPicker.SelectedItem as DesktopWindow;
        var windows = DesktopWindow.Enumerate();
        var next = windows.FirstOrDefault(window => window.Handle == prefer)
            ?? windows.FirstOrDefault(window => window.Handle == previous?.Handle && window.ProcessStart == previous?.ProcessStart);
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
        SessionState.Text = IdleState;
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
            if (AskButton.IsEnabled)
                await AskAsync();
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs args)
    {
        var inFlight = dispatch is { IsCompleted: false };
        CancelTurn();
        Status(inFlight
            ? "Stopped. A click or edit already sent to Windows may still finish. Check the selected window."
            : "Stopped.");
    }

    private async void Ask_Click(object sender, RoutedEventArgs args) => await AskAsync();

    private async Task AskAsync()
    {
        if (workingOnAccount)
        {
            Status("Finish connecting your account or choose Stop.");
            return;
        }

        if (TargetPicker.SelectedItem is not DesktopWindow target)
        {
            Status("Select a window first. Refresh the list if you just opened it.");
            return;
        }

        string prompt = PromptBox.Text;
        if (string.IsNullOrWhiteSpace(prompt))
        {
            PromptBox.Focus();
            Status("Type a request or use the microphone.");
            return;
        }

        var connection = SelectedConnection;
        if (connection == Connection.ApiKey && string.IsNullOrWhiteSpace(settings.Key))
        {
            Status("Save an OpenAI API key under Model and sign-in.");
            return;
        }
        if (connection == Connection.ChatGpt && settings.Session is not { CanUsePlan: true })
        {
            Status("Connect an eligible ChatGPT account with permission to use its plan.");
            return;
        }

        var operation = StartOperation();
        monitoredTarget = target;
        SessionState.Text = "Working";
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
                var permission = MessageBox.Show(this,
                    $"Share an image of “{title}”, the visible control labels, and your request with {destination} each time you choose Send?",
                    "Share the selected window", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (permission != MessageBoxResult.Yes)
                {
                    Status("Window sharing was declined.");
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
            highlightLabel = proposal.Kind == "point" ? control?.Control.Name ?? "Look here" : null;
            if (frame is not null)
            {
                SnapshotImage.Source = frame.Image;
                SnapshotPanel.Visibility = Visibility.Visible;
            }
            if (PromptBox.Text == prompt)
                PromptBox.Clear();
            Status(proposal.Kind == "point" && !CanShowHighlight(target)
                ? proposal.Message + " Focus the selected window to see the highlight."
                : proposal.Message);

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
                ReviewPanel.BringIntoView();
            }
            else
            {
                session.Remember(prompt, proposal.Message);
                AnswerTools.Visibility = proposal.Kind == "answer" ? Visibility.Visible : Visibility.Collapsed;
            }
            CheckTarget();
        }
        catch (Exception error)
        {
            ReportError(error, operation);
        }
        finally
        {
            if (highlightBounds is null && review is null && Gate.IsCurrent(operation.Turn))
            {
                monitoredTarget = null;
                monitoredBounds = null;
            }
            FinishOperation(operation);
        }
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
        var operation = new Operation(selected.Turn, new CancellationTokenSource(TimeSpan.FromSeconds(12)));
        work = operation.Source;
        SessionState.Text = "Applying";
        int claimed = 0;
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
                Status(applied ? "Action applied." : "The control or window changed. Ask again to review a fresh action.");
        }
        catch (Exception error)
        {
            if (Gate.IsCurrent(operation.Turn))
                Status(Volatile.Read(ref claimed) == 1 ? "Windows did not confirm the result. Check the selected window before trying again."
                    : ErrorMessage(error));
        }
        finally
        {
            if (Gate.IsCurrent(operation.Turn))
                CancelVisuals();
            FinishOperation(operation);
        }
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
        if (work is null && review is null && highlightBounds is not null)
        {
            if (highlight.IsVisible)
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
            Status(inFlight ? "The selected window changed. Check whether the action finished."
                : "The selected window moved, resized, or closed. Ask again for a fresh view.");
            return;
        }

        if (highlightBounds is { } rect && CanShowHighlight(target) && WindowState != WindowState.Minimized)
            highlight.Position(bounds, rect, highlightLabel);
        else if (highlight.IsVisible)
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

    private Operation StartOperation(int seconds = 80)
    {
        CancelTurn();
        var source = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        work = source;
        AskButton.IsEnabled = false;
        return new(Gate.Begin(), source);
    }

    private void FinishOperation(Operation operation)
    {
        if (work == operation.Source)
        {
            work = null;
            AskButton.IsEnabled = true;
            SessionState.Text = review is null ? IdleState : "Review";
        }
        operation.Source.Dispose();
    }

    private void CancelTurn()
    {
        Gate.Invalidate();
        work?.Cancel();
        work = null;
        AskButton.IsEnabled = true;
        SessionState.Text = IdleState;
        TalkButton.Content = "Voice";
        microphoneTimer.Stop();
        if (microphone is { } recording)
        {
            microphone = null;
            _ = DiscardRecordingAsync(recording);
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
        if (highlight.IsVisible)
            highlight.HideMark();
        ReviewPanel.Visibility = Visibility.Collapsed;
        ReviewTarget.Text = "";
        ReviewValue.Text = "";
        ReplacementPreview.Text = "";
    }

    private void Status(string message)
    {
        StatusText.Text = message;
        FeedbackPanel.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        ResponseScroll.ScrollToTop();
    }

    private void ReportError(Exception error, Operation operation)
    {
        if (Gate.IsCurrent(operation.Turn))
            Status(ErrorMessage(error));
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
