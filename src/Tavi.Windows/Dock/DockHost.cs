using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tavi.Application.Ports;
using Tavi.Core.Geometry;
using Tavi.Core.Model;
using Tavi.Windows.Native;

namespace Tavi.Windows.Dock;

/// <summary>
/// Places the dock window (docs/04). One bounded, shaped HWND is moved over the taskbar monitor; there is no
/// full-width helper window, so clicks outside the capsule reach the windows below. The pure position comes from
/// <see cref="DockGeometry"/>; this class only reads the OS state it needs (monitor, DPI, taskbar auto-hide and edge,
/// full-screen state), applies the result and reacts to display, DPI, settings and Explorer-restart messages.
/// Tavi changes the taskbar only in the taskbar-hidden mode (docs/04 mode C), where it switches auto-hide and the bar's
/// visibility and keeps an edge guard in place while the bar is hidden. It restores both on detach and after a crash
/// (marker file). Other modes never touch the taskbar. It never registers
/// an AppBar (work-area reservation stays unproven and off), and hides the dock while a full-screen application or
/// presentation owns the screen.
/// </summary>
public sealed class DockHost : IDockHost
{
    private const int PollMilliseconds = 1500;
    private const int QunsBusy = 2, QunsRunningD3dFullScreen = 3, QunsPresentationMode = 4;
    private const nuint SubclassId = 0x54415649; // "TAVI"

    private readonly SynchronizationContext? _context;
    private readonly SubclassProc _subclass;
    private readonly WinEventProc _taskbarEvents;
    private readonly uint _taskbarCreatedMessage = NativeMethods.RegisterWindowMessageW("TaskbarCreated");
    private Timer? _timer;
    private nint _taskbarHook;
    private nint _tray;
    private nint _hwnd;
    private DockSettings _settings = new();
    private DockContent _content = new(1, 0);
    private bool _userVisible = true;
    // Taskbar-hidden mode: _taskbarShown is the user's toggle; _taskbarHiddenByTavi records that Tavi hid the bar, so
    // Detach restores only what it changed. _autoHideBefore is the user's auto-hide setting before Tavi changed it.
    private bool _taskbarShown;
    private bool _taskbarHiddenByTavi;
    private bool? _autoHideBefore;
    private readonly TaskbarEdgeGuard _edgeGuard = new();
    private readonly string? _stateFilePath;
    private bool _applying;
    private bool _nativeRounding;
    private int _regionWidth, _regionHeight, _regionRadius;
    private DockStatus _status;

    /// <param name="stateFilePath">Marker file for the auto-hide setting Tavi changed; null disables it (tests).</param>
    public DockHost(SynchronizationContext? context = null, string? stateFilePath = null)
    {
        _context = context ?? SynchronizationContext.Current;
        _stateFilePath = stateFilePath;
        _subclass = OnMessage;
        _taskbarEvents = OnTaskbarEvent;
        _status = new DockStatus(DockMode.Supplementary, DockMode.Supplementary, null, default, false, false, null, "Not attached.");
    }

    public DockStatus Status => _status;
    public event EventHandler? StatusChanged;

    public void Attach(nint hwnd)
    {
        if (_hwnd != 0) return;
        _hwnd = hwnd;
        // Tool window: no taskbar button, not in Alt+Tab. No-activate: clicking the dock never steals focus from the user's app.
        WindowShaping.MakeToolWindow(hwnd, noActivate: true);
        _nativeRounding = WindowShaping.EnableNativeRounding(hwnd);
        NativeMethods.SetWindowSubclass(hwnd, _subclass, SubclassId, 0);
        // The auto-hidden bar slides onto the monitor without changing the work area. Location changes of that window
        // are the signal to lift the dock; the slow poll remains for shells that raise no event.
        _tray = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (_tray != 0)
        {
            NativeMethods.GetWindowThreadProcessId(_tray, out var pid);
            _taskbarHook = NativeMethods.SetWinEventHook(NativeMethods.EventObjectLocationChange, NativeMethods.EventObjectLocationChange,
                0, _taskbarEvents, pid, 0, NativeMethods.WineventOutOfContext);
        }

        RecoverFromStateFile();
        _timer = new Timer(_ => Post(Apply), null, PollMilliseconds, PollMilliseconds);
        Apply();
    }

    public void Update(DockSettings settings, DockContent content)
    {
        // The toggle applies to one stay in the mode: leaving and re-entering it starts with the bar hidden again.
        if (settings.Mode != _settings.Mode) _taskbarShown = false;
        _settings = settings;
        _content = content;
        Apply();
    }

    public void SetVisible(bool visible)
    {
        _userVisible = visible;
        Apply();
    }

    public void ToggleTaskbar()
    {
        _taskbarShown = !_taskbarShown;
        Apply();
    }

    public void Detach()
    {
        // Leaving the taskbar hidden would strand the user without Start and the tray; Tavi restores only a bar it hid.
        RestoreTaskbar();
        _timer?.Dispose();
        _timer = null;
        if (_taskbarHook != 0)
        {
            NativeMethods.UnhookWinEvent(_taskbarHook);
            _taskbarHook = 0;
        }

        if (_hwnd == 0) return;
        NativeMethods.RemoveWindowSubclass(_hwnd, _subclass, SubclassId);
        _hwnd = 0;
    }

    public void Dispose() => Detach();

    private void Post(Action action)
    {
        if (_context is null) action();
        else _context.Post(_ => action(), null);
    }

    private nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == NativeMethods.WmDestroy)
        {
            Detach();
            return NativeMethods.DefSubclassProc(hwnd, message, wParam, lParam);
        }

        // The framework handles WM_DPICHANGED first (it resizes the window); the dock then re-applies its own layout.
        var result = NativeMethods.DefSubclassProc(hwnd, message, wParam, lParam);
        if (message == NativeMethods.WmDpiChanged || message == NativeMethods.WmDisplayChange
            || message == NativeMethods.WmSettingChange || message == _taskbarCreatedMessage)
        {
            Post(Apply);
        }

        return result;
    }

    private void Apply()
    {
        if (_hwnd == 0 || _applying) return;
        _applying = true;
        try
        {
            // The taskbar state is set before it is read, so the layout sees the state that is actually in effect.
            var hidden = ApplyTaskbarRegime();
            var taskbar = QueryTaskbar();
            var monitor = TaskbarMonitor(taskbar);
            if (monitor is null) return;
            taskbar = WithReveal(taskbar, monitor.Geometry.Monitor);

            var layout = DockGeometry.Compute(monitor.Geometry, taskbar, _settings, _content);
            var fullScreen = IsFullScreenOwnerActive();
            var visible = _userVisible && !fullScreen;
            // Full screen does not change the taskbar: a hidden bar stays hidden under a full-screen application.
            if (hidden) _edgeGuard.Show(monitor.Geometry.Monitor, (int)Math.Ceiling(2 * layout.Scale));
            var b = layout.Bounds;

            if (visible)
            {
                NativeMethods.SetWindowPos(_hwnd, NativeMethods.HwndTopmost, b.Left, b.Top, b.Width, b.Height, NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
                ApplyRegion(b.Width, b.Height, layout.CornerRadiusPx);
            }
            else
            {
                NativeMethods.ShowWindow(_hwnd, NativeMethods.SwHide);
            }

            var message = layout.FallbackReason is not null
                ? "Secondary mode needs the Windows taskbar to auto-hide; the dock stays in supplementary mode."
                : _settings.ReserveSpace ? "Reserving screen space is not available in this version; the dock overlays windows." : "";
            var status = new DockStatus(_settings.Mode, layout.EffectiveMode, layout.FallbackReason, b, visible, layout.Overflow, taskbar, fullScreen ? "Hidden while a full-screen application is active." : message);
            if (!status.Equals(_status))
            {
                _status = status;
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _applying = false;
        }
    }

    private void ApplyRegion(int width, int height, int radiusPx)
    {
        // Windows 11 DWM rounds the window cleanly in GPU composition; setting a 1-bit GDI region would replace that with jagged edges.
        if (_nativeRounding) return;
        if (width == _regionWidth && height == _regionHeight && radiusPx == _regionRadius) return;
        if (!WindowShaping.SetRoundedRegion(_hwnd, width, height, radiusPx)) return;
        (_regionWidth, _regionHeight, _regionRadius) = (width, height, radiusPx);
    }

    /// <summary>
    /// Hides or shows the primary and every secondary taskbar. Only windows whose state differs are touched, and showing
    /// does not activate, so the poll does not flicker or take focus from the user's application.
    /// Showing is limited to a bar Tavi hid: a bar hidden by the user or another tool stays as it is in every mode.
    /// </summary>
    private void SetTaskbarHidden(bool hidden)
    {
        if (!hidden && !_taskbarHiddenByTavi) return;
        SetTaskbarsHidden(hidden);
        _taskbarHiddenByTavi = hidden;
    }

    private static void SetTaskbarsHidden(bool hidden)
    {
        foreach (var tray in TaskbarWindows())
        {
            var visible = NativeMethods.IsWindowVisible(tray);
            if (hidden && visible) NativeMethods.ShowWindow(tray, NativeMethods.SwHide);
            else if (!hidden && !visible) NativeMethods.ShowWindow(tray, NativeMethods.SwShowNoActivate);
        }
    }

    /// <summary>
    /// Sets auto-hide and the bar's visibility for the current state and returns whether the bar is hidden now. Auto-hide is
    /// switched only while the mode is managed. If the marker cannot be written, nothing is changed and the bar stays as it is.
    /// </summary>
    private bool ApplyTaskbarRegime()
    {
        var managed = DockGeometry.TaskbarManaged(_settings.Mode, _userVisible) && CaptureAutoHide();
        var hidden = managed && DockGeometry.TaskbarHiddenWanted(_settings.Mode, _taskbarShown, _userVisible);
        // The guard must not outlive the hidden state: it would block the bottom rows while the bar is shown.
        if (!hidden) _edgeGuard.Hide();
        if (managed) SetAutoHide(!_taskbarShown);
        else RestoreAutoHide();
        SetTaskbarHidden(hidden);
        return hidden;
    }

    /// <summary>Remembers the user's auto-hide setting before Tavi changes it, and writes it to the marker file first.</summary>
    private bool CaptureAutoHide()
    {
        if (_autoHideBefore is not null) return true;
        var before = (ReadTaskbarState() & NativeMethods.AbsAutoHide) != 0;
        if (!WriteStateFile(before)) return false;
        _autoHideBefore = before;
        return true;
    }

    private void RestoreAutoHide()
    {
        if (_autoHideBefore is not { } before) return;
        SetAutoHide(before);
        _autoHideBefore = null;
        DeleteStateFile();
    }

    /// <summary>Detach: puts back the user's auto-hide setting and shows a bar that Tavi hid.</summary>
    private void RestoreTaskbar()
    {
        _edgeGuard.Dispose();
        RestoreAutoHide();
        if (_taskbarHiddenByTavi) SetTaskbarHidden(false);
    }

    /// <summary>
    /// ABM_SETSTATE replaces both flags, so the always-on-top flag is carried over. Writing auto-hide alone would switch
    /// off the user's always-on-top setting as well.
    /// </summary>
    private void SetAutoHide(bool autoHide)
    {
        var current = ReadTaskbarState();
        var wanted = (current & ~NativeMethods.AbsAutoHide) | (autoHide ? NativeMethods.AbsAutoHide : 0);
        if (wanted == current) return;
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Hwnd = _hwnd, Param = (nint)wanted };
        NativeMethods.SHAppBarMessage(NativeMethods.AbmSetState, ref data);
    }

    private static uint ReadTaskbarState()
    {
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>() };
        return (uint)NativeMethods.SHAppBarMessage(NativeMethods.AbmGetState, ref data);
    }

    // The marker exists only while Tavi has changed the user's auto-hide setting. A crash leaves it behind, and the next
    // start puts the setting back and shows the bar.
    private bool WriteStateFile(bool autoHideBefore)
    {
        if (_stateFilePath is null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_stateFilePath)!);
            File.WriteAllText(_stateFilePath, new JsonObject { ["autoHideBefore"] = autoHideBefore }.ToJsonString());
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void DeleteStateFile()
    {
        if (_stateFilePath is null) return;
        try
        {
            File.Delete(_stateFilePath);
        }
        catch (IOException)
        {
            // A leftover marker only repeats the restore on the next start with the value written here.
        }
    }

    private void RecoverFromStateFile()
    {
        if (_stateFilePath is null || !File.Exists(_stateFilePath)) return;
        try
        {
            var before = JsonNode.Parse(File.ReadAllText(_stateFilePath))?["autoHideBefore"]?.GetValue<bool>();
            if (before is { } value) SetAutoHide(value);
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException)
        {
            // An unreadable marker still means Tavi was in control: the bars are shown below.
        }

        SetTaskbarsHidden(false);
        DeleteStateFile();
    }

    /// <summary>Looked up on every call: Explorer recreates these windows when it restarts.</summary>
    private static IEnumerable<nint> TaskbarWindows()
    {
        var primary = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (primary != 0) yield return primary;
        nint previous = 0;
        while ((previous = NativeMethods.FindWindowExW(0, previous, "Shell_SecondaryTrayWnd", null)) != 0) yield return previous;
    }

    private void OnTaskbarEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == 0 || hwnd != _tray || idObject != 0) return;
        Post(Apply);
    }

    /// <summary>On-screen thickness of the auto-hidden primary taskbar. A hidden bar hangs below the monitor and contributes only its sliver.</summary>
    private static TaskbarInfo WithReveal(TaskbarInfo taskbar, RectPx monitor)
    {
        if (!taskbar.AutoHide || taskbar.Edge == TaskbarEdge.Unknown) return taskbar;
        var hwnd = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (hwnd == 0 || !NativeMethods.GetWindowRect(hwnd, out var rect)) return taskbar;
        return taskbar with { RevealedInsetPx = DockGeometry.OverlapThickness(taskbar.Edge, Monitors.ToRect(rect), monitor) };
    }

    /// <summary>Taskbar state from the documented AppBar messages. Read only.</summary>
    internal static TaskbarInfo QueryTaskbar()
    {
        var autoHide = (ReadTaskbarState() & NativeMethods.AbsAutoHide) != 0;
        var visible = NativeMethods.IsWindowVisible(NativeMethods.FindWindowW("Shell_TrayWnd", null));
        var pos = new AppBarData { Size = Marshal.SizeOf<AppBarData>() };
        if (NativeMethods.SHAppBarMessage(NativeMethods.AbmGetTaskbarPos, ref pos) == 0) return new TaskbarInfo(autoHide, TaskbarEdge.Unknown, default, 0, visible);
        var edge = pos.Edge switch { 0 => TaskbarEdge.Left, 1 => TaskbarEdge.Top, 2 => TaskbarEdge.Right, 3 => TaskbarEdge.Bottom, _ => TaskbarEdge.Unknown };
        return new TaskbarInfo(autoHide, edge, Monitors.ToRect(pos.Rect), 0, visible);
    }

    /// <summary>The monitor that hosts the taskbar; the primary monitor when the bar cannot be located.</summary>
    private static MonitorInfoPx? TaskbarMonitor(TaskbarInfo taskbar)
    {
        if (taskbar.Bounds.Width > 0)
        {
            var rect = new NativeRect { Left = taskbar.Bounds.Left, Top = taskbar.Bounds.Top, Right = taskbar.Bounds.Right, Bottom = taskbar.Bounds.Bottom };
            var handle = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MonitorDefaultToPrimary);
            if (handle != 0 && Monitors.TryDescribe(handle, out var info)) return info;
        }

        return Monitors.Enumerate().FirstOrDefault(m => m.IsPrimary);
    }

    private static bool IsFullScreenOwnerActive() =>
        NativeMethods.SHQueryUserNotificationState(out var state) == 0 && state is QunsBusy or QunsRunningD3dFullScreen or QunsPresentationMode;
}
