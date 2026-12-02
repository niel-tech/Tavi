using Tavi.Core.Geometry;
using Tavi.Windows.Native;

namespace Tavi.Windows;

/// <summary>Small public Win32 helpers shared by the dock and popup windows; WinUI code stays free of P/Invoke.</summary>
public static class WindowShaping
{
    /// <summary>No taskbar button and no Alt+Tab entry; optionally never activated by a click (dock surface).</summary>
    public static void MakeToolWindow(nint hwnd, bool noActivate)
    {
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        var add = (nint)NativeMethods.WsExToolWindow | (noActivate ? (nint)NativeMethods.WsExNoActivate : 0);
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, ex | add);
    }

    /// <summary>
    /// Uniform window opacity. WinUI's swap chain has no per-pixel alpha, so a small overlay uses this to let the desktop
    /// show through the whole pill, text included.
    /// </summary>
    public static void SetOpacity(nint hwnd, byte alpha)
    {
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, ex | (nint)NativeMethods.WsExLayered);
        NativeMethods.SetLayeredWindowAttributes(hwnd, 0, alpha, NativeMethods.LwaAlpha);
    }

    /// <summary>Lets pointer events pass through a pure display overlay (hover banner).</summary>
    public static void MakeClickThrough(nint hwnd)
    {
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, ex | (nint)NativeMethods.WsExTransparent);
    }

    /// <summary>
    /// Turns off the Windows 11 frame (1 px border and system corner rounding). The dock and popups get their shape only
    /// from <see cref="SetRoundedRegion"/>; otherwise the system's smaller corner radius and border show as a rim around it.
    /// Both attributes are documented DWM window attributes and silently unsupported before Windows 11 (the call just fails).
    /// </summary>
    public static void RemoveSystemFrame(nint hwnd)
    {
        const int DwmwaNcRenderingPolicy = 2, DwmwaWindowCornerPreference = 33, DwmwaBorderColor = 34;
        const int DoNotRound = 1, NcRenderingDisabled = 1;
        const uint ColorNone = 0xFFFFFFFE;
        var corner = DoNotRound;
        var border = ColorNone;
        // Disabled non-client rendering also removes the system drop shadow, which would otherwise show as dark lines along
        // the straight edges of the shaped window (the region clips corners but not the shadow's edge pixels).
        var nc = NcRenderingDisabled;
        _ = DwmSetWindowAttribute(hwnd, DwmwaNcRenderingPolicy, ref nc, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref border, sizeof(uint));
    }

    /// <summary>
    /// Enables Windows 11 DWM rounded corners (hardware-antialiased, no 1-bit GDI stair-stepping). Returns false on
    /// older Windows versions where DWMWA_WINDOW_CORNER_PREFERENCE is unsupported, so callers can fall back to a region.
    /// </summary>
    public static bool EnableNativeRounding(nint hwnd)
    {
        const int DwmwaWindowCornerPreference = 33;
        const int Round = 2; // DWMWCP_ROUND
        var corner = Round;
        return DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int)) == 0;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref uint value, int size);

    /// <summary>Clips the window to a rounded rectangle; clicks outside the shape reach the window below.</summary>
    public static bool SetRoundedRegion(nint hwnd, int widthPx, int heightPx, int radiusPx)
    {
        // The system owns the region once SetWindowRgn succeeds; it is freed here only when the call fails.
        var region = NativeMethods.CreateRoundRectRgn(1, 1, widthPx - 1, heightPx - 1, radiusPx * 2, radiusPx * 2);
        if (NativeMethods.SetWindowRgn(hwnd, region, true) != 0) return true;
        NativeMethods.DeleteObject(region);
        return false;
    }

    public static void PlaceTopmost(nint hwnd, RectPx bounds, bool activate)
    {
        var flags = NativeMethods.SwpShowWindow | (activate ? 0 : NativeMethods.SwpNoActivate);
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HwndTopmost, bounds.Left, bounds.Top, bounds.Width, bounds.Height, flags);
    }

    /// <summary>
    /// Shows a window without activating it, directly below <paramref name="aboveHwnd"/> in the topmost band, so an overlay
    /// (window preview) never covers the popup that triggered it.
    /// </summary>
    public static void PlaceBelow(nint hwnd, RectPx bounds, nint aboveHwnd)
    {
        var flags = NativeMethods.SwpShowWindow | NativeMethods.SwpNoActivate;
        NativeMethods.SetWindowPos(hwnd, aboveHwnd, bounds.Left, bounds.Top, bounds.Width, bounds.Height, flags);
    }

    /// <summary>
    /// Restores and raises one of Tavi's own windows. The dock never activates, so the foreground lock can refuse
    /// SetForegroundWindow; the short topmost step raises the window above the others even then.
    /// </summary>
    public static void BringToFront(nint hwnd)
    {
        NativeMethods.ShowWindow(hwnd, NativeMethods.IsIconic(hwnd) ? NativeMethods.SwRestore : NativeMethods.SwShow);
        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpShowWindow;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HwndTopmost, 0, 0, 0, 0, flags);
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HwndNoTopmost, 0, 0, 0, 0, flags);
        NativeMethods.SetForegroundWindow(hwnd);
    }

    public static void Hide(nint hwnd) => NativeMethods.ShowWindow(hwnd, NativeMethods.SwHide);

    public static RectPx GetWindowRect(nint hwnd) =>
        NativeMethods.GetWindowRect(hwnd, out var r) ? new RectPx(r.Left, r.Top, r.Right, r.Bottom) : default;

    public static bool ContainsCursor(RectPx rect)
    {
        if (!NativeMethods.GetCursorPos(out var point)) return false;
        return point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom;
    }

    /// <summary>
    /// Pointer position in screen pixels. A window that follows the pointer moves under it, so window-relative pointer
    /// coordinates would shift with every step; the screen position does not.
    /// </summary>
    public static (int X, int Y)? CursorPosition() =>
        NativeMethods.GetCursorPos(out var point) ? (point.X, point.Y) : null;

    /// <summary>Monitor, work area and effective DPI containing the point (nearest monitor when outside all).</summary>
    public static MonitorGeometry? MonitorAt(int x, int y)
    {
        var rect = new NativeRect { Left = x, Top = y, Right = x + 1, Bottom = y + 1 };
        var monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MonitorDefaultToNearest);
        return monitor != 0 && Monitors.TryDescribe(monitor, out var info) ? info.Geometry : null;
    }

    public static IReadOnlyList<MonitorInfoPx> AllMonitors() => Monitors.Enumerate();

    /// <summary>Registers a live DWM thumbnail of <paramref name="sourceHwnd"/> on <paramref name="destinationHwnd"/>. Returns 0 on failure.</summary>
    public static nint RegisterThumbnail(nint destinationHwnd, nint sourceHwnd) =>
        destinationHwnd != 0 && sourceHwnd != 0 && NativeMethods.DwmRegisterThumbnail(destinationHwnd, sourceHwnd, out var handle) == 0
            ? handle
            : 0;

    /// <summary>Places a registered DWM thumbnail inside <paramref name="slot"/>, preserving the source window's aspect ratio.</summary>
    public static bool UpdateThumbnail(nint thumbnail, RectPx slot, byte opacity = 255)
    {
        if (thumbnail == 0 || slot.Width <= 0 || slot.Height <= 0) return false;
        var dest = slot;
        if (NativeMethods.DwmQueryThumbnailSourceSize(thumbnail, out var src) == 0 && src.Width > 0 && src.Height > 0)
        {
            var scale = Math.Min((double)slot.Width / src.Width, (double)slot.Height / src.Height);
            var w = Math.Max(1, (int)Math.Round(src.Width * scale));
            var h = Math.Max(1, (int)Math.Round(src.Height * scale));
            var left = slot.Left + ((slot.Width - w) / 2);
            var top = slot.Top + ((slot.Height - h) / 2);
            dest = new RectPx(left, top, left + w, top + h);
        }

        const uint DwmTnpRectDestination = 0x1, DwmTnpOpacity = 0x4, DwmTnpVisible = 0x8, DwmTnpSourceClientAreaOnly = 0x10;
        var props = new DwmThumbnailProperties
        {
            Flags = DwmTnpRectDestination | DwmTnpOpacity | DwmTnpVisible | DwmTnpSourceClientAreaOnly,
            Destination = new NativeRect { Left = dest.Left, Top = dest.Top, Right = dest.Right, Bottom = dest.Bottom },
            Opacity = opacity,
            Visible = true,
            SourceClientAreaOnly = false,
        };
        return NativeMethods.DwmUpdateThumbnailProperties(thumbnail, ref props) == 0;
    }

    /// <summary>Size in pixels of the window behind a registered thumbnail, or null when DWM cannot report it.</summary>
    public static (int Width, int Height)? ThumbnailSourceSize(nint thumbnail) =>
        thumbnail != 0 && NativeMethods.DwmQueryThumbnailSourceSize(thumbnail, out var src) == 0 && src.Width > 0 && src.Height > 0
            ? (src.Width, src.Height)
            : null;

    public static void UnregisterThumbnail(nint thumbnail)
    {
        if (thumbnail != 0) _ = NativeMethods.DwmUnregisterThumbnail(thumbnail);
    }
}
