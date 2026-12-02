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
        var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        var helper = Tavi.Windows.Launching.ElevatedIdentityLaunch.TryRun(args);
        if (helper is int helperExit) return helperExit;

        // The taskbar watcher is this executable too (docs/04 mode C). It must run before the mutex for the same reason:
        // as a second instance it would only wake the dock that is open, and the restore after a forced end would never run.
        var watchdog = Tavi.Windows.Dock.TaskbarWatchdog.TryRun(args);
        if (watchdog is int watchdogExit) return watchdogExit;

        // Single-file publish extracts the Windows App SDK beside this process. The path has to be set before any WinRT use.
        Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);

        // One Tavi per Windows session. A second start only asks the first to show Settings; it reads and writes nothing.
        using var instance = SingleInstance.Acquire();
        var autostart = Tavi.Windows.Startup.StartupRegistrationService.IsAutostartLaunch(args);
        if (!instance.IsFirst)
        {
            // A start from the Startup folder must not pop Settings open in a Tavi the user already started by hand.
            if (!autostart) instance.SignalFirstInstance();
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(callback =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(instance, autostart);
        });
        return 0;
    }
}
