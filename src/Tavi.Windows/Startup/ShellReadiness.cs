using Tavi.Windows.Native;

namespace Tavi.Windows.Startup;

/// <summary>
/// The delay of an autostart launch (docs/08 section 3). Windows starts Startup-folder programs while Explorer is still
/// building the desktop; a dock that attaches to a taskbar that does not exist yet would fall back or place itself wrongly.
/// So the start waits, without blocking the UI thread, until the taskbar window exists, then keeps a settle time so the
/// shell can finish its own startup before Tavi adds its window. A bounded wait: when the taskbar never appears, Tavi starts
/// anyway after the limit and the dock's own fallbacks apply, instead of never starting.
/// </summary>
public static class ShellReadiness
{
    public static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>True when the taskbar was found; false when the limit passed first and Tavi starts without it.</summary>
    public static Task<bool> WaitAsync(CancellationToken cancellationToken) =>
        WaitAsync(TaskbarExists, SettleDelay, Timeout, PollInterval, TimeProvider.System, cancellationToken);

    internal static async Task<bool> WaitAsync(Func<bool> ready, TimeSpan settle, TimeSpan timeout, TimeSpan poll, TimeProvider time, CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        while (!ready())
        {
            if (time.GetElapsedTime(started) >= timeout) return false;
            await Task.Delay(poll, time, cancellationToken).ConfigureAwait(false);
        }

        await Task.Delay(settle, time, cancellationToken).ConfigureAwait(false);
        return true;
    }

    // Existence, not visibility: a taskbar Tavi hid in an earlier crashed session is shown again by the dock host's own
    // recovery, and waiting for it to be visible would only delay the start by the whole timeout.
    private static bool TaskbarExists() => NativeMethods.FindWindowW("Shell_TrayWnd", null) != 0;
}
