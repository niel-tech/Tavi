using System.Runtime.InteropServices;

namespace Tavi.Windows.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint
{
    public int X, Y;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct MonitorInfoEx
{
    public int Size;
    public NativeRect Monitor, Work;
    public uint Flags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
}

[StructLayout(LayoutKind.Sequential)]
internal struct AppBarData
{
    public int Size;
    public nint Hwnd;
    public uint CallbackMessage, Edge;
    public NativeRect Rect;
    public nint Param;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WindowPlacementNative
{
    public int Length, Flags, ShowCmd;
    public NativePoint MinPosition, MaxPosition;
    public NativeRect NormalPosition;
}

[StructLayout(LayoutKind.Sequential)]
internal struct FileTime
{
    public uint Low, High;
    public readonly long Value => ((long)High << 32) | Low;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ProcessBasicInformation
{
    public nint ExitStatus, PebBaseAddress, AffinityMask, BasePriority, UniqueProcessId, InheritedFromUniqueProcessId;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct ShellExecuteInfo
{
    public int Size;
    public uint Mask;
    public nint Hwnd;
    public string? Verb;
    public string File;
    public string? Parameters;
    public string? Directory;
    public int Show;
    public nint InstApp, IdList;
    public string? Class;
    public nint KeyClass;
    public uint HotKey;
    public nint Icon, Process;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct StartupInfo
{
    public int Size;
    public string? Reserved, Desktop, Title;
    public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
    public short ShowWindow, ReservedCb;
    public nint ReservedPtr, StdInput, StdOutput, StdError;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ProcessInformation
{
    public nint Process, Thread;
    public int ProcessId, ThreadId;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct CredUiInfo
{
    public int Size;
    public nint Parent;
    public string Message, Caption;
    public nint Banner;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BitmapNative
{
    public int Type, Width, Height, WidthBytes;
    public ushort Planes, BitsPixel;
    public nint Bits;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SizeNative
{
    public int Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DwmThumbnailProperties
{
    public uint Flags;
    public NativeRect Destination;
    public NativeRect Source;
    public byte Opacity;
    [MarshalAs(UnmanagedType.Bool)] public bool Visible;
    [MarshalAs(UnmanagedType.Bool)] public bool SourceClientAreaOnly;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MessageNative
{
    public nint Hwnd;
    public uint Message;
    public nint WParam, LParam;
    public uint Time;
    public NativePoint Point;
}

internal delegate bool EnumWindowsProc(nint hwnd, nint lParam);
internal delegate bool MonitorEnumProc(nint monitor, nint dc, ref NativeRect rect, nint data);
internal delegate void WinEventProc(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time);
internal delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data);

internal static class NativeMethods
{
    public const int GwlExStyle = -20;
    public const long WsExToolWindow = 0x80, WsExNoActivate = 0x08000000, WsExAppWindow = 0x40000, WsExTransparent = 0x20;
    public const uint SwpNoActivate = 0x10, SwpNoZOrder = 0x4, SwpShowWindow = 0x40, SwpNoOwnerZOrder = 0x200, SwpNoMove = 0x2, SwpNoSize = 0x1;
    public static readonly nint HwndTopmost = new(-1), HwndNoTopmost = new(-2);
    public const int SwShow = 5;
    public const int SwHide = 0, SwShowNormal = 1, SwShowMaximized = 3, SwShowNoActivate = 4, SwRestore = 9, SwShowMinimized = 2, SwShowNa = 8;
    public const uint MonitorDefaultToNearest = 2, MonitorDefaultToPrimary = 1;
    public const uint WmDpiChanged = 0x02E0, WmDisplayChange = 0x007E, WmSettingChange = 0x001A, WmDestroy = 0x0002, WmPosChanged = 0x0047, WmEndSession = 0x0016;
    public const uint AbmGetState = 4, AbmGetTaskbarPos = 5, AbmSetState = 10;
    public const uint AbsAutoHide = 0x1;
    public const uint WsPopup = 0x80000000, WsExLayered = 0x80000, WsExTopmost = 0x8, LwaAlpha = 0x2;
    public const uint EventSystemForeground = 0x3, EventSystemMinimizeStart = 0x16, EventSystemMinimizeEnd = 0x17,
        EventObjectDestroy = 0x8001, EventObjectShow = 0x8002, EventObjectHide = 0x8003, EventObjectNameChange = 0x800C,
        EventObjectCloaked = 0x8017, EventObjectUncloaked = 0x8018, EventObjectLocationChange = 0x800B;
    public const uint WineventOutOfContext = 0, WineventSkipOwnProcess = 2;
    public const uint ProcessQueryLimitedInformation = 0x1000;
    public const int DwmwaCloaked = 14;
    public const uint QsAllInput = 0x4FF, MwmoInputAvailable = 0x4, WaitObject0 = 0, WaitTimeout = 258;
    public const uint PmRemove = 1;
    public const uint ShowCmdNormal = 1, ShowCmdMinimized = 2, ShowCmdMaximized = 3;
    public const int WpfRestoreToMaximized = 2;

    // ---- user32 ----
    [DllImport("user32.dll")] public static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] public static extern nint MonitorFromRect(ref NativeRect rect, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(nint monitor, ref MonitorInfoEx info);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnumProc proc, nint data);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] public static extern nint GetSystemMenu(nint hwnd, bool revert);
    [DllImport("user32.dll")] public static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
    public const uint WmNull = 0;
    public const uint WmSysCommand = 0x0112;
    public const uint TpmRightButton = 0x0002;
    public const uint TpmBottomAlign = 0x0020;
    public const uint TpmNoNotify = 0x0080;
    public const uint TpmReturnCmd = 0x0100;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindowW(string? className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindowExW(nint parent, nint childAfter, string? className, string? windowName);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint CreateWindowExW(uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetLayeredWindowAttributes(nint hwnd, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll")] public static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc proc, nint param);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(nint hwnd, [Out] char[] text, int max);
    [DllImport("user32.dll")] public static extern int GetWindowTextLengthW(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(nint hwnd, [Out] char[] text, int max);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] public static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    public const uint WmClose = 0x0010;
    [DllImport("user32.dll", SetLastError = true)] public static extern bool GetWindowPlacement(nint hwnd, ref WindowPlacementNative placement);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPlacement(nint hwnd, ref WindowPlacementNative placement);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] public static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] public static extern uint MsgWaitForMultipleObjectsEx(uint count, nint[] handles, uint milliseconds, uint wakeMask, uint flags);
    [DllImport("user32.dll")] public static extern bool PeekMessageW(out MessageNative message, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MessageNative message);
    [DllImport("user32.dll")] public static extern nint DispatchMessageW(ref MessageNative message);

    // ---- gdi32 ----
    [DllImport("gdi32.dll")] public static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] public static extern int GetObjectW(nint obj, int size, out BitmapNative bitmap);

    // ---- dwmapi / shcore / comctl32 ----
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("dwmapi.dll")] public static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out SizeNative size);
    [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref DwmThumbnailProperties properties);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("comctl32.dll")] public static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] public static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] public static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);

    // ---- shell32 ----
    [DllImport("shell32.dll")] public static extern nuint SHAppBarMessage(uint message, ref AppBarData data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHCreateItemFromParsingName(string path, nint bindContext, ref Guid iid, out nint item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern nint CommandLineToArgvW(string commandLine, out int count);

    // ---- kernel32 / advapi32 / ntdll ----
    [DllImport("kernel32.dll", SetLastError = true)] public static extern nint OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetExitCodeProcess(nint process, out uint exitCode);
    [DllImport("kernel32.dll")] public static extern int GetProcessId(nint process);
    [DllImport("kernel32.dll")] public static extern bool GetProcessTimes(nint process, out FileTime creation, out FileTime exit, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] name, ref int size);
    [DllImport("kernel32.dll")] public static extern nint LocalFree(nint memory);
    [DllImport("advapi32.dll", SetLastError = true)] public static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32.dll", SetLastError = true)] public static extern bool GetTokenInformation(nint token, int infoClass, nint info, int length, out int returned);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateProcessWithLogonW(string user, string? domain, nint password, uint logonFlags, string? application, nint commandLine,
        uint creationFlags, nint environment, string? directory, ref StartupInfo startup, out ProcessInformation process);
    [DllImport("ntdll.dll")] public static extern int NtQueryInformationProcess(nint process, int infoClass, out ProcessBasicInformation info, int length, out int returned);
    [DllImport("kernel32.dll", EntryPoint = "RtlZeroMemory")] public static extern void ZeroMemory(nint destination, nuint length);

    // ---- credui ----
    [DllImport("credui.dll", CharSet = CharSet.Unicode)]
    public static extern int CredUIPromptForWindowsCredentialsW(ref CredUiInfo info, int authError, ref uint authPackage, nint inBuffer, uint inSize,
        out nint outBuffer, out uint outSize, ref bool save, uint flags);
    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CredPackAuthenticationBufferW(uint flags, string user, string password, nint buffer, ref uint size);
    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CredUnPackAuthenticationBufferW(uint flags, nint authBuffer, uint authSize, nint user, ref uint userChars,
        nint domain, ref uint domainChars, nint password, ref uint passwordChars);
    [DllImport("ole32.dll")] public static extern void CoTaskMemFree(nint memory);

    public static int Win32Error => Marshal.GetLastWin32Error();
}
