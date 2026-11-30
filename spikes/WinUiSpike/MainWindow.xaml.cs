using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;
using Windows.Graphics;

namespace WinUiSpike;

// Throwaway S01 spike. Proves: shaped (rounded) bounded HWND, centered on the monitor work area with a gap, per-monitor
// DPI conversion, no taskbar button, no activation, pass-through outside the capsule, native taskbar state query.
// Usage: WinUiSpike.exe <outputJsonPath> [lifetimeSeconds]
public sealed partial class MainWindow : Window
{
    private const int CornerRadiusDip = 20, BottomGapDip = 10, WidthDip = 280, HeightDip = 64;

    public MainWindow()
    {
        InitializeComponent();
        var args = Environment.GetCommandLineArgs();
        var outPath = args.Length > 1 ? args[1] : null;
        var lifetime = args.Length > 2 ? int.Parse(args[2]) : 6;

        var hwnd = WindowNative.GetWindowHandle(this);
        var foregroundBefore = NativeMethods.GetForegroundWindow();

        var appWindow = AppWindow;
        if (appWindow.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(false, false);
            p.IsResizable = false; p.IsMinimizable = false; p.IsMaximizable = false; p.IsAlwaysOnTop = true;
        }
        appWindow.IsShownInSwitchers = false; // no taskbar button

        // Extended styles: tool window (no taskbar/alt-tab), no activation on click.
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE,
            (IntPtr)(ex | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE));

        var geometry = Place(hwnd, appWindow);
        appWindow.Show(false); // show without activation

        var timer = new Microsoft.UI.Dispatching.DispatcherQueueTimer[1];
        timer[0] = DispatcherQueue.CreateTimer();
        timer[0].Interval = TimeSpan.FromSeconds(2);
        timer[0].IsRepeating = false;
        timer[0].Tick += (_, _) =>
        {
            var report = Measure(hwnd, geometry, foregroundBefore);
            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            if (outPath != null) File.WriteAllText(outPath, json);
            var exit = DispatcherQueue.CreateTimer();
            exit.Interval = TimeSpan.FromSeconds(Math.Max(1, lifetime - 2));
            exit.IsRepeating = false;
            exit.Tick += (_, _) => Application.Current.Exit();
            exit.Start();
        };
        timer[0].Start();
    }

    private record Geo(int MonLeft, int MonTop, int MonRight, int MonBottom, int WorkLeft, int WorkTop, int WorkRight, int WorkBottom, uint Dpi, double Scale, int X, int Y, int W, int H);

    private static Geo Place(IntPtr hwnd, AppWindow appWindow)
    {
        // Monitor under the primary taskbar anchor: use the monitor the window is currently on (primary at startup).
        var mon = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        NativeMethods.GetMonitorInfo(mon, ref mi);
        NativeMethods.GetDpiForMonitor(mon, 0 /*MDT_EFFECTIVE_DPI*/, out var dpiX, out _);
        var scale = dpiX / 96.0;
        var w = (int)Math.Round(WidthDip * scale);
        var h = (int)Math.Round(HeightDip * scale);
        var gap = (int)Math.Round(BottomGapDip * scale);
        // Center on the monitor, not on global x=0. Bottom: work-area bottom (taskbar excluded) minus gap.
        var x = mi.rcMonitor.left + ((mi.rcMonitor.right - mi.rcMonitor.left) - w) / 2;
        var y = mi.rcWork.bottom - gap - h;
        appWindow.MoveAndResize(new RectInt32(x, y, w, h));

        // Rounded shape: bounded region on the real HWND (clicks outside the shape fall through to the window below).
        var r = (int)Math.Round(CornerRadiusDip * scale);
        var rgn = NativeMethods.CreateRoundRectRgn(0, 0, w + 1, h + 1, r * 2, r * 2);
        NativeMethods.SetWindowRgn(hwnd, rgn, true); // the system owns the region after this call
        return new Geo(mi.rcMonitor.left, mi.rcMonitor.top, mi.rcMonitor.right, mi.rcMonitor.bottom,
            mi.rcWork.left, mi.rcWork.top, mi.rcWork.right, mi.rcWork.bottom, dpiX, scale, x, y, w, h);
    }

    private static object Measure(IntPtr hwnd, Geo g, IntPtr foregroundBefore)
    {
        NativeMethods.GetWindowRect(hwnd, out var wr);
        var abd = new NativeMethods.APPBARDATA { cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>() };
        var state = (uint)NativeMethods.SHAppBarMessage(NativeMethods.ABM_GETSTATE, ref abd);
        var abd2 = new NativeMethods.APPBARDATA { cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>() };
        var ok = NativeMethods.SHAppBarMessage(NativeMethods.ABM_GETTASKBARPOS, ref abd2) != 0;
        var rgn = NativeMethods.CreateRectRgn(0, 0, 0, 0);
        var rgnType = NativeMethods.GetWindowRgn(hwnd, rgn);
        NativeMethods.GetRgnBox(rgn, out var box);
        NativeMethods.DeleteObject(rgn);
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        var cy = wr.top + (wr.bottom - wr.top) / 2;

        IntPtr Hit(int x, int y) => NativeMethods.WindowFromPoint(new NativeMethods.POINT { x = x, y = y });
        var leftOutside = Hit(wr.left - 40, cy);
        var rightOutside = Hit(wr.right + 40, cy);
        var belowGap = Hit((wr.left + wr.right) / 2, wr.bottom + g.H / 8);
        var inside = Hit((wr.left + wr.right) / 2, cy);
        NativeMethods.GetWindowThreadProcessId(inside, out var insidePid);
        var foregroundAfter = NativeMethods.GetForegroundWindow();
        NativeMethods.GetWindowThreadProcessId(foregroundAfter, out var fgPid);

        var screenW = g.MonRight - g.MonLeft;
        return new
        {
            os = Environment.OSVersion.Version.ToString(),
            monitor = new { g.MonLeft, g.MonTop, g.MonRight, g.MonBottom },
            workArea = new { g.WorkLeft, g.WorkTop, g.WorkRight, g.WorkBottom },
            dpi = g.Dpi, scale = g.Scale,
            windowRect = new { wr.left, wr.top, wr.right, wr.bottom, width = wr.right - wr.left, height = wr.bottom - wr.top },
            widthFractionOfMonitor = Math.Round((wr.right - wr.left) / (double)screenW, 3),
            centeredOffsetPx = ((wr.left + wr.right) / 2) - ((g.MonLeft + g.MonRight) / 2),
            gapToWorkAreaBottomPx = g.WorkBottom - wr.bottom,
            gapToWorkAreaBottomDip = Math.Round((g.WorkBottom - wr.bottom) / g.Scale, 1),
            region = new { rgnType, box.left, box.top, box.right, box.bottom },
            exStyleToolWindow = (ex & NativeMethods.WS_EX_TOOLWINDOW) != 0,
            exStyleNoActivate = (ex & NativeMethods.WS_EX_NOACTIVATE) != 0,
            isVisible = NativeMethods.IsWindowVisible(hwnd),
            taskbar = new { autoHideFlagSet = (state & 1) != 0, alwaysOnTopFlagSet = (state & 2) != 0, posOk = ok, edge = abd2.uEdge, rect = new { abd2.rc.left, abd2.rc.top, abd2.rc.right, abd2.rc.bottom } },
            hitTest = new
            {
                leftOutsideIsSelf = leftOutside == hwnd, rightOutsideIsSelf = rightOutside == hwnd,
                belowGapIsSelf = belowGap == hwnd, insideIsSelf = inside == hwnd || insidePid == Environment.ProcessId,
            },
            foregroundChanged = foregroundAfter != foregroundBefore,
            foregroundIsSelf = fgPid == Environment.ProcessId,
        };
    }
}

internal static class NativeMethods
{
    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    public const uint MONITOR_DEFAULTTOPRIMARY = 1, ABM_GETSTATE = 4, ABM_GETTASKBARPOS = 5;

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] public struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }

    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO mi);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr hMonitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hwnd, IntPtr rgn, bool redraw);
    [DllImport("user32.dll")] public static extern int GetWindowRgn(IntPtr hwnd, IntPtr rgn);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] public static extern int GetRgnBox(IntPtr rgn, out RECT box);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("shell32.dll")] public static extern UIntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
}
