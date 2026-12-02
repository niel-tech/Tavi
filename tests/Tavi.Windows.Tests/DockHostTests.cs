using System.Runtime.InteropServices;
using Tavi.Core.Geometry;
using Tavi.Core.Model;
using Tavi.Windows.Dock;
using Tavi.Windows.Native;

namespace Tavi.Windows.Tests;

internal sealed class StaContext(StaMessageThread thread) : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => thread.Post(() => d(state));
}

internal static class TestWindow
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(int exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);

    public static nint Create() => CreateWindowExW(0, "Static", "tavi-dock-test", 0x80000000 /* WS_POPUP */, 0, 0, 10, 10, 0, 0, 0, 0);
    public static void Destroy(nint hwnd) => DestroyWindow(hwnd);
}

/// <summary>Runs the real DockHost against a real window on a pumping thread, as the WinUI window would be.</summary>
public sealed class DockHostTests : IDisposable
{
    private readonly StaMessageThread _sta = new("test-ui");
    private readonly DockHost _host;
    private nint _hwnd;

    public DockHostTests() => _host = new DockHost(new StaContext(_sta));

    private void Attach(DockSettings? settings = null, DockContent? content = null)
    {
        _sta.InvokeAsync(() =>
        {
            _hwnd = TestWindow.Create();
            Assert.NotEqual(0, _hwnd);
            _host.Attach(_hwnd);
            _host.Update(settings ?? new DockSettings(), content ?? new DockContent(6, 1));
            return 0;
        }).GetAwaiter().GetResult();
    }

    private T OnUi<T>(Func<T> f) => _sta.InvokeAsync(f).GetAwaiter().GetResult();

    [Fact]
    public void Dock_is_bounded_centered_above_the_work_area_and_shaped()
    {
        var settings = new DockSettings { IconSizeDip = 36, BottomGapDip = 10 };
        Attach(settings);

        var status = _host.Status;
        var monitor = OnUi(() => Monitors.Enumerate().First(m => m.IsPrimary));
        var geo = monitor.Geometry;
        NativeMethods.GetWindowRect(_hwnd, out var rect);
        var ex = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GwlExStyle);

        Assert.True(status.Visible);
        Assert.Equal(status.Bounds, new RectPx(rect.Left, rect.Top, rect.Right, rect.Bottom));
        Assert.True(OnUi(() => NativeMethods.IsWindowVisible(_hwnd)));
        Assert.InRange(rect.Left, geo.WorkArea.Left, geo.WorkArea.Right);
        Assert.InRange(rect.Right, geo.WorkArea.Left, geo.WorkArea.Right);
        Assert.True(rect.Right - rect.Left < geo.Monitor.Width / 2, "the dock must be a small capsule, not a full-width bar");
        var scale = geo.Dpi / 96.0;
        // Supplementary mode: bottom edge sits the configured gap above the work area (monitor edge only in the auto-hide modes).
        var bottomEdge = status.EffectiveMode == DockMode.TaskbarHidden ? geo.Monitor.Bottom : geo.WorkArea.Bottom;
        if (status.Taskbar is { AutoHide: true, Visible: true, Edge: TaskbarEdge.Bottom } bar)
            bottomEdge = Math.Min(bottomEdge, geo.Monitor.Bottom - bar.RevealedInsetPx);
        Assert.Equal((int)Math.Ceiling(10 * scale), bottomEdge - rect.Bottom);
        Assert.InRange(Math.Abs(((rect.Left + rect.Right) / 2) - ((geo.Monitor.Left + geo.Monitor.Right) / 2)), 0, 2);
        Assert.True((ex & (nint)NativeMethods.WsExToolWindow) != 0);
        Assert.True((ex & (nint)NativeMethods.WsExNoActivate) != 0);

        // On Windows 11 the dock uses hardware-antialiased DWM rounded corners; older builds fall back to a GDI region.
        var dwmRounded = NativeMethods_DwmGetCorner(_hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, out var pref, sizeof(int)) == 0 && pref == 2;
        if (!dwmRounded)
        {
            var region = NativeMethods.CreateRoundRectRgn(0, 0, 1, 1, 1, 1);
            try
            {
                Assert.NotEqual(0, NativeMethods_GetWindowRgn(_hwnd, region));
            }
            finally
            {
                NativeMethods.DeleteObject(region);
            }
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowRgn")] private static extern int NativeMethods_GetWindowRgn(nint hwnd, nint region);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int NativeMethods_DwmGetCorner(nint hwnd, int attr, out int value, int size);

    [Fact]
    public void Too_many_items_overflow_instead_of_growing_beyond_the_monitor()
    {
        Attach(content: new DockContent(400, 3));

        var status = _host.Status;
        var geo = OnUi(() => Monitors.Enumerate().First(m => m.IsPrimary)).Geometry;

        Assert.True(status.Overflow);
        Assert.True(status.Bounds.Width <= geo.WorkArea.Width);
    }

    [Fact]
    public void Taskbar_hidden_mode_is_applied_only_when_the_dock_reports_its_capability()
    {
        Attach(new DockSettings { Mode = DockMode.TaskbarHidden });

        var status = _host.Status;

        Assert.Equal(DockMode.TaskbarHidden, status.RequestedMode);
        if (_host.Capabilities.TaskbarHidden.IsUsable)
        {
            Assert.Equal(DockMode.TaskbarHidden, status.EffectiveMode);
            Assert.Null(status.FallbackReason);
        }
        else
        {
            Assert.Equal(DockMode.Supplementary, status.EffectiveMode);
            Assert.Equal(_host.Capabilities.TaskbarHidden.Reason, status.FallbackReason);
        }
    }

    [Fact]
    public void User_hide_hides_the_window_and_show_restores_it_without_activation()
    {
        Attach();
        var foreground = NativeForeground();

        OnUi(() => { _host.SetVisible(false); return 0; });
        var hidden = OnUi(() => NativeMethods.IsWindowVisible(_hwnd));
        OnUi(() => { _host.SetVisible(true); return 0; });
        var shown = OnUi(() => NativeMethods.IsWindowVisible(_hwnd));

        Assert.False(hidden);
        Assert.True(shown);
        Assert.Equal(foreground, NativeForeground());
    }

    [Fact]
    public void Destroying_the_window_detaches_the_host_cleanly()
    {
        Attach();

        OnUi(() => { TestWindow.Destroy(_hwnd); return 0; });

        // Re-applying after destruction must not throw or touch a dead handle.
        OnUi(() => { _host.Update(new DockSettings(), new DockContent(3, 0)); return 0; });
    }

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] private static extern nint NativeForeground();

    public void Dispose()
    {
        _host.Dispose();
        if (_hwnd != 0) OnUi(() => { TestWindow.Destroy(_hwnd); return 0; });
        _sta.Dispose();
    }
}
