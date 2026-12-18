using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenChute.Core;

public enum AssistantMode { Guide, Act, Assist }

public sealed record FrameRectangle(
    [property: JsonRequired, JsonPropertyName("x")] int X,
    [property: JsonRequired, JsonPropertyName("y")] int Y,
    [property: JsonRequired, JsonPropertyName("width")] int Width,
    [property: JsonRequired, JsonPropertyName("height")] int Height)
{
    public bool IsValid => X is >= 0 and < 1000 && Y is >= 0 and < 1000 &&
        Width > 0 && Height > 0 && Width <= 1000 - X && Height <= 1000 - Y;
}

public sealed record WindowControl(string Id, string Name, bool CanInvoke, bool CanSetText, FrameRectangle Bounds);

public sealed record ConversationTurn(string Request, string Result);
public sealed record WindowChoice(string Id, string Title, string App);
public sealed record AppChoice(string Id, string Name);
public sealed record StepResult(int Step, string Action, string Target, string Result, string? Description = null);
public sealed record PriorWindowObservation(string Title, IReadOnlyList<WindowControl> Controls, string? ImageDataUrl);

public sealed record TurnRequest(
    string Prompt, AssistantMode Mode, string? ImageDataUrl, IReadOnlyList<WindowControl> Controls,
    ConversationTurn? PreviousTurn = null,
    bool Workflow = false,
    IReadOnlyList<StepResult>? Steps = null,
    IReadOnlyList<WindowChoice>? Windows = null,
    IReadOnlyList<AppChoice>? Apps = null,
    IReadOnlyList<ConversationTurn>? History = null,
    string? CustomInstructions = null,
    string? WindowTitle = null,
    string? ReasoningEffort = null,
    PriorWindowObservation? PriorWindow = null,
    string? PreviousProposalError = null);

public sealed record Proposal(
    [property: JsonRequired, JsonPropertyName("kind")] string Kind,
    [property: JsonRequired, JsonPropertyName("message")] string Message,
    [property: JsonRequired, JsonPropertyName("control_id")] string? ControlId,
    [property: JsonRequired, JsonPropertyName("text")] string? Text,
    [property: JsonRequired, JsonPropertyName("rect")] FrameRectangle? Rectangle,
    [property: JsonPropertyName("continue")] bool? ContinueWorkflow = null,
    [property: JsonPropertyName("window_id")] string? WindowId = null,
    [property: JsonPropertyName("app_id")] string? AppId = null,
    [property: JsonPropertyName("end")] FramePoint? End = null,
    [property: JsonPropertyName("scroll")] int? Scroll = null,
    [property: JsonPropertyName("horizontal")] bool? Horizontal = null,
    [property: JsonPropertyName("annotations")] IReadOnlyList<ScreenAnnotation>? Annotations = null)
{
    public bool IsAction => Kind is "invoke" or "set_text" or "click" or "double_click" or "move" or
        "drag" or "scroll" or "keypress" or "type_text" or "switch_window" or "launch_app" or "wait";

    public Proposal Validate(TurnRequest turn)
    {
        var control = turn.Controls.SingleOrDefault(item => item.Id == ControlId);
        // Some model responses represent an unused typing target with a zero rectangle.
        // A real typing region is retained and verified against current keyboard focus.
        if (Kind == "type_text" && Rectangle is { X: 0, Y: 0, Width: 0, Height: 0 })
            return (this with { Rectangle = null }).Validate(turn);
        if (Kind is "click" or "double_click" or "move" or "drag" or "scroll" && Rectangle is null &&
            control is { Bounds.IsValid: true })
            return (this with { Rectangle = control.Bounds }).Validate(turn);

        // Windows expresses wheel movement in 120-unit notches. Accept that equivalent
        // form in addition to the advertised signed notch count, within the same limit.
        if (Kind == "scroll" && Scroll is >= -960 and <= 960 &&
            Math.Abs(Scroll.Value) >= 120 && Scroll.Value % 120 == 0)
            return (this with { Scroll = Scroll.Value / 120 }).Validate(turn);

        // A model can describe a pointer location as a point with no width or height.
        // Give it a small observation rectangle while preserving the intended center.
        if (Kind is "point" or "click" or "double_click" or "move" or "drag" or "scroll" &&
            Rectangle is { Width: 0, Height: 0, X: >= 0 and < 1000, Y: >= 0 and < 1000 } point)
        {
            int halfWidth = Math.Min(4, Math.Min(point.X, 1000 - point.X));
            int halfHeight = Math.Min(4, Math.Min(point.Y, 1000 - point.Y));
            return (this with { Rectangle = new(point.X - halfWidth, point.Y - halfHeight,
                Math.Max(1, halfWidth * 2), Math.Max(1, halfHeight * 2)) }).Validate(turn);
        }
        int messageLimit = Kind == "answer" ? 6000 : 1000;
        if (Kind == "set_text" && (control is not { CanSetText: true } || Rectangle is not null))
            throw new InvalidDataException("set_text requires a visible control with CanSetText=true and rect=null. If the editor has focus and has no writable ValuePattern, use type_text.");
        if (string.IsNullOrWhiteSpace(Message) || Rectangle is { IsValid: false })
            throw new InvalidDataException("The assistant returned an invalid message or highlight.");
        if (Message.Length > messageLimit)
            throw new InvalidDataException("This response is too long to show. Ask for a shorter answer or one section at a time.");

        bool workflowAction = turn.Workflow && turn.Mode != AssistantMode.Guide;
        if (End is { IsValid: false } ||
            Annotations is { Count: > 12 } ||
            Annotations?.Any(annotation => annotation is null || !annotation.IsValid) == true)
            throw new InvalidDataException("The assistant returned invalid drawing or pointer coordinates.");

        bool valid = Kind switch
        {
            "answer" => ControlId is null && Text is null && Rectangle is null,
            "point" => Text is null && (ControlId is null || control is not null) &&
                (control is not null || Rectangle is not null),
            "invoke" => (turn.Mode is AssistantMode.Act or AssistantMode.Assist) && control is { CanInvoke: true } &&
                Text is null && Rectangle is null,
            "set_text" => (turn.Mode is AssistantMode.Act or AssistantMode.Assist) && control is { CanSetText: true } &&
                Text is { Length: <= 4000 } && !Text.Any(TextValidation.IsControlExceptWhitespace) && Rectangle is null,
            "click" or "double_click" or "move" => workflowAction && Rectangle is not null && Text is null,
            "drag" => workflowAction && Rectangle is not null && End is not null && Text is null,
            "scroll" => workflowAction && Rectangle is not null && Scroll is >= -8 and <= 8 and not 0 && Text is null,
            "keypress" => workflowAction && Rectangle is null && Text is not null && DesktopKeys.IsAllowed(Text),
            "type_text" => workflowAction && Text is { Length: > 0 and <= 4000 } &&
                !Text.Any(TextValidation.IsControlExceptWhitespace) && (ControlId is null || control is not null),
            "switch_window" => workflowAction && Rectangle is null && Text is null &&
                turn.Windows?.Any(window => window.Id == WindowId) == true,
            "launch_app" => workflowAction && Text is null && Rectangle is null &&
                turn.Apps?.Any(app => app.Id == AppId) == true,
            "wait" => workflowAction && Rectangle is null && Text is null,
            "annotate" => turn.Workflow && ControlId is null && Text is null && Rectangle is null &&
                Annotations is { Count: > 0 },
            "clear_annotations" => turn.Workflow && ControlId is null && Text is null && Rectangle is null,
            _ => false
        };

        if (!valid)
            throw new InvalidDataException("The assistant proposed an unsupported action or control for this window.");

        return this;
    }

    public static Proposal Parse(string json, TurnRequest request)
    {
        var proposal = JsonSerializer.Deserialize<Proposal>(json, new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        });
        return (proposal ?? throw new InvalidDataException("No assistant result was returned.")).Validate(request);
    }
}

internal static class TextValidation
{
    public static bool IsControlExceptWhitespace(char character) =>
        char.IsControl(character) && character is not ('\r' or '\n' or '\t');
}

public interface IAssistant
{
    Task<Proposal> ProposeAsync(TurnRequest request, CancellationToken cancellationToken);
}

public sealed class OfflineAssistant : IAssistant
{
    public Task<Proposal> ProposeAsync(TurnRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var prompt = request.Prompt.TrimStart();
        if (prompt.StartsWith("type ", StringComparison.OrdinalIgnoreCase))
        {
            var fields = request.Controls.Where(control => control.CanSetText).Take(2).ToArray();
            if (fields.Length == 0)
                return Answer("Choose a window with an editable text field.");
            if (fields.Length > 1)
                return Answer("This window has several editable fields. Connect a model to name the field, or type directly into it.");
            var field = fields[0];
            if (request.Mode == AssistantMode.Guide)
                return Result(new("point", "Type in this field.", field.Id, null, null));
            return Result(new("set_text", "Fill this text field.", field.Id, prompt[5..], null));
        }

        bool click = prompt.StartsWith("click ", StringComparison.OrdinalIgnoreCase);
        const string prefix = "point to ";
        string? name = click ? prompt[6..].Trim() :
            prompt.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? prompt[prefix.Length..].Trim() : null;

        if (name is null)
            return Answer("Offline, use “point to” or “click” followed by the exact control name. Connect a model for free-form requests.");

        var matches = request.Controls.Where(control => string.Equals(control.Name, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length != 1)
            return Answer("I couldn’t find one visible control with that exact name. Try a unique control label.");

        var target = matches[0];
        return click && (request.Mode is AssistantMode.Act or AssistantMode.Assist) && target.CanInvoke
            ? Result(new("invoke", "Click this control.", target.Id, null, null))
            : Result(new("point", "Here is the control.", target.Id, null, null));

        Task<Proposal> Answer(string message) => Result(new("answer", message, null, null, null));
        Task<Proposal> Result(Proposal proposal) => Task.FromResult(proposal.Validate(request));
    }
}

// Approval and cancellation share a lock so a turn has at most one dispatch.
public sealed class TurnGate
{
    private readonly object sync = new();
    private long generation;
    private int dispatchedStep = -1;

    public long Begin()
    {
        lock (sync)
        {
            dispatchedStep = -1;
            return ++generation;
        }
    }

    public void Invalidate() => Begin();

    public bool IsCurrent(long turn)
    {
        lock (sync)
            return turn == generation;
    }

    public bool TryDispatch(long turn) => TryDispatch(turn, 0);

    public bool TryDispatch(long turn, int step)
    {
        lock (sync)
        {
            if (turn != generation || step < 0 || step <= dispatchedStep)
                return false;

            dispatchedStep = step;
            return true;
        }
    }
}
