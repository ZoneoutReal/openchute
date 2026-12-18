using OpenChute.Core;

namespace OpenChute;

internal sealed class WindowSession
{
    private DesktopWindow? target;

    internal TurnGate Gate { get; } = new();
    internal ConversationTurn? PreviousTurn { get; private set; }

    internal void Select(DesktopWindow? next, bool connectionChanged = false)
    {
        if (connectionChanged || target?.Handle != next?.Handle || target?.ProcessStart != next?.ProcessStart)
            PreviousTurn = null;
        target = next;
    }

    internal void Remember(string request, string result) => PreviousTurn = new(request, result);
}
