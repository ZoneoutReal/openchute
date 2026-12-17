using System.Threading;
using System.Windows;

namespace OpenChute;

public partial class App : Application
{
    private readonly Mutex instance = new(false, @"Local\OpenChute");
    private bool ownsInstance;

    protected override void OnStartup(StartupEventArgs args)
    {
        try
        {
            ownsInstance = instance.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsInstance = true;
        }

        if (!ownsInstance)
        {
            MessageBox.Show("OpenChute is already running.", "OpenChute");
            Shutdown();
            return;
        }
        base.OnStartup(args);
    }

    protected override void OnExit(ExitEventArgs args)
    {
        if (ownsInstance)
            instance.ReleaseMutex();
        instance.Dispose();
        base.OnExit(args);
    }
}
