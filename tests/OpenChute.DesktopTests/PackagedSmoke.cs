using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace OpenChute.DesktopTests;

internal static class PackagedSmoke
{
    internal static async Task RunAsync(string appPath, string fixturePath)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = timeout.Token;
        using var fixture = Launch(fixturePath);
        Process? app = null;
        try
        {
            var startupTime = TimeSpan.FromSeconds(90);
            nint target = await WaitAsync(() => FindWindow(fixture), "fixture window", token, startupTime);
            app = Launch(appPath);
            nint assistant = await WaitAsync(() => FindWindow(app), "OpenChute window", token, startupTime);
            await WaitForPhaseAsync("Ready");
            var initialBounds = AutomationElement.FromHandle(assistant).Current.BoundingRectangle;
            if (initialBounds.Width > 160 || initialBounds.Height > 140)
                throw new InvalidOperationException("OpenChute did not start with a compact indicator.");

            await TestHoverAsync();
            Console.WriteLine("PASS hover controls and dismissal grace period.");

            await AskAsync("point to Increment");
            await WaitForPhaseAsync("Done");
            Console.WriteLine("PASS typed guidance.");
            await AskAsync("click Increment");
            await WaitForPhaseAsync("Review");
            await OpenReviewAsync();
            await InvokeAsync("Apply once");
            await WaitForPhaseAsync("Done");
            await WaitAsync(() => Find(AutomationElement.FromHandle(target), "Count: 1"), "fixture count of one", token);
            Console.WriteLine("PASS approved native click.");

            await AskAsync("type Text from packaged OpenChute");
            await WaitForPhaseAsync("Review");
            await OpenReviewAsync();
            await InvokeAsync("Apply once");
            await WaitForPhaseAsync("Done");
            await OnAutomationThread(() =>
            {
                var notes = FindById(AutomationElement.FromHandle(target), "notes", ControlType.Edit);
                string value = GetValue(notes);
                if (value != "Text from packaged OpenChute")
                    throw new InvalidOperationException("The packaged app did not update the fixture text.");
            }, token);

            await CloseFromHoverAsync();
            Console.WriteLine("PASS compact indicator, hover grace period, on-demand typing, guide, approved click, approved edit, and hover close.");

            AutomationElement? HoverControl(string id)
            {
                var element = AutomationElement.FromHandle(assistant).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                return element is not null && !element.Current.IsOffscreen ? element : null;
            }

            Task<bool> WaitForHoverAsync(bool visible) => WaitAsync(() =>
                (HoverControl("HoverMicButton") is not null) == visible &&
                (HoverControl("HoverCloseButton") is not null) == visible,
                visible ? "hover buttons" : "hidden hover buttons", token);

            async Task PointerAtIndicatorAsync()
            {
                await OnAutomationThread(() =>
                {
                    var indicator = FindById(AutomationElement.FromHandle(assistant), "IndicatorButton", ControlType.Button);
                    var rect = indicator.Current.BoundingRectangle;
                    SetCursorPos((int)(rect.X + rect.Width / 2), (int)(rect.Y + 20));
                }, token);
                await WaitForHoverAsync(true);
            }

            async Task TestHoverAsync()
            {
                SetCursorPos((int)initialBounds.X, (int)initialBounds.Bottom + 70);
                await WaitForHoverAsync(false);
                await PointerAtIndicatorAsync();
                var mic = await WaitAsync(() => HoverControl("HoverMicButton"), "microphone hover control", token)
                    ?? throw new InvalidOperationException("Microphone hover control did not appear.");
                var micBounds = mic.Current.BoundingRectangle;
                // Move into the blank space immediately above the microphone. The buttons
                // should remain available long enough for a normal cursor movement.
                SetCursorPos((int)(micBounds.X + micBounds.Width / 2), (int)micBounds.Y - 4);
                await Task.Delay(250, token);
                if (HoverControl("HoverMicButton") is null)
                    throw new InvalidOperationException("Hover controls disappeared before the grace period elapsed.");
                SetCursorPos((int)(micBounds.X + micBounds.Width / 2), (int)(micBounds.Y + micBounds.Height / 2));
                await Task.Delay(650, token);
                if (HoverControl("HoverCloseButton") is null)
                    throw new InvalidOperationException("Hover controls dismissed while the pointer was over a button.");
                SetCursorPos((int)initialBounds.X, (int)initialBounds.Bottom + 70);
                await WaitForHoverAsync(false);
                var finalBounds = AutomationElement.FromHandle(assistant).Current.BoundingRectangle;
                if (initialBounds != finalBounds)
                    throw new InvalidOperationException("Hover moved or resized the activity indicator.");
            }

            async Task CloseFromHoverAsync()
            {
                await PointerAtIndicatorAsync();
                var close = await WaitAsync(() => HoverControl("HoverCloseButton"), "close hover control", token)
                    ?? throw new InvalidOperationException("Close hover control did not appear.");
                var rect = close.Current.BoundingRectangle;
                SetCursorPos((int)(rect.X + rect.Width / 2), (int)(rect.Y + rect.Height / 2));
                await Task.Delay(100, token);
                mouse_event(2, 0, 0, 0, 0);
                mouse_event(4, 0, 0, 0, 0);
                await app.WaitForExitAsync(token);
            }

            async Task AskAsync(string request)
            {
                await OnAutomationThread(() =>
                {
                    Native.SetForegroundWindow(target);
                    if (Native.GetForegroundWindow() != target)
                    {
                        var window = AutomationElement.FromHandle(target).Current.BoundingRectangle;
                        SetCursorPos((int)(window.X + window.Width / 2), (int)(window.Y + 13));
                        mouse_event(2, 0, 0, 0, 0);
                        mouse_event(4, 0, 0, 0, 0);
                    }
                    if (Native.GetForegroundWindow() != target)
                        throw new InvalidOperationException("The test fixture could not receive foreground focus.");
                    keybd_event(0x11, 0, 0, 0);
                    keybd_event(0x12, 0, 0, 0);
                    Press(0x54);
                    keybd_event(0x12, 0, 2, 0);
                    keybd_event(0x11, 0, 2, 0);
                }, token);
                await WaitForPhaseAsync("Typing");
                await OnAutomationThread(() =>
                {
                    var prompt = FindById(AutomationElement.FromHandle(assistant), "PromptBox", ControlType.Edit);
                    prompt.SetFocus();
                    ((ValuePattern)prompt.GetCurrentPattern(ValuePattern.Pattern)).SetValue(request);
                    if (Native.GetForegroundWindow() != assistant)
                        throw new InvalidOperationException("The explicit text composer could not receive foreground focus.");
                    Press(0x0D);
                }, token);
            }

            Task OpenReviewAsync() => OnAutomationThread(() =>
            {
                var indicator = FindById(AutomationElement.FromHandle(assistant), "IndicatorButton", ControlType.Button);
                ((InvokePattern)indicator.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            }, token);

            Task InvokeAsync(string name) => OnAutomationThread(() =>
            {
                var button = AutomationElement.FromHandle(assistant).FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.NameProperty, name),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                    ?? throw new InvalidOperationException($"Button “{name}” was not available.");
                ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            }, token);

            async Task<AutomationElement> WaitForPhaseAsync(string expected)
            {
                string observed = "unavailable";
                try
                {
                    return await WaitAsync(() =>
                    {
                        var root = AutomationElement.FromHandle(assistant);
                        var indicator = root.FindFirst(TreeScope.Descendants, new PropertyCondition(
                            AutomationElement.AutomationIdProperty, "IndicatorButton"));
                        observed = indicator?.Current.ItemStatus ?? "unavailable";
                        return indicator is not null && observed == expected ? indicator : null!;
                    }, $"OpenChute phase “{expected}”", token);
                }
                catch (InvalidOperationException error)
                {
                    throw new InvalidOperationException($"Expected {expected}; last observed phase was {observed}.", error);
                }
            }
        }
        finally
        {
            using (app)
                if (app is { HasExited: false })
                    app.CloseMainWindow();
            if (!fixture.HasExited)
                fixture.CloseMainWindow();
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    private static void Press(byte key)
    {
        keybd_event(key, 0, 0, 0);
        keybd_event(key, 0, 2, 0);
    }

    private static Process Launch(string path)
    {
        string executable = Path.GetFullPath(path);
        return Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        }) ?? throw new InvalidOperationException($"Could not launch {Path.GetFileName(path)}.");
    }

    private static nint FindWindow(Process process)
    {
        process.Refresh();
        if (process.HasExited)
            throw new InvalidOperationException($"Process {process.Id} exited with code {process.ExitCode} before opening a window.");
        return process.MainWindowHandle;
    }

    private static AutomationElement Find(AutomationElement parent, string name) =>
        parent.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name))
        ?? throw new InvalidOperationException($"Control “{name}” was not available.");

    private static AutomationElement FindById(AutomationElement parent, string id, ControlType type) =>
        parent.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, id),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
        ?? throw new InvalidOperationException($"Control “{id}” was not available.");

    private static string GetValue(AutomationElement control) =>
        ((ValuePattern)control.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

    private static Task OnAutomationThread(Action action, CancellationToken token) =>
        Task.Run(action, token).WaitAsync(token);

    private static async Task<T> WaitAsync<T>(Func<T> probe, string description, CancellationToken token,
        TimeSpan? timeout = null)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < (timeout ?? TimeSpan.FromSeconds(15)))
        {
            try
            {
                var value = await Task.Run(probe, token).WaitAsync(token);
                if (!EqualityComparer<T>.Default.Equals(value, default!))
                    return value;
            }
            catch (ElementNotAvailableException)
            {
                // The window is still laying out its controls.
            }
            await Task.Delay(200, token);
        }

        throw new InvalidOperationException($"Timed out waiting for {description}.");
    }
}
