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

public sealed record TurnRequest(
    string Prompt, AssistantMode Mode, string? ImageDataUrl, IReadOnlyList<WindowControl> Controls,
    ConversationTurn? PreviousTurn = null);

public sealed record Proposal(
    [property: JsonRequired, JsonPropertyName("kind")] string Kind,
    [property: JsonRequired, JsonPropertyName("message")] string Message,
    [property: JsonRequired, JsonPropertyName("control_id")] string? ControlId,
    [property: JsonRequired, JsonPropertyName("text")] string? Text,
    [property: JsonRequired, JsonPropertyName("rect")] FrameRectangle? Rectangle)
{
    public bool IsAction => Kind is "invoke" or "set_text";

    public Proposal Validate(TurnRequest turn)
    {
        int messageLimit = Kind == "answer" ? 6000 : 1000;
        if (string.IsNullOrWhiteSpace(Message) || Rectangle is { IsValid: false })
            throw new InvalidDataException("The assistant returned an invalid message or highlight.");
        if (Message.Length > messageLimit)
            throw new InvalidDataException("This response is too long to show. Ask for a shorter answer or one section at a time.");

        var control = turn.Controls.SingleOrDefault(item => item.Id == ControlId);
        bool valid = Kind switch
        {
            "answer" => ControlId is null && Text is null && Rectangle is null,
            "point" => Text is null && (ControlId is null || control is not null) &&
                (control is not null || Rectangle is not null),
            "invoke" => (turn.Mode is AssistantMode.Act or AssistantMode.Assist) && control is { CanInvoke: true } &&
                Text is null && Rectangle is null,
            "set_text" => (turn.Mode is AssistantMode.Act or AssistantMode.Assist) && control is { CanSetText: true } &&
                Text is { Length: <= 4000 } && !Text.Any(TextValidation.IsControlExceptWhitespace) && Rectangle is null,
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
    private bool dispatched;

    public long Begin()
    {
        lock (sync)
        {
            dispatched = false;
            return ++generation;
        }
    }

    public void Invalidate() => Begin();

    public bool IsCurrent(long turn)
    {
        lock (sync)
            return turn == generation;
    }

    public bool TryDispatch(long turn)
    {
        lock (sync)
        {
            if (turn != generation || dispatched)
                return false;

            dispatched = true;
            return true;
        }
    }
}
