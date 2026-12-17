using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using OpenChute.Core;

namespace OpenChute.DesktopTests;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Pass the path to OpenChute.Fixture.exe from an interactive Windows desktop.");
            return 2;
        }

        int result = 1;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await SmokeTestAsync(args[0]);
                result = 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
            }
            finally
            {
                app.Shutdown();
            }
        };
        app.Run();
        return result;
    }

    private static async Task SmokeTestAsync(string fixturePath)
    {
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        CancellationToken token = time.Token;
        using var fixture = Process.Start(new ProcessStartInfo(fixturePath) { UseShellExecute = false })
            ?? throw new InvalidOperationException("The fixture did not start.");
        try
        {
            DesktopWindow? selected = null;
            while (selected is null)
            {
                token.ThrowIfCancellationRequested();
                selected = DesktopWindow.Enumerate().SingleOrDefault(item => item.ProcessId == fixture.Id);
                if (selected is null)
                    await Task.Delay(100, token);
            }

            var target = selected;
            Require(target.TryGetBounds(out var bounds), "Fixture is visible");
            Require(Native.IsExpectedForeground(target), "Fixture is in the foreground");

            var frame = await WindowCapture.GetFrameAsync(target, token);
            Require(frame.Image.PixelWidth == bounds.Width && frame.Image.PixelHeight == bounds.Height,
                "Captured only the selected fixture at its physical size");

            var controls = await ReadAsync();
            Require(!controls.Any(item => item.Control.Name == "Test password"), "Omitted password field");
            var countButton = controls.Single(item => item.Control.Name == "Increment");
            var notes = controls.Single(item => item.Control.Name == "Test notes");

            var guide = await new OfflineAssistant().ProposeAsync(
                new("point to Increment", AssistantMode.Guide, null, [.. controls.Select(item => item.Control)]), token);
            Require(guide.Kind == "point" && guide.ControlId == countButton.Control.Id, "Offline guide matches real control");

            var gate = new TurnGate();
            var anAction = new Proposal("invoke", "Click", countButton.Control.Id, null, null);
            long turn = gate.Begin();
            Require(await DispatchAsync(countButton, anAction, turn), "Invoked Increment on the selected window");
            Require(!await DispatchAsync(countButton, anAction, turn), "Rejected duplicate approval");
            Require(await WaitForValueAsync("Count: 1", null), "Fixture counter changed exactly once");

            const string replacement = "Second line follows\r\nA parachute 🪂";
            var edit = new Proposal("set_text", "Replace text", notes.Control.Id, replacement, null);
            Require(await DispatchAsync(notes, edit, gate.Begin()), "Set the real editable field");
            Require(await WaitForValueAsync(null, replacement), "Fixture retained multiline Unicode text");
            Require(!await DispatchAsync(notes, edit, gate.Begin()), "Rejected a stale approval after the field changed");

            long stopped = gate.Begin();
            gate.Invalidate();
            Require(!await DispatchAsync(countButton, anAction, stopped), "Stop prevented an undispatched click");

            Task<bool> DispatchAsync(ControlSnapshot snapshot, Proposal proposal, long generation) => Task.Run(() =>
                WindowAutomation.Dispatch(target, bounds, target.Title, snapshot, proposal,
                    () => gate.TryDispatch(generation), token), token);

            Task<IReadOnlyList<ControlSnapshot>> ReadAsync() =>
                Task.Run(() => WindowAutomation.Read(target, bounds, token), token);

            async Task<bool> WaitForValueAsync(string? label, string? expectedValue)
            {
                for (var attempt = 0; attempt < 15; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    var matches = await Task.Run(() =>
                    {
                        var root = AutomationElement.FromHandle(target.Handle);
                        if (label is not null)
                            return root.FindFirst(TreeScope.Descendants,
                                new PropertyCondition(AutomationElement.NameProperty, label)) is not null;
                        var field = root.FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "notes"));
                        return field is not null && field.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
                            && pattern is ValuePattern value && value.Current.Value == expectedValue;
                    }, token);
                    if (matches)
                        return true;
                    await Task.Delay(100, token);
                }
                return false;
            }
        }
        finally
        {
            if (!fixture.HasExited)
                fixture.CloseMainWindow();
        }
    }

    private static void Require(bool pass, string description)
    {
        Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {description}");
        if (!pass)
            throw new InvalidOperationException(description);
    }
}
