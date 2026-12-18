using System.Text.Json;
using OpenChute.Core;

namespace OpenChute.Tests;

public sealed class AssistantTests
{
    private static readonly FrameRectangle Bounds = new(100, 200, 120, 110);
    private static readonly WindowControl Seven = new("1", "Seven", true, false, Bounds);
    private static readonly WindowControl Notes = new("2", "Test notes", false, true, Bounds);

    [Fact]
    public async Task OfflineGuidePointsWithoutAction()
    {
        var turn = Request("click Seven", AssistantMode.Guide);
        var result = await new OfflineAssistant().ProposeAsync(turn, CancellationToken.None);
        Assert.Equal("point", result.Kind);
        Assert.Equal("1", result.ControlId);
        Assert.False(result.IsAction);
    }

    [Fact]
    public async Task OfflineActResolvesOnlyTheNamedControl()
    {
        var turn = Request("click Seven", AssistantMode.Act);
        var result = await new OfflineAssistant().ProposeAsync(turn, CancellationToken.None);
        Assert.Equal("invoke", result.Kind);
        Assert.Equal("1", result.ControlId);
    }

    [Fact]
    public async Task DuplicateNamesDoNotResolveToAnAction()
    {
        var turn = Request("click Seven", AssistantMode.Act) with
        {
            Controls = [Seven, Seven with { Id = "3" }]
        };
        var result = await new OfflineAssistant().ProposeAsync(turn, CancellationToken.None);
        Assert.Equal("answer", result.Kind);
    }

    [Fact]
    public async Task OfflineClickOnAControlWithoutInvokeOnlyPoints()
    {
        var turn = Request("click Test notes", AssistantMode.Act);
        var result = await new OfflineAssistant().ProposeAsync(turn, CancellationToken.None);
        Assert.Equal("point", result.Kind);
        Assert.Equal(Notes.Id, result.ControlId);
        Assert.False(result.IsAction);
    }

    [Fact]
    public async Task OfflineTextPreservesUnicodeAndLineBreaks()
    {
        const string text = "Line one\nLine two 🪂  ";
        var result = await new OfflineAssistant().ProposeAsync(Request("type " + text, AssistantMode.Act), CancellationToken.None);
        Assert.Equal("2", result.ControlId);
        Assert.Equal(text, result.Text);
    }

    [Fact]
    public async Task OfflineTextWithoutAnEditableControlLeavesTheWindowAlone()
    {
        var turn = Request("type hello", AssistantMode.Act) with { Controls = [Seven] };
        var result = await new OfflineAssistant().ProposeAsync(turn, CancellationToken.None);
        Assert.Equal("answer", result.Kind);
        Assert.Null(result.ControlId);
        Assert.Null(result.Text);
    }

    [Fact]
    public async Task AssistUsesOneComposerForGuidanceAndActions()
    {
        var assistant = new OfflineAssistant();
        var guide = await assistant.ProposeAsync(Request("point to Seven", AssistantMode.Assist), CancellationToken.None);
        var action = await assistant.ProposeAsync(Request("click Seven", AssistantMode.Assist), CancellationToken.None);
        Assert.Equal("point", guide.Kind);
        Assert.Equal("invoke", action.Kind);
    }

    [Fact]
    public async Task OfflineAssistDoesNotGuessAmongEditableFields()
    {
        var request = Request("type hold", AssistantMode.Assist) with
        {
            Controls = [Notes, Notes with { Id = "3", Name = "Change ticket reference" }]
        };
        var result = await new OfflineAssistant().ProposeAsync(request, CancellationToken.None);
        Assert.Equal("answer", result.Kind);
        Assert.Null(result.ControlId);
    }

    [Fact]
    public void GuideCanRenderAnArchitectureAnswerBeyondTheOldMessageLimit()
    {
        var request = Request("Review the proposed cutover", AssistantMode.Assist);
        var proposal = new Proposal("answer", new string('a', 1859), null, null, null);
        Assert.Same(proposal, proposal.Validate(request));
        var error = Assert.Throws<InvalidDataException>(() =>
            (proposal with { Message = new string('a', 6001) }).Validate(request));
        Assert.Contains("too long", error.Message);
    }

    [Fact]
    public void GuideRejectsAnInvokeAndActRejectsUnknownControls()
    {
        var approval = new Proposal("invoke", "Click Seven", "1", null, null);
        Assert.Throws<InvalidDataException>(() => approval.Validate(Request("click", AssistantMode.Guide)));
        Assert.Throws<InvalidDataException>(() =>
            (approval with { ControlId = "6" }).Validate(Request("click", AssistantMode.Act)));
    }

    [Fact]
    public void ActionsRejectAControlThatLacksTheRequestedPattern()
    {
        var proposal = new Proposal("set_text", "Type", "1", "Hello", null);
        Assert.Throws<InvalidDataException>(() => proposal.Validate(Request("type", AssistantMode.Act)));
    }

    [Theory]
    [InlineData(-1, 0, 1, 1)]
    [InlineData(1000, 0, 1, 1)]
    [InlineData(999, 0, 2, 1)]
    [InlineData(0, 0, 0, 1)]
    [InlineData(0, 0, int.MaxValue, 1)]
    [InlineData(10, 999, 10, 2)]
    public void HighlightsRejectOutOfFrameCoordinates(int x, int y, int width, int height)
    {
        var proposal = new Proposal("point", "Look here", null, null, new(x, y, width, height));
        Assert.Throws<InvalidDataException>(() => proposal.Validate(Request("point", AssistantMode.Guide)));
    }

    [Fact]
    public void CompletionRejectsHiddenOrOmittedFields()
    {
        Assert.Throws<JsonException>(() =>
            Proposal.Parse("""{"kind":"answer","message":"ok","control_id":null,"text":null}""", Request("do it")));
        Assert.Throws<JsonException>(() =>
            Proposal.Parse("""{"kind":"answer","message":"ok","control_id":null,"text":null,"rect":null,"tool":"other"}""",
                Request("do it")));
    }

    [Fact]
    public void TextRejectsControlCharactersAndOversizeOutput()
    {
        var proposal = new Proposal("set_text", "Type", "2", "\u001bhello", null);
        Assert.Throws<InvalidDataException>(() => proposal.Validate(Request("type", AssistantMode.Act)));
        Assert.Throws<InvalidDataException>(() => (proposal with { Text = new string('a', 4001) })
            .Validate(Request("type", AssistantMode.Act)));
    }

    [Fact]
    public void CancellationInvalidatesApprovalAndLaterReplies()
    {
        var gate = new TurnGate();
        long first = gate.Begin();
        gate.Invalidate();
        Assert.False(gate.IsCurrent(first));
        Assert.False(gate.TryDispatch(first));
        long next = gate.Begin();
        Assert.True(gate.TryDispatch(next));
        Assert.False(gate.TryDispatch(next));
    }

    [Fact]
    public void StartingAnotherRequestInvalidatesAnUnclaimedApproval()
    {
        var gate = new TurnGate();
        long unclaimed = gate.Begin();
        long next = gate.Begin();

        Assert.False(gate.IsCurrent(unclaimed));
        Assert.False(gate.TryDispatch(unclaimed));
        Assert.True(gate.TryDispatch(next));
    }

    [Fact]
    public void ConcurrentApprovalOnlyDispatchesOnce()
    {
        var gate = new TurnGate();
        long turn = gate.Begin();
        int dispatched = 0;
        Parallel.For(0, 20, _ =>
        {
            if (gate.TryDispatch(turn))
                Interlocked.Increment(ref dispatched);
        });
        Assert.Equal(1, dispatched);
    }

    private static TurnRequest Request(string prompt, AssistantMode mode = AssistantMode.Guide) =>
        new(prompt, mode, null, [Seven, Notes]);

}
