using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OpenChute.Core;

namespace OpenChute;

internal sealed record DesktopWindow(nint Handle, int ProcessId, long ProcessStart, string Title, string ProcessName)
{
    public override string ToString() => Title;

    internal bool TryGetBounds(out PixelBounds bounds) =>
        Native.TryBounds(Handle, out bounds) && Native.IsCurrent(this);

    internal DesktopWindow WithOwnedHandle(nint handle) => this with
    {
        Handle = handle,
        Title = Native.Title(handle)
    };

    internal static IReadOnlyList<DesktopWindow> Enumerate()
    {
        var windows = new List<DesktopWindow>();
        Native.EnumWindows((handle, unused) =>
        {
            if (!Native.TryBounds(handle, out _) || Native.GetWindow(handle, 4) != 0)
                return true;

            Native.GetWindowThreadProcessId(handle, out int pid);
            if (pid <= 0 || pid == Environment.ProcessId)
                return true;

            string title = Native.Title(handle);
            if (title.Length == 0)
                return true;

            try
            {
                using var process = Process.GetProcessById(pid);
                windows.Add(new(handle, pid, process.StartTime.ToUniversalTime().Ticks, title, process.ProcessName));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // A window can close while the picker is being refreshed.
            }

            return true;
        }, 0);
        return [.. windows.OrderBy(window => window.Title, StringComparer.CurrentCultureIgnoreCase)];
    }
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct PixelBounds(int Left, int Top, int Right, int Bottom)
{
    internal int Width => Right - Left;
    internal int Height => Bottom - Top;

    internal FrameRectangle? Normalize(double left, double top, double right, double bottom)
    {
        int x = Scale(left - Left, Width);
        int y = Scale(top - Top, Height);
        int x2 = Scale(right - Left, Width);
        int y2 = Scale(bottom - Top, Height);
        var rect = new FrameRectangle(x, y, x2 - x, y2 - y);
        return rect.IsValid ? rect : null;

        static int Scale(double value, int size) => (int)Math.Clamp(Math.Round(value / size * 1000), 0, 1000);
    }
}

internal static class Native
{
    private const int DwmaExtendedFrameBounds = 9;
    private const int DwmaCloaked = 14;

    internal static string Title(nint window)
    {
        var text = new StringBuilder(512);
        GetWindowText(window, text, text.Capacity);
        return text.ToString().Trim();
    }

    internal static bool IsCurrent(DesktopWindow selected)
    {
        if (!IsWindow(selected.Handle))
            return false;

        GetWindowThreadProcessId(selected.Handle, out int pid);
        if (pid != selected.ProcessId)
            return false;

        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime().Ticks == selected.ProcessStart;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal static bool TryBounds(nint window, out PixelBounds bounds)
    {
        bounds = default;
        return window != 0 && IsWindowVisible(window) && !IsIconic(window) &&
            (DwmGetWindowAttribute(window, DwmaCloaked, out int cloaked, sizeof(int)) != 0 || cloaked == 0) &&
            (DwmGetWindowAttribute(window, DwmaExtendedFrameBounds, out bounds, Marshal.SizeOf<PixelBounds>()) == 0 ||
                GetWindowRect(window, out bounds)) &&
            bounds.Width > 4 && bounds.Height > 4;
    }

    // Owner links, rather than process membership alone, keep another document in the
    // same application outside the current window's authorization.
    internal static bool IsOwnedWindow(DesktopWindow owner, nint handle)
    {
        if (handle == 0 || handle == owner.Handle)
            return false;
        GetWindowThreadProcessId(handle, out int pid);
        if (pid != owner.ProcessId)
            return false;
        for (int depth = 0; depth < 16 && handle != 0; depth++)
        {
            handle = GetWindow(handle, 4); // GW_OWNER
            if (handle == owner.Handle)
                return true;
        }
        return false;
    }

    internal static bool BelongsToWindow(DesktopWindow owner, nint handle) =>
        handle == owner.Handle || IsOwnedWindow(owner, handle);

    internal static nint RootOwner(nint handle)
    {
        GetWindowThreadProcessId(handle, out int pid);
        for (int depth = 0; depth < 16; depth++)
        {
            nint owner = GetWindow(handle, 4);
            if (owner == 0)
                break;
            GetWindowThreadProcessId(owner, out int ownerPid);
            if (ownerPid != pid)
                break;
            handle = owner;
        }
        return handle;
    }

    internal static string WindowClass(nint window)
    {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    internal static DesktopWindow ActiveSurface(DesktopWindow owner)
    {
        nint foreground = GetForegroundWindow();
        if (IsOwnedWindow(owner, foreground) && TryBounds(foreground, out _))
            return owner.WithOwnedHandle(foreground);

        nint popup = GetLastActivePopup(owner.Handle);
        if (IsOwnedWindow(owner, popup) && TryBounds(popup, out var popupBounds) &&
            IsWindowEnabled(popup) && IsInteractivePopup(popup, popupBounds))
            return owner.WithOwnedHandle(popup);

        // Some Office palettes are non-activating, so the owner remains foreground.
        // Restrict fallback selection to transient, owned menu/frame classes.
        nint palette = 0;
        EnumWindows((window, unused) =>
        {
            if (!IsOwnedWindow(owner, window) || !TryBounds(window, out var bounds) || !IsWindowEnabled(window))
                return true;
            if (WindowClass(window) is not ("SALTMPSUBFRAME" or "#32768") || !IsInteractivePopup(window, bounds))
                return true;
            palette = window;
            return false;
        }, 0);
        return palette == 0 ? owner : owner.WithOwnedHandle(palette);
    }

    private static bool IsInteractivePopup(nint window, PixelBounds bounds)
    {
        // VCL uses the same temporary-frame class for small tooltips and interactive palettes.
        return WindowClass(window) != "SALTMPSUBFRAME" || bounds.Height >= 48;
    }

    internal static bool IsActiveInputSurface(DesktopWindow target)
    {
        nint foreground = GetForegroundWindow();
        if (foreground == target.Handle)
            return true;
        nint root = RootOwner(target.Handle);
        if (root == target.Handle || foreground != root)
            return false;
        return ActiveSurface(target.WithOwnedHandle(root)).Handle == target.Handle;
    }

    internal static HashSet<int> WindowProcesses(DesktopWindow target)
    {
        var processIds = new HashSet<int> { target.ProcessId };
        EnumChildWindows(target.Handle, (window, _) =>
        {
            GetWindowThreadProcessId(window, out int pid);
            if (pid > 0)
                processIds.Add(pid);
            return true;
        }, 0);
        return processIds;
    }

    internal static bool IsExpectedForeground(DesktopWindow target)
    {
        nint foreground = GetForegroundWindow();
        GetWindowThreadProcessId(foreground, out int pid);
        return pid == Environment.ProcessId || BelongsToWindow(target, foreground) || IsActiveInputSurface(target);
    }

    internal static void PositionOverlay(nint overlay, nint near, string position = "Center")
    {
        const uint nearestMonitor = 2;
        const uint keepSizeOrderAndFocus = 0x0001 | 0x0004 | 0x0010;
        var monitor = MonitorFromWindow(near, nearestMonitor);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info) || !GetWindowRect(overlay, out var bounds))
            return;

        int gutter = (int)Math.Max(12, GetDpiForWindow(overlay) * 20 / 96);
        int x = position switch
        {
            "Left" => info.Work.Left + gutter,
            "Right" => info.Work.Right - bounds.Width - gutter,
            _ => info.Work.Left + (info.Work.Width - bounds.Width) / 2
        };
        SetWindowPos(overlay, 0, Math.Max(info.Work.Left, x),
            info.Work.Top + gutter, 0, 0, keepSizeOrderAndFocus);
    }

    internal static PixelBounds MonitorWorkArea(PixelBounds bounds)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromRect(ref bounds, 2), ref info) ? info.Work : bounds;
    }

    internal static string ClosestAnchor(nint overlay)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(overlay, 2), ref info) || !GetWindowRect(overlay, out var rect))
            return "Center";
        double fraction = (rect.Left + rect.Width / 2.0 - info.Work.Left) / Math.Max(1, info.Work.Width);
        return fraction < .33 ? "Left" : fraction > .67 ? "Right" : "Center";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal PixelBounds Monitor;
        internal PixelBounds Work;
        internal int Flags;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref PixelBounds bounds, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(nint window, out PixelBounds bounds);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern bool EnumWindows(EnumWindowProc callback, nint data);
    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumWindowProc callback, nint data);

    internal delegate bool EnumWindowProc(nint window, nint data);

    [DllImport("user32.dll")]
    internal static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int maxCount);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnregisterHotKey(nint window, int id);

    [DllImport("user32.dll")]
    internal static extern nint GetLastActivePopup(nint window);

    [DllImport("user32.dll")]
    internal static extern bool IsWindowEnabled(nint window);

    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out PixelBounds bounds, int size);

    [DllImport("user32.dll")]
    internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    internal static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    internal static extern int SetWindowLong(nint window, int index, int value);

    [DllImport("user32.dll")]
    internal static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc callback,
        uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    internal static extern bool UnhookWinEvent(nint hook);

    internal delegate void WinEventProc(nint hook, uint type, nint window, int objectId, int childId,
        uint thread, uint timestamp);
}
