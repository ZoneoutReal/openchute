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

            await AskAsync("point to Increment");
            await WaitForPhaseAsync("Done");
            await AskAsync("click Increment");
            await WaitForPhaseAsync("Review");
            await OpenReviewAsync();
            await InvokeAsync("Apply once");
            await WaitForPhaseAsync("Done");
            await WaitAsync(() => Find(AutomationElement.FromHandle(target), "Count: 1"), "fixture count of one", token);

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

            Console.WriteLine("PASS compact indicator, on-demand typing, guide, approved click, and approved edit.");

            async Task AskAsync(string request)
            {
                await OnAutomationThread(() =>
                {
                    Native.SetForegroundWindow(target);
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

            Task<AutomationElement> WaitForPhaseAsync(string expected) => WaitAsync(() =>
            {
                var root = AutomationElement.FromHandle(assistant);
                var indicator = root.FindFirst(TreeScope.Descendants, new PropertyCondition(
                    AutomationElement.AutomationIdProperty, "IndicatorButton"));
                return indicator is not null && indicator.Current.ItemStatus == expected ? indicator : null!;
            }, $"OpenChute phase “{expected}”", token);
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
