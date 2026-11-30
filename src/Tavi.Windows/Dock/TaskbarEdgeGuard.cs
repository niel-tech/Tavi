using Tavi.Core.Geometry;
using Tavi.Windows.Native;

namespace Tavi.Windows.Dock;

/// <summary>
/// A nearly transparent, non-activating strip along the bottom edge of the monitor. It exists only while the taskbar is
/// hidden in mode C (docs/04): Explorer reveals an auto-hidden bar when the pointer touches that edge, and this window
/// takes those pointer events instead. It is an intentional input window; it covers only the bottom rows of the monitor.
/// </summary>
internal sealed class TaskbarEdgeGuard : IDisposable
{
    // A layered window with alpha 1 is invisible but still receives pointer input. A colour key would let clicks pass.
    private const byte NearlyTransparent = 1;

    private nint _hwnd;

    /// <summary>Shows the strip of <paramref name="heightPx"/> physical pixels at the bottom of <paramref name="monitor"/>.</summary>
    public void Show(RectPx monitor, int heightPx)
    {
        var top = monitor.Bottom - heightPx;
        if (_hwnd == 0)
        {
            _hwnd = NativeMethods.CreateWindowExW(
                (uint)(NativeMethods.WsExLayered | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate | NativeMethods.WsExTopmost),
                "STATIC", null, NativeMethods.WsPopup, monitor.Left, top, monitor.Width, heightPx, 0, 0, 0, 0);
            // Without a window the taskbar is simply not guarded; the dock still works and the status shows the mode.
            if (_hwnd == 0) return;
            NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, NearlyTransparent, NativeMethods.LwaAlpha);
        }

        // Re-applied on every poll: a topmost window placed by Explorer later would otherwise sit above the strip.
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HwndTopmost, monitor.Left, top, monitor.Width, heightPx,
            NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
    }

    public void Hide()
    {
        if (_hwnd != 0) NativeMethods.ShowWindow(_hwnd, NativeMethods.SwHide);
    }

    public void Dispose()
    {
        if (_hwnd == 0) return;
        NativeMethods.DestroyWindow(_hwnd);
        _hwnd = 0;
    }
}
