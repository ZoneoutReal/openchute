using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using OpenChute.Core;

namespace OpenChute;

internal sealed record ControlSnapshot(WindowControl Control, int[] RuntimeId, string AutomationId,
    int ControlType, int ProcessId, string? ValueFingerprint);

internal static class WindowAutomation
{
    private static readonly HashSet<string> RestrictedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "WindowsTerminal", "OpenConsole", "regedit",
        "CredentialUIBroker", "Taskmgr", "mmc"
    };

    internal static bool IsRestricted(DesktopWindow target) => RestrictedProcesses.Contains(target.ProcessName);

    internal static IReadOnlyList<ControlSnapshot> Read(DesktopWindow target, PixelBounds bounds, CancellationToken token)
    {
        var candidates = new List<ControlSnapshot>();
        var processIds = Native.WindowProcesses(target);
        AutomationElement root = AutomationElement.FromHandle(target.Handle);
        var walker = TreeWalker.ControlViewWalker;
        var pending = new Queue<(AutomationElement Element, string? ButtonLabel)>();
        // Large Office ribbons can consume the observation budget before the active
        // document or cell is reached. Prefer the verified focused element first.
        ControlSnapshot? focused = null;
        try
        {
            if (AutomationElement.FocusedElement is { } element &&
                DesktopInput.IsWithinTarget(element, target.Handle))
                focused = Describe(element, target, processIds, bounds, "1");
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException) { }
        if (focused is not null)
            candidates.Add(focused);
        pending.Enqueue((root, null));
        int visited = 0;

        while (pending.TryDequeue(out var entry) && visited++ < 300 && candidates.Count < 75)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var parent = entry.Element;
                if (parent.Current.IsPassword)
                    continue;

                string? buttonLabel = entry.ButtonLabel;
                if (visited > 1 && Describe(parent, target, processIds, bounds, (candidates.Count + 1).ToString()) is { } snapshot)
                {
                    // WPF can expose a button's caption as a separate text child with the same name.
                    if ((snapshot.ControlType != ControlType.Text.Id || snapshot.Control.Name != buttonLabel) &&
                        (focused is null || !snapshot.RuntimeId.SequenceEqual(focused.RuntimeId)))
                        candidates.Add(snapshot);
                    if (snapshot.ControlType == ControlType.Button.Id)
                        buttonLabel = snapshot.Control.Name;
                }

                for (var element = walker.GetFirstChild(parent); element is not null && pending.Count < 300;
                    element = walker.GetNextSibling(element))
                {
                    pending.Enqueue((element, buttonLabel));
                }
            }
            catch (ElementNotAvailableException)
            {
                // Virtualized or recently closed controls can disappear during enumeration.
            }
        }
        return candidates;
    }

    internal static bool Dispatch(DesktopWindow target, PixelBounds oldBounds, string oldTitle, ControlSnapshot original,
        Proposal proposal, Func<bool> claim, CancellationToken token)
    {
        if (!target.TryGetBounds(out var bounds) || bounds != oldBounds || Native.Title(target.Handle) != oldTitle ||
            !Native.IsActiveInputSurface(target) || !Native.IsWindowEnabled(target.Handle))
            return false;

        nint popup = Native.GetLastActivePopup(target.Handle);
        if (popup != 0 && popup != target.Handle && Native.IsWindowVisible(popup))
            return false;

        var processIds = Native.WindowProcesses(target);
        var walker = TreeWalker.ControlViewWalker;
        var root = AutomationElement.FromHandle(target.Handle);
        var pending = new Queue<AutomationElement>();
        try
        {
            if (AutomationElement.FocusedElement is { } focused &&
                DesktopInput.IsWithinTarget(focused, target.Handle) &&
                focused.GetRuntimeId().SequenceEqual(original.RuntimeId))
                pending.Enqueue(focused);
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException) { }
        pending.Enqueue(root);
        int visited = 0;

        while (pending.TryDequeue(out var element) && visited++ < 300)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (element.Current.IsPassword)
                    continue;

                var id = element.GetRuntimeId();
                if (id is not null && id.SequenceEqual(original.RuntimeId))
                {
                    var current = Describe(element, target, processIds, bounds, original.Control.Id);
                    if (current is null || current.Control != original.Control ||
                        current.AutomationId != original.AutomationId || current.ControlType != original.ControlType ||
                        current.ProcessId != original.ProcessId || current.ValueFingerprint != original.ValueFingerprint || !target.TryGetBounds(out var latest) ||
                        latest != bounds || !Native.IsExpectedForeground(target))
                        return false;

                    object? actionPattern = ResolvePattern(element, proposal);
                    if (actionPattern is null || token.IsCancellationRequested || !claim())
                        return false;

                    switch (actionPattern)
                    {
                        case InvokePattern invoke:
                            invoke.Invoke();
                            return true;
                        case ValuePattern value:
                            value.SetValue(proposal.Text!);
                            return true;
                    }
                    return false;
                }

                for (var child = walker.GetFirstChild(element); child is not null && pending.Count < 300;
                    child = walker.GetNextSibling(child))
                {
                    pending.Enqueue(child);
                }
            }
            catch (ElementNotAvailableException) when (!token.IsCancellationRequested)
            {
                return false;
            }
        }
        return false;
    }

    private static object? ResolvePattern(AutomationElement element, Proposal proposal)
    {
        if (proposal.Kind == "invoke" && element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
            return invoke;
        if (proposal.Kind == "set_text" && element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) &&
            value is ValuePattern { Current.IsReadOnly: false })
            return value;

        return null;
    }

    private static ControlSnapshot? Describe(AutomationElement element, DesktopWindow target, HashSet<int> processIds,
        PixelBounds bounds, string id)
    {
        var state = element.Current;
        if (state.IsPassword || state.IsOffscreen || !state.IsEnabled || !processIds.Contains(state.ProcessId))
            return null;

        var pixels = state.BoundingRectangle;
        if (pixels.IsEmpty || !double.IsFinite(pixels.Left) || !double.IsFinite(pixels.Top) ||
            !double.IsFinite(pixels.Right) || !double.IsFinite(pixels.Bottom))
            return null;

        var rect = bounds.Normalize(pixels.Left, pixels.Top, pixels.Right, pixels.Bottom);
        if (rect is null || element.GetRuntimeId() is not { Length: > 0 } runtimeId)
            return null;

        string name = state.Name.Trim();
        int controlType = state.ControlType.Id;
        bool allowed = !RestrictedProcesses.Contains(target.ProcessName);
        bool inside = pixels.Left >= bounds.Left && pixels.Right <= bounds.Right &&
            pixels.Top >= bounds.Top && pixels.Bottom <= bounds.Bottom;
        bool canInvoke = allowed && inside && (state.ControlType == ControlType.Button || state.ControlType == ControlType.MenuItem) &&
            name.Length > 0 && element.TryGetCurrentPattern(InvokePattern.Pattern, out _);
        string? fingerprint = null;
        bool focusedSpreadsheetCell = target.ProcessName.Equals("EXCEL", StringComparison.OrdinalIgnoreCase) &&
            state.ControlType == ControlType.DataItem && state.HasKeyboardFocus &&
            DesktopInput.IsWithinTarget(element, target.Handle);
        if (allowed && inside && (state.ControlType == ControlType.Edit || focusedSpreadsheetCell) &&
            element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
            pattern is ValuePattern value && !value.Current.IsReadOnly)
        {
            fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.Current.Value)));
        }

        if (name.Length == 0 && fingerprint is null)
            return null;

        name = name.Length switch
        {
            0 => "Text field",
            > 100 => name[..100],
            _ => name
        };
        return new(new(id, name, canInvoke, fingerprint is not null, rect), runtimeId, state.AutomationId,
            controlType, state.ProcessId, fingerprint);
    }
}
