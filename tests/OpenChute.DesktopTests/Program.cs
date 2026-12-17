using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using NAudio.Wave;
using OpenChute.Core;

namespace OpenChute.DesktopTests;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 1 && args is not ["--packaged", _, _])
        {
            Console.Error.WriteLine("Run from an interactive Windows desktop. Pass a fixture path, --microphone, " +
                "or --packaged followed by the OpenChute and fixture executable paths.");
            return 2;
        }

        int result = 1;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                if (args is ["--packaged", var appPath, var fixturePath])
                    await PackagedSmoke.RunAsync(appPath, fixturePath);
                else if (args[0] == "--microphone")
                    await MicrophoneTestAsync();
                else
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
        using var time = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        CancellationToken token = time.Token;
        using var fixture = Process.Start(new ProcessStartInfo(fixturePath) { UseShellExecute = false })
            ?? throw new InvalidOperationException("The fixture did not start.");
        try
        {
            Console.WriteLine("Bring the fixture to the foreground when it opens.");
            DesktopWindow? target;
            do
            {
                token.ThrowIfCancellationRequested();
                target = DesktopWindow.Enumerate().SingleOrDefault(item => item.ProcessId == fixture.Id);
                if (target is not null && Native.GetForegroundWindow() == target.Handle)
                    break;
                await Task.Delay(100, token);
            }
            while (true);

            Require(target.TryGetBounds(out var bounds), "Fixture is visible");
            Require(Native.IsExpectedForeground(target), "Fixture is in the foreground");

            var frame = await WindowCapture.GetFrameAsync(target, token);
            Require(frame.Image.PixelWidth == bounds.Width && frame.Image.PixelHeight == bounds.Height,
                "Captured only the selected fixture at its physical size");

            var controls = await ReadAsync();
            Require(!controls.Any(item => item.Control.Name == "Test password"), "Omitted password field");
            var countButton = controls.Single(item => item.Control.Name == "Increment");
            var notes = controls.Single(item => item.AutomationId == "notes");
            Require(countButton.Control.CanInvoke, "Offered the Increment button once");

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

    private static async Task MicrophoneTestAsync()
    {
        using var microphone = new Microphone();
        Console.WriteLine("Recording for six seconds. Speak a short test phrase or play a synthetic sample.");
        microphone.Start();
        await Task.Delay(TimeSpan.FromSeconds(6));
        byte[] wave = await microphone.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Require(wave.Length > 44, "OpenChute captured a non-silent microphone sample");

        using var buffer = new MemoryStream(wave);
        using var recording = new WaveFileReader(buffer);
        Require(recording.TotalTime >= TimeSpan.FromSeconds(1), "The captured WAV contains audio");
        Console.WriteLine($"{recording.WaveFormat.SampleRate} Hz, {recording.WaveFormat.Channels} channel(s), " +
            $"{recording.TotalTime.TotalSeconds:F1} seconds. The recording stayed in memory.");
    }

    private static void Require(bool pass, string description)
    {
        Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {description}");
        if (!pass)
            throw new InvalidOperationException(description);
    }
}
