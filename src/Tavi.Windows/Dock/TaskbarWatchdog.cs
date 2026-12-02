using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Tavi.Windows.Dock;

/// <summary>
/// A forced end of Tavi (Task Manager "End task", "End process tree", a crash) runs no code in that process, so it cannot
/// put the taskbar back. While Tavi has switched auto-hide on, this same executable runs a second time in this mode: a
/// process without window or mutex that waits for the Tavi process to end, however it ends, and then restores through
/// <see cref="TaskbarRecovery.Restore"/>.
/// <para>
/// The watcher must not belong to Tavi's process tree: ending the tree or the app group would end it together with Tavi
/// and nothing would be restored. So Tavi starts a short-lived launcher process (<see cref="LaunchSwitch"/>) that starts the
/// watcher and exits at once. The watcher's parent is then gone, and a kill that follows parent links does not reach it.
/// Killing every process by image name, power loss and the end of the Windows session still end it; the next Tavi start
/// then restores from the marker.
/// </para>
/// <para>
/// The watcher ends on its own when the marker file disappears while Tavi runs, which is how an orderly restore (leaving
/// the mode) releases it. It runs unelevated, reads only the marker and never sees credentials. Both modes run before the
/// single-instance mutex, like <see cref="Launching.ElevatedIdentityLaunch"/>.
/// </para>
/// </summary>
public static class TaskbarWatchdog
{
    public const string Switch = "--tavi-taskbar-watchdog";
    public const string LaunchSwitch = "--tavi-taskbar-watchdog-launch";
    private const int ErrorInvalidParameter = 87;
    private const int ErrorCannotStart = 1;
    private static readonly TimeSpan MarkerPollInterval = TimeSpan.FromSeconds(1);

    /// <summary><c>null</c> when this process is the dock. Any other result is the process exit code.</summary>
    public static int? TryRun(string[] args)
    {
        if (args.Length == 0) return null;
        var isWatcher = string.Equals(args[0], Switch, StringComparison.Ordinal);
        var isLauncher = string.Equals(args[0], LaunchSwitch, StringComparison.Ordinal);
        if (!isWatcher && !isLauncher) return null;
        if (args.Length != 4 || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
            || !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var startTicks))
            return ErrorInvalidParameter;
        if (isLauncher) return Detach(processId, startTicks, args[3]) ? 0 : ErrorCannotStart;
        return Run(processId, startTicks, args[3], ShellTaskbarControl.Instance, MarkerPollInterval);
    }

    internal static int Run(int processId, long startTicks, string markerPath, ITaskbarControl control, TimeSpan markerPoll)
    {
        if (!WaitForExit(processId, startTicks, markerPath, markerPoll)) return 0;
        TaskbarRecovery.Restore(markerPath, control);
        return 0;
    }

    /// <returns>True when the process ended (or was never the expected one); false when the marker vanished first.</returns>
    private static bool WaitForExit(int processId, long startTicks, string markerPath, TimeSpan markerPoll)
    {
        try
        {
            using var watched = Process.GetProcessById(processId);
            // A recycled process id belongs to another program; waiting for it would hold the restore back as long as it lives.
            if (watched.StartTime.ToUniversalTime().Ticks != startTicks) return true;
            while (!watched.WaitForExit(markerPoll))
            {
                // The orderly restore deleted the marker: nothing is left to put back, so the watcher is no longer needed.
                if (!File.Exists(markerPath)) return false;
            }

            return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The process is already gone (ArgumentException) or cannot be queried: restore now.
            return true;
        }
    }

    /// <summary>
    /// Asks a launcher process to start the watcher for the current process. False when it cannot start, for example
    /// under <c>dotnet.exe</c> in a developer run; the restore at the next start then remains the only safety net.
    /// </summary>
    internal static bool Start(string markerPath)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            using var launcher = Spawn(LaunchSwitch, self.Id, self.StartTime.ToUniversalTime().Ticks, markerPath);
            return launcher is not null;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Runs in the launcher process: starts the watcher, which then outlives this process and Tavi's tree.</summary>
    private static bool Detach(int processId, long startTicks, string markerPath)
    {
        try
        {
            using var watcher = Spawn(Switch, processId, startTicks, markerPath);
            return watcher is not null;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static Process? Spawn(string mode, int processId, long startTicks, string markerPath)
    {
        var path = Environment.ProcessPath;
        if (path is null || string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase)) return null;
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add(mode);
        info.ArgumentList.Add(processId.ToString(CultureInfo.InvariantCulture));
        info.ArgumentList.Add(startTicks.ToString(CultureInfo.InvariantCulture));
        info.ArgumentList.Add(markerPath);
        return Process.Start(info);
    }
}
