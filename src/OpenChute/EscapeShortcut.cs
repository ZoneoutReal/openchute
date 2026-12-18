using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace OpenChute;

// Observes only Escape while the indicator is active. A normal single Escape still reaches the foreground app.
internal sealed class EscapeShortcut : IDisposable
{
    private readonly HookProc callback;
    private readonly Dispatcher dispatcher;
    private readonly Action stop;

    internal EscapeShortcut(Dispatcher dispatcher, Action stop)
    {
        this.dispatcher = dispatcher;
        this.stop = stop;
        callback = OnKey;
    }
    private nint hook;
    private long lastEscape;
    private bool down;

    internal bool Start()
    {
        if (hook != 0)
            return true;
        hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        return hook != 0;
    }

    private nint OnKey(int code, nint message, nint data)
    {
        if (code >= 0 && Marshal.ReadInt32(data) == 0x1B)
        {
            if (message == 0x0101 || message == 0x0105)
                down = false;
            else if ((message == 0x0100 || message == 0x0104) && !down)
            {
                down = true;
                long now = Environment.TickCount64;
                if (lastEscape != 0 && now - lastEscape <= 1000)
                {
                    lastEscape = 0;
                    dispatcher.InvokeAsync(stop);
                    return 1;
                }
                lastEscape = now;
            }
        }
        return CallNextHookEx(hook, code, message, data);
    }

    internal void Stop()
    {
        if (hook != 0)
            UnhookWindowsHookEx(hook);
        hook = 0;
        lastEscape = 0;
        down = false;
    }

    public void Dispose() => Stop();

    private delegate nint HookProc(int code, nint message, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SetWindowsHookEx(int id, HookProc callback, nint module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? module);
}
