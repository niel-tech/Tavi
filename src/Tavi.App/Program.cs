using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Tavi.Windows.Shell;

namespace Tavi.App;

public static class Program
{
    [STAThread]
    private static int Main()
    {
        // "Another user, as administrator" starts this same executable under that account. It has to finish before the
        // session mutex: otherwise it would only wake the dock that is already open, and the consent prompt would never appear.
        var helper = Tavi.Windows.Launching.ElevatedIdentityLaunch.TryRun(Environment.GetCommandLineArgs().Skip(1).ToArray());
        if (helper is int helperExit) return helperExit;

        // Single-file publish extracts the Windows App SDK beside this process. The path has to be set before any WinRT use.
        Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);

        // One Tavi per Windows session. A second start only asks the first to show Settings; it reads and writes nothing.
        using var instance = SingleInstance.Acquire();
        if (!instance.IsFirst)
        {
            instance.SignalFirstInstance();
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(callback =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(instance);
        });
        return 0;
    }
}
