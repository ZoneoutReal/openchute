using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using OpenChute.Core;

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
            await OnAutomationThread(() =>
            {
                var root = AutomationElement.FromHandle(assistant);
                var picker = Find(root, "Target window");
                ((ExpandCollapsePattern)picker.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
            }, token);
            await OnAutomationThread(() =>
            {
                var root = AutomationElement.FromHandle(assistant);
                var picker = Find(root, "Target window");
                var entry = Find(picker, "OpenChute QA Fixture");
                ((SelectionItemPattern)entry.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            }, token);

            await AskAsync("point to Increment", AssistantMode.Guide);
            await WaitForStatusAsync("Here is the control.");
            await AskAsync("click Increment", AssistantMode.Act);
            await WaitForStatusAsync("Click this control.");
            await InvokeAsync("Apply once");
            await WaitForStatusAsync("Action applied.");
            await WaitAsync(() => Find(AutomationElement.FromHandle(target), "Count: 1"), "fixture count of one", token);

            await AskAsync("type Text from packaged OpenChute", AssistantMode.Act);
            await WaitForStatusAsync("Fill this text field.");
            await InvokeAsync("Apply once");
            await WaitForStatusAsync("Action applied.");
            await OnAutomationThread(() =>
            {
                var notes = FindById(AutomationElement.FromHandle(target), "notes", ControlType.Edit);
                string value = GetValue(notes);
                if (value != "Text from packaged OpenChute")
                    throw new InvalidOperationException("The packaged app did not update the fixture text.");
            }, token);

            Console.WriteLine("PASS packaged OpenChute launched and exercised Guide, Act, approved click, and approved text edit.");

            Task AskAsync(string request, AssistantMode mode) => OnAutomationThread(() =>
            {
                var root = AutomationElement.FromHandle(assistant);
                var radio = FindById(root, mode == AssistantMode.Guide ? "GuideMode" : "ActMode", ControlType.RadioButton);
                if (radio.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
                    ((SelectionItemPattern)selection).Select();
                else
                {
                    radio.SetFocus();
                    if (Native.GetForegroundWindow() != assistant || !radio.Current.HasKeyboardFocus)
                        throw new InvalidOperationException($"Could not focus OpenChute’s {mode} radio button.");

                    keybd_event(0x20, 0, 0, 0);
                    keybd_event(0x20, 0, 2, 0);
                }

                var prompt = FindById(root, "PromptBox", ControlType.Edit);
                ((ValuePattern)prompt.GetCurrentPattern(ValuePattern.Pattern)).SetValue(request);
                var button = FindById(root, "AskButton", ControlType.Button);
                ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            }, token);

            Task InvokeAsync(string name) => OnAutomationThread(() =>
            {
                var button = AutomationElement.FromHandle(assistant).FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.NameProperty, name),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                    ?? throw new InvalidOperationException($"Button “{name}” was not available.");
                ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            }, token);

            Task<AutomationElement> WaitForStatusAsync(string expected) => WaitAsync(() =>
            {
                var root = AutomationElement.FromHandle(assistant);
                var status = root.FindFirst(TreeScope.Descendants, new PropertyCondition(
                    AutomationElement.AutomationIdProperty, "StatusText"));
                return status is not null && status.Current.Name.StartsWith(expected, StringComparison.Ordinal)
                    ? status : null!;
            }, $"OpenChute status “{expected}”", token);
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

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, nuint additionalInfo);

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
