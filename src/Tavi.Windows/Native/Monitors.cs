using System.Runtime.InteropServices;
using Tavi.Core.Geometry;

namespace Tavi.Windows.Native;

internal static class Monitors
{
    public static IReadOnlyList<MonitorInfoPx> Enumerate()
    {
        var list = new List<MonitorInfoPx>();
        NativeMethods.EnumDisplayMonitors(0, 0, (nint monitor, nint dc, ref NativeRect rect, nint data) =>
        {
            if (TryDescribe(monitor, out var info)) list.Add(info);
            return true;
        }, 0);
        return list;
    }

    public static MonitorInfoPx? ForWindow(nint hwnd, uint fallbackFlags = NativeMethods.MonitorDefaultToPrimary)
    {
        var monitor = NativeMethods.MonitorFromWindow(hwnd, fallbackFlags);
        return monitor != 0 && TryDescribe(monitor, out var info) ? info : null;
    }

    public static bool TryDescribe(nint monitor, out MonitorInfoPx info)
    {
        var mi = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), Device = "" };
        if (!NativeMethods.GetMonitorInfo(monitor, ref mi))
        {
            info = null!;
            return false;
        }

        // Effective DPI is per monitor; 96 is the documented neutral value when the query fails.
        var dpi = NativeMethods.GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX > 0 ? dpiX : 96;
        info = new MonitorInfoPx(
            mi.Device,
            new MonitorGeometry(ToRect(mi.Monitor), ToRect(mi.Work), dpi),
            (mi.Flags & 1) != 0);
        return true;
    }

    /// <summary>
    /// Window placement (GetWindowPlacement) uses workspace coordinates: relative to the work-area origin of the primary
    /// monitor. Adding this offset converts them to screen coordinates.
    /// </summary>
    public static (int X, int Y) WorkspaceOffset(IReadOnlyList<MonitorInfoPx> monitors)
    {
        var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        return (primary.Geometry.WorkArea.Left, primary.Geometry.WorkArea.Top);
    }

    public static RectPx ToRect(NativeRect r) => new(r.Left, r.Top, r.Right, r.Bottom);
}
