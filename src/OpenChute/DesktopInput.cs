using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using OpenChute.Core;

namespace OpenChute;

internal static class DesktopInput
{
    private const uint MouseType = 0;
    private const uint KeyboardType = 1;
    private const uint Move = 0x0001;
    private const uint Absolute = 0x8000;
    private const uint VirtualDesktop = 0x4000;
    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;
    private const uint Wheel = 0x0800;
    private const uint HorizontalWheel = 0x1000;
    private const uint KeyUp = 0x0002;
    private const uint Unicode = 0x0004;
    private const uint GaRoot = 2;

    private static readonly Dictionary<string, ushort> KeyCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tab"] = 0x09, ["Shift"] = 0x10, ["Ctrl"] = 0x11, ["Up"] = 0x26, ["Down"] = 0x28,
        ["Left"] = 0x25, ["Right"] = 0x27, ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Home"] = 0x24, ["End"] = 0x23, ["Enter"] = 0x0D, ["Escape"] = 0x1B,
        ["A"] = 0x41, ["C"] = 0x43, ["F"] = 0x46, ["Z"] = 0x5A, ["Backspace"] = 0x08,
        ["Space"] = 0x20, ["F2"] = 0x71,
        ["B"] = 0x42, ["I"] = 0x49, ["U"] = 0x55, ["S"] = 0x53, ["D"] = 0x44, ["V"] = 0x56, ["M"] = 0x4D, ["X"] = 0x58
    };

    internal static string LabelAt(DesktopWindow target, PixelBounds bounds, FrameRectangle rectangle)
    {
        Point point = Center(bounds, rectangle);
        try
        {
            var element = AutomationElement.FromPoint(point);
            if (element is null || !Native.WindowProcesses(target).Contains(element.Current.ProcessId))
                return "";
            return element.Current.IsPassword ? "password" : element.Current.Name;
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException)
        {
            return "";
        }
    }

    internal static async Task<bool> DispatchAsync(DesktopWindow target, PixelBounds bounds, string title,
        Proposal proposal, int delay, Func<bool> claim, CancellationToken token, ControlSnapshot? expected = null,
        bool officeFocusEstablished = false)
    {
        if (WindowAutomation.IsRestricted(target) || !Current(target, bounds, title))
            return false;

        Point start = proposal.Rectangle is { } rectangle ? Center(bounds, rectangle) : default;
        if (proposal.Rectangle is not null &&
            (!PointBelongsToTarget(target, start) || IsPasswordAt(start)))
            return false;
        if (proposal.End is { } end && !PointBelongsToTarget(target, ToPoint(bounds, end)))
            return false;

        if (proposal.Kind == "keypress" && string.Equals(proposal.Text, "Ctrl+X", StringComparison.OrdinalIgnoreCase) &&
            (!officeFocusEstablished || !target.ProcessName.Equals("soffice.bin", StringComparison.OrdinalIgnoreCase) ||
                Native.RootOwner(target.Handle) != target.Handle || !IsOfficeDocument(title)))
            return false;

        if (proposal.Kind is "keypress" or "type_text" && !SafeFocusedElement(target,
                proposal.Kind == "type_text" ? proposal.Text : null, expected, officeFocusEstablished,
                proposal.Kind == "type_text" && proposal.Rectangle is not null ? start : null))
            return false;

        token.ThrowIfCancellationRequested();
        if (!claim())
            return false;

        if (proposal.Kind == "keypress")
        {
            ushort[] keys = proposal.Text!.Split('+').Select(key => KeyCodes[key]).ToArray();
            Send(keys.Select(key => Keyboard(key, 0))
                .Concat(keys.Reverse().Select(key => Keyboard(key, KeyUp))).ToArray());
            return true;
        }

        if (proposal.Kind == "type_text")
        {
            var text = proposal.Text!.Replace("\r\n", "\n").Replace('\r', '\n');
            var inputs = new List<Input>(text.Length * 2);
            foreach (char character in text)
            {
                if (character == '\n')
                {
                    inputs.Add(Keyboard(0x0D, 0));
                    inputs.Add(Keyboard(0x0D, KeyUp));
                }
                else
                {
                    inputs.Add(Keyboard(0, Unicode, character));
                    inputs.Add(Keyboard(0, Unicode | KeyUp, character));
                }
            }
            Send(inputs.ToArray());
            return true;
        }

        await MoveToAsync(start, delay, token);
        token.ThrowIfCancellationRequested();
        if (!Current(target, bounds, title) || !PointBelongsToTarget(target, start))
            return false;

        switch (proposal.Kind)
        {
            case "move":
                return true;
            case "click":
                Send(Mouse(LeftDown), Mouse(LeftUp));
                return true;
            case "double_click":
                Send(Mouse(LeftDown), Mouse(LeftUp), Mouse(LeftDown), Mouse(LeftUp));
                return true;
            case "scroll":
                Send(Mouse(proposal.Horizontal == true ? HorizontalWheel : Wheel,
                    unchecked((uint)(proposal.Scroll!.Value * 120))));
                return true;
            case "drag":
                var destination = ToPoint(bounds, proposal.End!);
                Send(Mouse(LeftDown));
                try
                {
                    if (!await MoveInsideTargetAsync(target, bounds, title, start, destination, delay, token))
                        return false;
                    return true;
                }
                finally
                {
                    Send(Mouse(LeftUp));
                }
            default:
                return false;
        }
    }

    private static bool Current(DesktopWindow target, PixelBounds bounds, string title) =>
        target.TryGetBounds(out var current) && current == bounds && Native.Title(target.Handle) == title &&
        Native.IsActiveInputSurface(target) && Native.IsWindowEnabled(target.Handle);

    private static bool SafeFocusedElement(DesktopWindow target, string? text, ControlSnapshot? expected,
        bool officeFocusEstablished, Point? intendedPoint)
    {
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null || element.Current.IsPassword || !Native.WindowProcesses(target).Contains(element.Current.ProcessId))
                return false;
            if (text is null)
                return true;

            // A model may include the intended editor's observed region with a typing
            // instruction. This verifies the focus instead of clicking that region.
            if (intendedPoint is { } point && (!IsWithinTarget(element, target.Handle) ||
                !element.Current.BoundingRectangle.Contains(point)))
                return false;

            // LibreOffice's custom VCL editor reports the SALFRAME window as focused,
            // even when a verified cell, search box, document, or slide editor has focus.
            // Only allow reviewed typing after this workflow has deliberately selected the
            // local document surface. Current() separately rules out a foreground modal.
            if (officeFocusEstablished && target.ProcessName.Equals("soffice.bin", StringComparison.OrdinalIgnoreCase) &&
                (expected is null || expected.ProcessId == target.ProcessId))
            {
                string title = Native.Title(target.Handle);
                bool officeDocument = IsOfficeDocument(title);
                bool frame = element.Current.ControlType == ControlType.Window &&
                    element.Current.NativeWindowHandle == target.Handle &&
                    element.Current.ClassName.Equals("SALFRAME", StringComparison.OrdinalIgnoreCase) &&
                    element.Current.IsKeyboardFocusable;
                // Writer also exposes a selected text paragraph as a custom accessibility
                // element. Require the provider to advertise that its value is writable.
                bool writableCustom = element.Current.ControlType == ControlType.Custom &&
                    element.TryGetCurrentPattern(ValuePattern.Pattern, out var customPattern) &&
                    customPattern is ValuePattern { Current.IsReadOnly: false };
                // Impress can report its presentation document while a selected text
                // box is editing. Verify the document belongs to this exact window.
                bool presentationDocument = title.EndsWith("LibreOffice Impress", StringComparison.Ordinal) &&
                    element.Current.ControlType == ControlType.Document &&
                    element.Current.Name.EndsWith(" - LibreOffice Presentation", StringComparison.Ordinal) &&
                    IsWithinTarget(element, target.Handle);
                if (officeDocument && (frame || writableCustom || presentationDocument))
                    return true;
            }
            if (expected is not null && !element.GetRuntimeId().SequenceEqual(expected.RuntimeId))
                return false;

            var type = element.Current.ControlType;
            // Browser contenteditable regions (including diagram labels) may be exposed
            // as groups instead of edit controls. Still require focused, writable text.
            bool editableGroup = type == ControlType.Group && element.Current.IsKeyboardFocusable;
            bool spreadsheetCell = target.ProcessName.Equals("EXCEL", StringComparison.OrdinalIgnoreCase) &&
                type == ControlType.DataItem && element.Current.HasKeyboardFocus && IsWithinTarget(element, target.Handle);
            if (type != ControlType.Edit && type != ControlType.Document && !editableGroup && !spreadsheetCell)
                return false;

            bool multiline = text.IndexOfAny(['\r', '\n', '\t']) >= 0;
            nint hwnd = element.Current.NativeWindowHandle;
            string className = element.Current.ClassName;
            if (hwnd != 0 && (className.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                    className.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)))
            {
                int style = Native.GetWindowLong(hwnd, -16);
                return (style & 0x0800) == 0 && (!multiline || (style & 0x0004) != 0);
            }
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var textPattern) && textPattern is TextPattern document &&
                document.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is false)
                return !multiline || type == ControlType.Document;
            return !multiline && element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
                pattern is ValuePattern { Current.IsReadOnly: false };
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException)
        {
            return false;
        }
    }

    private static bool IsOfficeDocument(string title) =>
        title.EndsWith("LibreOffice Calc", StringComparison.Ordinal) ||
        title.EndsWith("LibreOffice Writer", StringComparison.Ordinal) ||
        title.EndsWith("LibreOffice Impress", StringComparison.Ordinal);

    internal static bool IsWithinTarget(AutomationElement element, nint window)
    {
        var walker = TreeWalker.RawViewWalker;
        AutomationElement? current = element;
        for (int depth = 0; current is not null && depth < 32; depth++, current = walker.GetParent(current))
        {
            if (current.Current.NativeWindowHandle == window)
                return true;
            if (current.Current.NativeWindowHandle != 0)
                return GetAncestor(current.Current.NativeWindowHandle, GaRoot) == window;
        }
        return false;
    }

    private static bool IsPasswordAt(Point point)
    {
        try { return AutomationElement.FromPoint(point)?.Current.IsPassword == true; }
        catch (Exception error) when (error is ElementNotAvailableException or COMException) { return true; }
    }

    private static bool PointBelongsToTarget(DesktopWindow target, Point point)
    {
        nint child = WindowFromPoint(new NativePoint((int)point.X, (int)point.Y));
        return child != 0 && GetAncestor(child, GaRoot) == target.Handle;
    }

    private static Point Center(PixelBounds bounds, FrameRectangle rectangle) =>
        new(bounds.Left + bounds.Width * (rectangle.X + rectangle.Width / 2.0) / 1000,
            bounds.Top + bounds.Height * (rectangle.Y + rectangle.Height / 2.0) / 1000);

    private static Point ToPoint(PixelBounds bounds, FramePoint point) =>
        new(bounds.Left + bounds.Width * point.X / 1000.0, bounds.Top + bounds.Height * point.Y / 1000.0);

    private static async Task MoveToAsync(Point destination, int duration, CancellationToken token)
    {
        GetCursorPos(out var current);
        int steps = Math.Clamp(duration / 30, 1, 16);
        for (int step = 1; step <= steps; step++)
        {
            token.ThrowIfCancellationRequested();
            double fraction = (double)step / steps;
            SendPosition(new(current.X + (destination.X - current.X) * fraction,
                current.Y + (destination.Y - current.Y) * fraction));
            if (step != steps)
                await Task.Delay(Math.Max(1, duration / steps), token);
        }
    }

    private static async Task<bool> MoveInsideTargetAsync(DesktopWindow target, PixelBounds bounds, string title,
        Point start, Point destination, int duration, CancellationToken token)
    {
        int steps = Math.Clamp(duration / 20, 2, 24);
        for (int step = 1; step <= steps; step++)
        {
            token.ThrowIfCancellationRequested();
            double fraction = (double)step / steps;
            var point = new Point(start.X + (destination.X - start.X) * fraction, start.Y + (destination.Y - start.Y) * fraction);
            if (!Current(target, bounds, title) || !PointBelongsToTarget(target, point))
                return false;
            SendPosition(point);
            if (step != steps)
                await Task.Delay(Math.Max(1, duration / steps), token);
        }
        return true;
    }

    private static void SendPosition(Point point)
    {
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        int width = Math.Max(2, GetSystemMetrics(78)), height = Math.Max(2, GetSystemMetrics(79));
        int x = (int)Math.Clamp(Math.Round((point.X - left) * 65535 / (width - 1)), 0, 65535);
        int y = (int)Math.Clamp(Math.Round((point.Y - top) * 65535 / (height - 1)), 0, 65535);
        Send(new Input { Type = MouseType, Data = new InputData
            { Mouse = new MouseData { X = x, Y = y, Flags = Move | Absolute | VirtualDesktop } } });
    }

    private static Input Mouse(uint flags, uint data = 0) => new()
    {
        Type = MouseType,
        Data = new InputData { Mouse = new MouseData { Flags = flags, Data = data } }
    };

    private static Input Keyboard(ushort key, uint flags, ushort scan = 0) => new()
    {
        Type = KeyboardType,
        Data = new InputData { Keyboard = new KeyboardData { Key = key, Scan = scan, Flags = flags } }
    };

    private static void Send(params Input[] inputs)
    {
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
            throw new InvalidOperationException("Windows did not confirm every input. Check the app before retrying.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint(int x, int y)
    {
        internal int X = x;
        internal int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal uint Type;
        internal InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] internal MouseData Mouse;
        [FieldOffset(0)] internal KeyboardData Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData
    {
        internal int X, Y;
        internal uint Data, Flags, Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardData
    {
        internal ushort Key, Scan;
        internal uint Flags, Time;
        internal nuint ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);
}
