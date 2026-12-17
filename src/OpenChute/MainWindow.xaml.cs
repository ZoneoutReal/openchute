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
        Proposal Proposal, ControlSnapshot Control);

    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(40)
    };
    private readonly TurnGate gate = new();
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
    private (DesktopWindow Target, Connection Connection)? sharing;
    private Review? review;
    private nint foregroundHook;
    private Task<bool>? dispatch;
    private HwndSource? shortcutSource;
    private WindowState lastVisibleState;

    public MainWindow()
    {
        InitializeComponent();
        var workArea = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);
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

    protected override void OnStateChanged(EventArgs args)
    {
        if (WindowState != WindowState.Minimized)
            lastVisibleState = WindowState;
        base.OnStateChanged(args);
    }

    private nint HandleShortcut(nint window, int message, nint id, nint modifiersAndKey, ref bool handled)
    {
        const int hotKeyMessage = 0x0312;
        if (message != hotKeyMessage || id != ShowWindowShortcutId)
            return 0;

        handled = true;
        if (IsActive && WindowState != WindowState.Minimized)
        {
            WindowState = WindowState.Minimized;
        }
        else
        {
            if (WindowState == WindowState.Minimized)
                WindowState = lastVisibleState;
            Activate();
        }
        return 0;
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
        RefreshWindows();
        UpdateConnections();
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

    private void RefreshWindows()
    {
        var previous = TargetPicker.SelectedItem as DesktopWindow;
        var windows = DesktopWindow.Enumerate();
        TargetPicker.ItemsSource = windows;
        if (previous is not null)
            TargetPicker.SelectedItem = windows.FirstOrDefault(window =>
                window.Handle == previous.Handle && window.ProcessStart == previous.ProcessStart);
    }

    private void Refresh_Click(object sender, RoutedEventArgs args) => RefreshWindows();

    private void ContextChanged(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded)
            return;

        // Loading the discovered model list changes its selection inside the current sign-in.
        if (sender == ChatGptModels && workingOnAccount)
            return;

        CancelTurn();
        sharing = null;
        UpdateConnections();
    }

    private void WindowKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape)
            return;

        args.Handled = true;
        Stop_Click(sender, args);
    }

    private void Stop_Click(object sender, RoutedEventArgs args)
    {
        var inFlight = dispatch is { IsCompleted: false };
        CancelTurn();
        Status(inFlight
            ? "Stopped. A click or edit already sent to Windows may still finish. Check the selected window."
            : "Stopped.");
    }

    private async void Ask_Click(object sender, RoutedEventArgs args)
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
        var mode = ActMode.IsChecked == true ? AssistantMode.Act : AssistantMode.Guide;
        try
        {
            if (!target.TryGetBounds(out var bounds))
                throw new InvalidOperationException("Restore the selected window and try again.");

            monitoredBounds = bounds;
            string title = Native.Title(target.Handle);
            CapturedWindow? frame = null;
            if (connection != Connection.Demo)
            {
                if (sharing != (target, connection))
                {
                    string destination = connection == Connection.ApiKey ? "your OpenAI API account" : "your ChatGPT plan";
                    var permission = MessageBox.Show(this,
                        $"Share an image of “{title}”, the visible control labels, and your request with {destination} each time you choose Ask?",
                        "Share the selected window", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                    if (permission != MessageBoxResult.Yes)
                    {
                        Status("Window sharing was declined.");
                        return;
                    }
                    sharing = (target, connection);
                }
                Status("Capturing the selected window…");
                frame = await WindowCapture.GetFrameAsync(target, operation.Token);
            }

            if (!Native.IsExpectedForeground(target))
                throw new InvalidOperationException("Focus the selected window or OpenChute and try again.");

            Status("Reading available controls…");
            IReadOnlyList<ControlSnapshot> controls;
            try
            {
                controls = await Task.Run(() => WindowAutomation.Read(target, bounds, operation.Token), operation.Token)
                    .WaitAsync(TimeSpan.FromSeconds(10), operation.Token);
            }
            catch (Exception error) when ((error is TimeoutException or COMException or
                System.Windows.Automation.ElementNotAvailableException) && connection != Connection.Demo)
            {
                controls = [];
            }

            var request = new TurnRequest(prompt, mode, frame?.Encode(), [.. controls.Select(item => item.Control)]);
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
            if (!gate.IsCurrent(operation.Turn))
                return;
            if (!target.TryGetBounds(out var latest) || latest != bounds || Native.Title(target.Handle) != title)
                throw new InvalidOperationException("The selected window changed. Send a fresh request.");

            var control = controls.SingleOrDefault(item => item.Control.Id == proposal.ControlId);
            highlightBounds = control?.Control.Bounds ?? proposal.Rectangle;
            if (frame is not null)
            {
                SnapshotImage.Source = frame.Image;
                SnapshotImage.Visibility = Visibility.Visible;
            }
            Status(proposal.Kind == "point" && Native.GetForegroundWindow() != target.Handle
                ? proposal.Message + " Switch to the selected window to see the highlight."
                : proposal.Message);

            if (proposal.IsAction && control is not null)
            {
                if (foregroundHook == 0)
                    throw new InvalidOperationException("Windows could not monitor focus changes. Use Guide mode.");
                review = new(operation.Turn, target, bounds, title, proposal, control);
                ReviewTarget.Text = $"{title} · {control.Control.Name}";
                ReviewValue.Text = proposal.Kind == "invoke" ? "Click this button once." :
                    "Replace the contents of this field with the exact text below.";
                ReplacementPreview.Text = proposal.Text ?? "";
                ReplacementPreview.Visibility = proposal.Text is null ? Visibility.Collapsed : Visibility.Visible;
                ReviewPanel.Visibility = Visibility.Visible;
            }
            CheckTarget();
        }
        catch (Exception error)
        {
            ReportError(error, operation);
        }
        finally
        {
            if (highlightBounds is null && review is null && gate.IsCurrent(operation.Turn))
            {
                monitoredTarget = null;
                monitoredBounds = null;
            }
            FinishOperation(operation);
        }
    }

    private async void Approve_Click(object sender, RoutedEventArgs args)
    {
        if (review is not { } selected || !gate.IsCurrent(selected.Turn))
            return;
        if (dispatch is { IsCompleted: false })
        {
            Status("Windows is still processing the previous action.");
            return;
        }

        ClearReview();
        var operation = new Operation(selected.Turn, new CancellationTokenSource(TimeSpan.FromSeconds(12)));
        work = operation.Source;
        int claimed = 0;
        try
        {
            Status("Checking the target and applying the approved action…");
            var task = Task.Run(() =>
            {
                return WindowAutomation.Dispatch(selected.Target, selected.Bounds, selected.WindowTitle, selected.Control,
                    selected.Proposal, () =>
                    {
                        if (!gate.TryDispatch(selected.Turn))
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
            if (gate.IsCurrent(operation.Turn))
                Status(applied ? "Action applied." : "The control or window changed. Ask again to review a fresh action.");
        }
        catch (Exception error)
        {
            if (gate.IsCurrent(operation.Turn))
                Status(Volatile.Read(ref claimed) == 1 ? "Windows did not confirm the result. Check the selected window before trying again."
                    : ErrorMessage(error));
        }
        finally
        {
            if (gate.IsCurrent(operation.Turn))
                CancelVisuals();
            FinishOperation(operation);
        }
    }

    private void ForegroundChanged(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint timestamp)
    {
        if (monitoredTarget is not { } target || window == target.Handle)
            return;

        Native.GetWindowThreadProcessId(window, out int pid);
        if (pid == Environment.ProcessId)
            return;

        // Windows can focus the task switcher on the way to the selected window.
        // Keep finished guidance available, while hiding it whenever the target isn't foreground.
        if (work is null && review is null && highlightBounds is not null)
        {
            if (highlight.IsVisible)
                highlight.Hide();
            return;
        }

        gate.Invalidate();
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

        if (highlightBounds is { } rect && Native.GetForegroundWindow() == target.Handle)
            highlight.Position(bounds, rect);
        else if (highlight.IsVisible)
            highlight.Hide();
    }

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
        return new(gate.Begin(), source);
    }

    private void FinishOperation(Operation operation)
    {
        if (work == operation.Source)
        {
            work = null;
            AskButton.IsEnabled = true;
        }
        operation.Source.Dispose();
    }

    private void CancelTurn()
    {
        gate.Invalidate();
        work?.Cancel();
        work = null;
        AskButton.IsEnabled = true;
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
        SnapshotImage.Visibility = Visibility.Collapsed;
    }

    private void ClearReview()
    {
        review = null;
        highlightBounds = null;
        if (highlight.IsVisible)
            highlight.Hide();
        ReviewPanel.Visibility = Visibility.Collapsed;
        ReviewTarget.Text = "";
        ReviewValue.Text = "";
        ReplacementPreview.Text = "";
    }

    private void Status(string message) => StatusText.Text = message;

    private void ReportError(Exception error, Operation operation)
    {
        if (gate.IsCurrent(operation.Turn))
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
