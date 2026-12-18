using OpenChute.Core;

namespace OpenChute;

internal sealed class WindowSession
{
    private DesktopWindow? target;
    private readonly List<ConversationTurn> conversation = [];
    private readonly List<DesktopWindow> authorized = [];

    internal TurnGate Gate { get; } = new();
    internal ConversationTurn? PreviousTurn => conversation.LastOrDefault();
    internal IReadOnlyList<ConversationTurn> History => conversation;
    internal bool DesktopAuthorized { get; private set; }

    internal void Select(DesktopWindow? next, bool connectionChanged = false, bool preserveConversation = false)
    {
        if (connectionChanged || (!preserveConversation &&
                (target?.Handle != next?.Handle || target?.ProcessStart != next?.ProcessStart)))
        {
            conversation.Clear();
            ClearScope();
        }
        target = next;
    }

    internal void Remember(string request, string result)
    {
        conversation.Add(new(request, result));
        if (conversation.Count > 12)
            conversation.RemoveAt(0);
    }

    internal void BeginDesktopScope(IEnumerable<DesktopWindow> windows)
    {
        authorized.Clear();
        authorized.AddRange(windows.Where(window => !WindowAutomation.IsRestricted(window)));
        DesktopAuthorized = true;
    }

    internal bool Permits(DesktopWindow window) => authorized.Any(item =>
        item.Handle == window.Handle && item.ProcessStart == window.ProcessStart);

    internal void AddWindow(DesktopWindow window)
    {
        if (!Permits(window))
            authorized.Add(window);
    }

    internal IReadOnlyDictionary<string, DesktopWindow> Choices() =>
        authorized.Where(window => window.TryGetBounds(out _))
            .ToDictionary(window => $"w{window.Handle.ToInt64():x}", window => window);

    internal void ClearScope()
    {
        DesktopAuthorized = false;
        authorized.Clear();
    }

    internal void ClearMemory() => conversation.Clear();
}
