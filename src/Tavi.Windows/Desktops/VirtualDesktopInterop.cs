using System.Runtime.InteropServices;

namespace Tavi.Windows.Desktops;

// COM layouts for Windows 11 build 22000, validated in S01 against the registry ground truth (docs/compatibility.md).
// IIDs are the ones Windows registers under HKCR\Interface on that build. A different build gets a different layout
// only after it passed the same validation; until then the adapter is not created (UnavailableVirtualDesktopService).

[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IServiceProviderCom
{
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object QueryService(ref Guid service, ref Guid riid);
}

[ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IObjectArrayCom
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetAt(int index, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object obj);
}

// HSTRING results are raw pointers because .NET (Core) has no UnmanagedType.HString.
[ComImport, Guid("536D3495-B208-4CC9-AE26-DE8111275BF8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktop22000
{
    [PreserveSig] int IsViewVisible(nint view, out int visible);
    [PreserveSig] int GetId(out Guid id);
    [PreserveSig] int Unknown5(out nint value);
    [PreserveSig] int GetName(out nint hstring);
    [PreserveSig] int GetWallpaperPath(out nint hstring);
}

[ComImport, Guid("B2F925B9-5A0F-4D2E-9F4D-2B1507593C10"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopManagerInternal22000
{
    [PreserveSig] int GetCount(nint hWndOrMon, out int count);                                                  // 3
    [PreserveSig] int MoveViewToDesktop(nint view, IVirtualDesktop22000 desktop);                               // 4
    [PreserveSig] int CanViewMoveDesktops(nint view, out int can);                                              // 5
    [PreserveSig] int GetCurrentDesktop(nint hWndOrMon, out IVirtualDesktop22000 desktop);                      // 6
    [PreserveSig] int GetDesktops(nint hWndOrMon, out IObjectArrayCom desktops);                                // 7
    [PreserveSig] int GetAdjacentDesktop(IVirtualDesktop22000 from, int direction, out IVirtualDesktop22000 desktop); // 8
    [PreserveSig] int SwitchDesktop(nint hWndOrMon, IVirtualDesktop22000 desktop);                              // 9
    [PreserveSig] int CreateDesktop(nint hWndOrMon, out IVirtualDesktop22000 desktop);                          // 10
    [PreserveSig] int MoveDesktop(IVirtualDesktop22000 desktop, nint hWndOrMon, int index);                     // 11
    [PreserveSig] int RemoveDesktop(IVirtualDesktop22000 remove, IVirtualDesktop22000 fallback);                // 12
    [PreserveSig] int FindDesktop(ref Guid id, out IVirtualDesktop22000 desktop);                               // 13
    [PreserveSig] int GetDesktopSwitchIncludeExcludeViews(IVirtualDesktop22000 d, out IObjectArrayCom a, out IObjectArrayCom b); // 14
    [PreserveSig] int SetDesktopName(IVirtualDesktop22000 desktop, nint hstring);                               // 15
}

[ComImport, Guid("0CD45E71-D927-4F15-8B0A-8FEF525337BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopNotificationService22000
{
    [PreserveSig] int Register(IVirtualDesktopNotification22000 notification, out uint cookie);
    [PreserveSig] int Unregister(uint cookie);
}

// Invalidation signal only: every argument is an opaque pointer that is never dereferenced, so a wrong guess about the
// argument layout cannot crash Tavi or Explorer. State is always re-read through the validated queries.
[ComImport, Guid("CD403E52-DEED-4C13-B437-B98380F2B1E8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopNotification22000
{
    [PreserveSig] int Created(nint a, nint b, nint c, nint d);               // 3
    [PreserveSig] int DestroyBegin(nint a, nint b, nint c, nint d);          // 4
    [PreserveSig] int DestroyFailed(nint a, nint b, nint c, nint d);         // 5
    [PreserveSig] int Destroyed(nint a, nint b, nint c, nint d);             // 6
    [PreserveSig] int PerMonitorChanged(nint a, nint b, nint c, nint d);     // 7
    [PreserveSig] int Moved(nint a, nint b, nint c, nint d);                 // 8
    [PreserveSig] int Renamed(nint a, nint b, nint c, nint d);               // 9
    [PreserveSig] int ViewChanged(nint a, nint b, nint c, nint d);           // 10
    [PreserveSig] int CurrentChanged(nint a, nint b, nint c, nint d);        // 11
    [PreserveSig] int WallpaperChanged(nint a, nint b, nint c, nint d);      // 12
}

/// <summary>The documented interface: window desktop query. MoveWindowToDesktop only works for windows of the calling process.</summary>
[ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopManagerCom
{
    [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint topLevelWindow, out int onCurrent);
    [PreserveSig] int GetWindowDesktopId(nint topLevelWindow, out Guid desktopId);
    [PreserveSig] int MoveWindowToDesktop(nint topLevelWindow, ref Guid desktopId);
}

[ClassInterface(ClassInterfaceType.None)]
internal sealed class DesktopNotificationSink(Action invalidated) : IVirtualDesktopNotification22000
{
    private int Signal()
    {
        invalidated();
        return 0;
    }

    public int Created(nint a, nint b, nint c, nint d) => Signal();
    public int DestroyBegin(nint a, nint b, nint c, nint d) => 0;
    public int DestroyFailed(nint a, nint b, nint c, nint d) => Signal();
    public int Destroyed(nint a, nint b, nint c, nint d) => Signal();
    public int PerMonitorChanged(nint a, nint b, nint c, nint d) => Signal();
    public int Moved(nint a, nint b, nint c, nint d) => Signal();
    public int Renamed(nint a, nint b, nint c, nint d) => Signal();
    // Fires for every window change on any desktop; ignored on purpose, the window tracker has its own events.
    public int ViewChanged(nint a, nint b, nint c, nint d) => 0;
    public int CurrentChanged(nint a, nint b, nint c, nint d) => Signal();
    public int WallpaperChanged(nint a, nint b, nint c, nint d) => 0;
}

internal static class HString
{
    [DllImport("combase.dll")] private static extern nint WindowsGetStringRawBuffer(nint hstring, out uint length);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint hstring);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, int length, out nint hstring);

    /// <summary>Reads and frees an HSTRING returned by a COM method (the caller owns it).</summary>
    public static string Take(nint hstring)
    {
        if (hstring == 0) return "";
        try
        {
            var buffer = WindowsGetStringRawBuffer(hstring, out var length);
            return Marshal.PtrToStringUni(buffer, (int)length) ?? "";
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    public static nint Create(string value)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(value, value.Length, out var h));
        return h;
    }

    public static void Delete(nint hstring)
    {
        if (hstring != 0) WindowsDeleteString(hstring);
    }
}
