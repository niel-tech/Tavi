using System.Runtime.InteropServices;
using Tavi.Windows.Native;

namespace Tavi.Windows.Dock;

/// <summary>
/// The native taskbar operations of the taskbar-hidden mode (docs/04 mode C). Behind an interface so the recovery
/// (<see cref="TaskbarRecovery"/>) can be tested without touching the real shell.
/// </summary>
internal interface ITaskbarControl
{
    void SetAutoHide(bool autoHide);

    /// <summary>Shows every taskbar window that is hidden, without activating it.</summary>
    void ShowBars();
}

/// <summary>
/// The only place that reads or changes the Windows taskbar: auto-hide through the documented <c>SHAppBarMessage</c>
/// and visibility through <c>ShowWindow</c> on the taskbar windows. The dock host and the watcher process
/// (<see cref="TaskbarWatchdog"/>) both use it, so the restore after a crash is the same code as the restore on exit.
/// </summary>
internal sealed class ShellTaskbarControl : ITaskbarControl
{
    public static ShellTaskbarControl Instance { get; } = new();

    public static uint ReadState()
    {
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>() };
        return (uint)NativeMethods.SHAppBarMessage(NativeMethods.AbmGetState, ref data);
    }

    public static bool ReadAutoHide() => (ReadState() & NativeMethods.AbsAutoHide) != 0;

    /// <summary>
    /// ABM_SETSTATE replaces both flags, so the always-on-top flag is carried over; writing auto-hide alone would switch
    /// off the user's always-on-top setting as well. The watcher process owns no window, so the taskbar window is the
    /// handle for the dock and the watcher alike.
    /// </summary>
    public void SetAutoHide(bool autoHide)
    {
        var current = ReadState();
        var wanted = (current & ~NativeMethods.AbsAutoHide) | (autoHide ? NativeMethods.AbsAutoHide : 0);
        if (wanted == current) return;
        var data = new AppBarData
        {
            Size = Marshal.SizeOf<AppBarData>(),
            Hwnd = NativeMethods.FindWindowW("Shell_TrayWnd", null),
            Param = (nint)wanted,
        };
        NativeMethods.SHAppBarMessage(NativeMethods.AbmSetState, ref data);
    }

    public void ShowBars() => SetBarsHidden(false);

    /// <summary>
    /// Hides or shows the primary and every secondary taskbar. Only windows whose state differs are touched, and showing
    /// does not activate, so repeated calls neither flicker nor take focus from the user's application.
    /// </summary>
    public static void SetBarsHidden(bool hidden)
    {
        foreach (var tray in TaskbarWindows())
        {
            var visible = NativeMethods.IsWindowVisible(tray);
            if (hidden && visible) NativeMethods.ShowWindow(tray, NativeMethods.SwHide);
            else if (!hidden && !visible) NativeMethods.ShowWindow(tray, NativeMethods.SwShowNoActivate);
        }
    }

    /// <summary>Looked up on every call: Explorer recreates these windows when it restarts.</summary>
    private static IEnumerable<nint> TaskbarWindows()
    {
        var primary = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (primary != 0) yield return primary;
        nint previous = 0;
        while ((previous = NativeMethods.FindWindowExW(0, previous, "Shell_SecondaryTrayWnd", null)) != 0) yield return previous;
    }
}
