using System.Text.Json;
using OpenChute.Core;

namespace OpenChute.Tests;

public sealed class WorkflowTests
{
    private static TurnRequest Request => new("Open the queue and draft a note", AssistantMode.Assist, null,
        [new("1", "Radiology queue details", true, false, new(100, 100, 100, 50))],
        Workflow: true, Windows: [new("w1", "Other workspace", "notepad")], Apps: [new("notepad", "Notepad")]);

    [Fact]
    public void WorkflowCommandsStayWithinTheAdvertisedScope()
    {
        new Proposal("switch_window", "Switch workspace", null, null, null, true, "w1").Validate(Request);
        Assert.Throws<InvalidDataException>(() => new Proposal("switch_window", "Switch workspace", null, null, null, true, "unknown").Validate(Request));
        Assert.Throws<InvalidDataException>(() => new Proposal("launch_app", "Launch tool", null, null, null, true, AppId: "powershell").Validate(Request));
        Assert.Throws<InvalidDataException>(() => new Proposal("keypress", "Open system shell", null, "Win+R", null, true).Validate(Request));
        Assert.Throws<InvalidDataException>(() => new Proposal("click", "Click", null, null, new(1000, 0, 1, 1)).Validate(Request));
        Assert.Throws<InvalidDataException>(() => new Proposal("scroll", "Scroll", null, null, new(10, 10, 90, 90), true, Scroll: 99).Validate(Request));
    }

    [Fact]
    public void RoutineNavigationAndSensitiveActionsHaveDifferentApprovalRequirements()
    {
        var click = new Proposal("invoke", "Open details", "1", null, null, true);
        Assert.Equal(ApprovalRequirement.Automatic, ActionApproval.Classify(click, "Radiology queue details", true));
        Assert.Equal(ApprovalRequirement.Review, ActionApproval.Classify(click, "Submit change", true));
        Assert.Equal(ApprovalRequirement.Blocked, ActionApproval.Classify(click, "Password", true));
        Assert.Equal(ApprovalRequirement.Review, ActionApproval.Classify(click, "Radiology queue details", false));
    }

    [Fact]
    public void OfficePaletteAndChartActionsRespectAppScopeAndUserPreferences()
    {
        var click = new Proposal("click", "Choose color", "1", null, null, true);
        Assert.Equal(ApprovalRequirement.Automatic, ActionApproval.Classify(click, "Light Red 2", true, true));
        Assert.Equal(ApprovalRequirement.Automatic, ActionApproval.Classify(click, "Insert Chart", true, true));
        Assert.Equal(ApprovalRequirement.Review, ActionApproval.Classify(click, "Light Red 2", true));
        Assert.Equal(ApprovalRequirement.Review, ActionApproval.Classify(click, "Light Red 2", false, true));
        Assert.Equal(ApprovalRequirement.Review, ActionApproval.Classify(click, "Submit", true, true));
        Assert.Equal(ApprovalRequirement.Blocked, ActionApproval.Classify(click, "Password", true, true));
        Assert.True(DesktopKeys.IsAllowed("Ctrl+M"));
        var cut = new Proposal("keypress", "Cut selected shape", null, "Ctrl+X", null, true);
        Assert.True(DesktopKeys.IsAllowed("Ctrl+X"));
        Assert.Equal(ApprovalRequirement.Review, ActionApproval.Classify(cut, null, true, true));
        Assert.Equal(ApprovalRequirement.Blocked, ActionApproval.Classify(cut, null, true));
    }

    [Fact]
    public void EachStepCanDispatchOnceAndInterruptInvalidatesAllPendingSteps()
    {
        var gate = new TurnGate();
        long turn = gate.Begin();
        Assert.True(gate.TryDispatch(turn, 0));
        Assert.False(gate.TryDispatch(turn, 0));
        Assert.True(gate.TryDispatch(turn, 1));
        Assert.False(gate.TryDispatch(turn, 0));
        gate.Invalidate();
        Assert.False(gate.TryDispatch(turn, 2));
    }

    [Fact]
    public void TypingRegionCanVerifyFocusWithoutBecomingAPointerAction()
    {
        var rect = new FrameRectangle(10, 20, 300, 400);
        var type = new Proposal("type_text", "Append a decision", null, "Decision", rect, true);
        Assert.Equal(rect, type.Validate(Request).Rectangle);
        Assert.Null((type with { Rectangle = new(0, 0, 0, 0) }).Validate(Request).Rectangle);
        Assert.Throws<InvalidDataException>(() => (type with { Rectangle = new(0, 0, 1001, 10) }).Validate(Request));
        var invalidSetText = new Proposal("set_text", "Append", null, "Decision", rect, true);
        var error = Assert.Throws<InvalidDataException>(() => invalidSetText.Validate(Request));
        Assert.Contains("CanSetText=true", error.Message);
        Assert.Contains("type_text", ProposalRetry.For(error, 0)!.Feedback);
    }

    [Fact]
    public void AnnotationCoordinatesAndCountAreBounded()
    {
        var shape = new ScreenAnnotation("arrow", new(20, 30, 40, 50), new(200, 300), "Gate", "orange");
        new Proposal("annotate", "Look here", null, null, null, Annotations: [shape]).Validate(Request);
        new Proposal("annotate", "Look here", null, null, null,
            Annotations: [shape with { Rectangle = new(20, 30, 0, 0) }]).Validate(Request);
        Assert.Throws<InvalidDataException>(() => new Proposal("annotate", "Look here", null, null, null,
            Annotations: [shape with { End = new(1001, 50) }]).Validate(Request));
    }

    [Fact]
    public void CanvasPointCoordinatesNormalizeIntoAValidObservationRegion()
    {
        var drag = new Proposal("drag", "Select the row", null, null, new(100, 406, 0, 0), true,
            End: new(630, 406)).Validate(Request);
        Assert.Equal(new FrameRectangle(96, 402, 8, 8), drag.Rectangle);
        Assert.Equal(100, drag.Rectangle!.X + drag.Rectangle.Width / 2);
        Assert.Equal(Request.Controls[0].Bounds, new Proposal("click", "Open details", "1", null,
            null, true).Validate(Request).Rectangle);
        Assert.Equal(-2, new Proposal("scroll", "Scroll", null, null, new(100, 200, 0, 0),
            Scroll: -240).Validate(Request).Scroll);
        Assert.Throws<InvalidDataException>(() => new Proposal("click", "Outside window", null, null,
            new(1000, 406, 0, 0), true).Validate(Request));
        Assert.Throws<InvalidDataException>(() => new Proposal("click", "Invalid bounds", null, null,
            new(100, 406, -1, 0), true).Validate(Request));
        new Proposal("keypress", "Select the line", null, "Shift+End", null, true).Validate(Request);
        Assert.Throws<InvalidDataException>(() => new Proposal("keypress", "Open shell", null, "Win+R", null, true).Validate(Request));
    }

    [Fact]
    public void RealtimeCallsNeedCurrentCompletedSpeechAndCannotReplay()
    {
        var tracker = new RealtimeTurnTracker();
        const string created = """{"type":"response.created","response":{"id":"r1"}}""";
        const string done = """{"type":"response.done","response":{"id":"r1","status":"completed","output":[{"type":"function_call","name":"submit_request","call_id":"c1","arguments":"{\"request\":\"Inspect radiology\"}"}]}}""";
        Assert.Null(Observe(created).Request);
        Assert.Null(Observe(done).Request);
        Assert.True(Observe("""{"type":"input_audio_buffer.speech_started"}""").SpeechStarted);
        Observe("""{"type":"input_audio_buffer.speech_stopped"}""");
        Observe(created);
        Assert.Equal("Inspect radiology", Observe(done).Request);
        Assert.Null(Observe(done).Request);
        Observe("""{"type":"input_audio_buffer.speech_started"}""");
        Observe("""{"type":"input_audio_buffer.speech_stopped"}""");
        Observe(created);
        Observe("""{"type":"input_audio_buffer.speech_started"}""");
        Assert.Null(Observe(done).Request);

        RealtimeTurnUpdate Observe(string json)
        {
            using var document = JsonDocument.Parse(json);
            return tracker.Observe(document.RootElement);
        }
    }

    [Fact]
    public void PcmResamplingIsContinuousAcrossInputChunks()
    {
        var converter = new PcmStreamConverter(48000);
        int bytes = 0;
        for (int i = 0; i < 100; i++)
            bytes += converter.Convert(new float[480]).Length;
        Assert.Equal(48000, bytes);
    }

    [Fact]
    public async Task ConversationalTextStreamsWithoutExposingActionJsonOrBrokenEscapes()
    {
        var partials = new List<string>();
        using var answer = StreamFor("{\"kind\":\"answer\",\"message\":\"First", "\\nNext\\", "\"hold\\\"\"}");
        string result = await OpenAiAssistant.ReadCompletedOutputAsync(answer, CancellationToken.None, partials.Add);
        Assert.Equal(new[] { "First", "First\nNext", "First\nNext\"hold\"" }, partials);
        Assert.Contains("answer", result);
        partials.Clear();
        using var action = StreamFor("{\"kind\":\"invoke\",\"message\":\"Open details\"}");
        await OpenAiAssistant.ReadCompletedOutputAsync(action, CancellationToken.None, partials.Add);
        Assert.Empty(partials);

        static MemoryStream StreamFor(params string[] deltas)
        {
            var events = deltas.Select(delta => JsonSerializer.Serialize(new { type = "response.output_text.delta", delta })).ToList();
            events.Add(JsonSerializer.Serialize(new
            {
                type = "response.completed", response = new
                {
                    output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = string.Concat(deltas) } } } }
                }
            }));
            return new MemoryStream(System.Text.Encoding.UTF8.GetBytes(string.Concat(events.Select(item => $"data: {item}\n\n"))));
        }
    }
}
