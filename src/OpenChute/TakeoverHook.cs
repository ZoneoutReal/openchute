using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace OpenChute;

// Installed only while a desktop workflow is active. It never consumes the user's input.
internal sealed class TakeoverHook : IDisposable
{
    private readonly Dispatcher dispatcher;
    private readonly Action interrupt;
    private readonly HookProc keyboardCallback;
    private readonly HookProc mouseCallback;
    private nint keyboard;
    private nint mouse;
    private int x, y;
    private bool hasPosition;
    private bool notified;
    private int generation;

    internal TakeoverHook(Dispatcher dispatcher, Action interrupt)
    {
        this.dispatcher = dispatcher;
        this.interrupt = interrupt;
        keyboardCallback = OnKeyboard;
        mouseCallback = OnMouse;
    }

    internal bool Start()
    {
        if (keyboard != 0 && mouse != 0)
            return true;
        Stop();
        nint module = GetModuleHandle(null);
        keyboard = SetWindowsHookEx(13, keyboardCallback, module, 0);
        mouse = SetWindowsHookEx(14, mouseCallback, module, 0);
        if (keyboard == 0 || mouse == 0)
        {
            Stop();
            return false;
        }
        return true;
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code >= 0 && (message == 0x0100 || message == 0x0104) &&
            (Marshal.ReadInt32(data, 8) & 0x10) == 0)
            Notify();
        return CallNextHookEx(keyboard, code, message, data);
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code >= 0 && (Marshal.ReadInt32(data, 12) & 1) == 0)
        {
            int nextX = Marshal.ReadInt32(data);
            int nextY = Marshal.ReadInt32(data, 4);
            if (message != 0x0200 || (hasPosition && (Math.Abs(nextX - x) + Math.Abs(nextY - y) > 8)))
                Notify();
            hasPosition = true;
            x = nextX;
            y = nextY;
        }
        return CallNextHookEx(mouse, code, message, data);
    }

    private void Notify()
    {
        if (notified)
            return;
        notified = true;
        int current = generation;
        dispatcher.InvokeAsync(() =>
        {
            if (generation == current)
                interrupt();
        });
    }

    internal void Stop()
    {
        generation++;
        if (keyboard != 0) UnhookWindowsHookEx(keyboard);
        if (mouse != 0) UnhookWindowsHookEx(mouse);
        keyboard = mouse = 0;
        hasPosition = notified = false;
    }

    public void Dispose() => Stop();

    private delegate nint HookProc(int code, nint message, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SetWindowsHookEx(int id, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint handle);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint handle, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);
}
