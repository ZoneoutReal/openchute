using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenChute.Core;

public sealed record FramePoint(
    [property: JsonRequired, JsonPropertyName("x")] int X,
    [property: JsonRequired, JsonPropertyName("y")] int Y)
{
    public bool IsValid => X is >= 0 and < 1000 && Y is >= 0 and < 1000;
}

public sealed record ScreenAnnotation(
    [property: JsonRequired, JsonPropertyName("kind")] string Kind,
    [property: JsonRequired, JsonPropertyName("rect")] FrameRectangle Rectangle,
    [property: JsonRequired, JsonPropertyName("end")] FramePoint? End,
    [property: JsonRequired, JsonPropertyName("text")] string? Text,
    [property: JsonRequired, JsonPropertyName("color")] string? Color)
{
    public bool IsValid => (Rectangle is { IsValid: true } ||
        (Kind == "arrow" && Rectangle is { Width: 0, Height: 0, X: >= 0 and < 1000, Y: >= 0 and < 1000 })) &&
        End is not { IsValid: false } && Text is not { Length: > 500 } &&
        (Color is null or "orange" or "green" or "blue" or "red" or "white") &&
        (Kind switch
        {
            "rectangle" or "circle" => End is null,
            "arrow" => End is not null,
            "text" or "checklist" => !string.IsNullOrWhiteSpace(Text) && End is null,
            _ => false
        });
}

public static class DesktopKeys
{
    private static readonly HashSet<string> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        "Tab", "Shift+Tab", "Up", "Down", "Left", "Right", "PageUp", "PageDown",
        "Home", "End", "Enter", "Escape", "Ctrl+A", "Ctrl+C", "Ctrl+F", "Ctrl+Z",
        "Backspace", "Space", "F2", "Shift+Home", "Shift+End", "Shift+Left", "Shift+Right",
        "Shift+Up", "Shift+Down", "Ctrl+Home", "Ctrl+End", "Ctrl+Shift+Home", "Ctrl+Shift+End",
        "Ctrl+B", "Ctrl+I", "Ctrl+U", "Ctrl+S", "Ctrl+D", "Ctrl+V", "Ctrl+M", "Ctrl+Enter", "Ctrl+X"
    };

    public static bool IsAllowed(string key) => Supported.Contains(key);
    public static IReadOnlyList<string> All => Supported.Order(StringComparer.OrdinalIgnoreCase).ToArray();
}

public enum ApprovalRequirement { Automatic, Review, Blocked }

public static class ActionApproval
{
    private static readonly string[] CredentialWords = ["password", "passcode", "secret", "api key", "credit card", "security code"];
    private static readonly string[] ConsequentialWords =
    [
        "send", "submit", "publish", "purchase", "pay", "delete", "remove", "erase", "approve", "release",
        "deploy", "install", "uninstall", "transfer", "confirm", "sign in", "sign out", "reset", "save", "export", "share"
    ];
    private static readonly string[] NavigationWords =
        ["view", "details", "next", "previous", "back", "expand", "collapse", "filter", "search", "tab", "browse"];

    private static readonly HashSet<string> OfficeControls = new(StringComparer.OrdinalIgnoreCase)
    {
        "Background Color", "Fill Color", "Font Color", "No Fill", "Chart", "Insert Chart", "Chart Type",
        "Data Range", "Data Series", "Chart Elements", "Column", "Bar", "Line", "Pie", "Area", "New Slide",
        "Insert Slide", "Bold", "Italic", "Underline"
    };
    private static readonly Regex PaletteColor = new(@"^(?:(?:Light|Dark|Pale) )?(?:Red|Orange|Yellow|Green|Blue|Purple|Gray|Grey|Black|White|Cyan|Magenta|Brown)(?: \d{1,2})?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ApprovalRequirement Classify(Proposal proposal, string? targetLabel, bool automatic, bool localOffice = false)
    {
        string label = targetLabel ?? "";
        if (Contains(label, CredentialWords))
            return ApprovalRequirement.Blocked;
        if (proposal.Kind == "keypress" && string.Equals(proposal.Text, "Ctrl+X", StringComparison.OrdinalIgnoreCase))
            return localOffice ? ApprovalRequirement.Review : ApprovalRequirement.Blocked;
        if (proposal.Kind == "wait")
            return ApprovalRequirement.Automatic;
        if (!automatic || Contains(label, ConsequentialWords))
            return ApprovalRequirement.Review;

        if (localOffice && (proposal.Kind is "click" or "invoke") &&
            (OfficeControls.Contains(label) || PaletteColor.IsMatch(label)))
            return ApprovalRequirement.Automatic;

        return proposal.Kind switch
        {
            "switch_window" or "scroll" or "move" => ApprovalRequirement.Automatic,
            "invoke" when Contains(label, NavigationWords) => ApprovalRequirement.Automatic,
            "set_text" when Contains(label, ["draft", "note", "search", "filter"]) => ApprovalRequirement.Automatic,
            "keypress" when proposal.Text is "Tab" or "Shift+Tab" or "Up" or "Down" or "Left" or "Right" or "PageUp" or "PageDown" or "Home" or "End"
                => ApprovalRequirement.Automatic,
            _ => ApprovalRequirement.Review
        };
    }

    private static bool Contains(string label, IEnumerable<string> words) =>
        words.Any(word => label.Contains(word, StringComparison.OrdinalIgnoreCase));
}

public sealed record DesktopPreferences(
    bool AutomaticActions = true,
    bool MultipleApps = true,
    bool RealtimeVoice = true,
    bool RememberConversations = false,
    string CustomInstructions = "",
    string ActionSpeed = "Balanced",
    string ModelSpeed = "Fast",
    string Position = "Center",
    string VoiceShortcut = "Ctrl+Alt+Space",
    string TextShortcut = "Ctrl+Alt+T")
{
    public int StepDelay => ActionSpeed switch { "Deliberate" => 450, "Fast" => 80, _ => 200 };
    public string ReasoningEffort => ModelSpeed == "Thorough" ? "medium" : "low";
}

public sealed record RememberedExchange(string App, string Request, string Result);
