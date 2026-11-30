using Tavi.Core;
using Tavi.Windows.Native;

namespace Tavi.Windows.Tracking;

/// <summary>
/// The window's own system menu (Restore, Move, Size, Minimize, Maximize, Close, plus anything the application added).
/// Tavi does not build this menu. The chosen command is posted back to that window; the menu handle is not destroyed
/// because it belongs to the window.
/// </summary>
internal static class SystemMenu
{
    public static Result Show(nint hwnd, nint ownerHwnd)
    {
        if (ownerHwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return Result.Fail("gone", "The window no longer exists.");

        var menu = NativeMethods.GetSystemMenu(hwnd, false);
        if (menu == 0) return Result.Fail("noSystemMenu", "This window has no system menu.");

        if (!NativeMethods.GetCursorPos(out var point))
            return Result.Fail("systemMenuFailed", "The system menu could not be shown.");

        // TrackPopupMenu only dismisses on an outside click when its owner is the foreground window.
        NativeMethods.SetForegroundWindow(ownerHwnd);
        var flags = NativeMethods.TpmReturnCmd | NativeMethods.TpmNoNotify | NativeMethods.TpmRightButton | NativeMethods.TpmBottomAlign;
        var chosen = NativeMethods.TrackPopupMenuEx(menu, flags, point.X, point.Y, ownerHwnd, 0);
        NativeMethods.PostMessageW(ownerHwnd, NativeMethods.WmNull, 0, 0);
        if (chosen == 0) return Result.Ok;

        if (NativeMethods.PostMessageW(hwnd, NativeMethods.WmSysCommand, chosen, 0)) return Result.Ok;
        var err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        return err == 5
            ? Result.Fail("systemMenuDenied", "Windows did not allow the window's menu command.", err)
            : Result.Fail("systemMenuFailed", "The window's menu command could not be sent.", err);
    }
}
