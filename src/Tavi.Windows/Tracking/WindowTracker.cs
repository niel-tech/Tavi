using System.Security.Principal;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Tavi.Core;
using Tavi.Core.Geometry;
using Tavi.Core.Model;
using Tavi.Windows.Native;

namespace Tavi.Windows.Tracking;

/// <summary>
/// Tracks eligible top-level windows (docs/05): visible, unowned, not cloaked, not tool windows, not Tavi's own. Updates
/// are driven by WinEvent hooks on a pumping STA thread and coalesced; a slow safety refresh covers changes that raise
/// no event (for example a window moved to another desktop). Identity is PID plus start time; a window is attributed to
/// a launched process only through that identity or a verified parent chain, never through its title.
/// </summary>
public sealed class WindowTracker : IWindowTracker
{
    private const int CoalesceMilliseconds = 150;
    private const int SafetyRefreshMilliseconds = 2000;
    private static readonly string[] IgnoredClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow"];

    private readonly IVirtualDesktopService _desktops;
    private readonly StaMessageThread _sta;
    private readonly SecurityIdentifier? _currentUser = WindowsIdentity.GetCurrent().User;
    private readonly Dictionary<int, ProcessFacts> _processCache = [];
    private readonly object _refreshLock = new();
    private readonly List<TaskCompletionSource> _refreshWaiters = [];
    private readonly WinEventProc _hookProc;
    private readonly List<nint> _hooks = [];
    private IReadOnlyList<TrackedWindow> _windows = [];
    private long _lastRefreshTicks;
    private volatile bool _dirty = true;
    private bool _started;
    private bool _disposed;

    public WindowTracker(IVirtualDesktopService desktops)
    {
        _desktops = desktops;
        _hookProc = OnWinEvent;
        _sta = new StaMessageThread("Tavi.WindowTracker", RefreshIfDue, 100);
    }

    public IReadOnlyList<TrackedWindow> Windows => Volatile.Read(ref _windows);
    public event EventHandler? Changed;

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _sta.Post(() =>
        {
            // Out-of-context hooks deliver on this thread's message pump; the own process is skipped by the OS.
            foreach (var (min, max) in new[]
                     {
                         (NativeMethods.EventSystemForeground, NativeMethods.EventSystemForeground),
                         (NativeMethods.EventSystemMinimizeStart, NativeMethods.EventSystemMinimizeEnd),
                         (NativeMethods.EventObjectDestroy, NativeMethods.EventObjectHide),
                         (NativeMethods.EventObjectNameChange, NativeMethods.EventObjectNameChange),
                         (NativeMethods.EventObjectCloaked, NativeMethods.EventObjectUncloaked),
                     })
            {
                var hook = NativeMethods.SetWinEventHook(min, max, 0, _hookProc, 0, 0, NativeMethods.WineventOutOfContext);
                if (hook != 0) _hooks.Add(hook);
            }

            _dirty = true;
        });
    }

    private void OnWinEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // Only whole windows matter (OBJID_WINDOW = 0, CHILDID_SELF = 0); everything else is control-level noise.
        if (idObject != 0 || idChild != 0 || hwnd == 0) return;
        _dirty = true;
        _sta.Wake();
    }

    private void RefreshIfDue()
    {
        var now = Environment.TickCount64;
        var due = _dirty ? CoalesceMilliseconds : SafetyRefreshMilliseconds;
        if (now - _lastRefreshTicks < due && !HasWaiters()) return;
        RefreshNow();
    }

    private bool HasWaiters()
    {
        lock (_refreshLock) return _refreshWaiters.Count > 0;
    }

    public Task<IReadOnlyList<TrackedWindow>> RefreshAsync(CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_refreshLock) _refreshWaiters.Add(tcs);
        _dirty = true;
        _sta.Wake();
        return AwaitAsync(tcs, cancellationToken);
    }

    private async Task<IReadOnlyList<TrackedWindow>> AwaitAsync(TaskCompletionSource tcs, CancellationToken ct)
    {
        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        return Windows;
    }

    private void RefreshNow()
    {
        _dirty = false;
        _lastRefreshTicks = Environment.TickCount64;
        var found = new List<TrackedWindow>();
        var explorerHwnds = new HashSet<nint>();
        var seenPids = new HashSet<int>();
        var ownPid = Environment.ProcessId;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!IsEligible(hwnd, out var className)) return true;
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pidRaw);
            var pid = (int)pidRaw;
            if (pid == ownPid) return true;
            seenPids.Add(pid);
            var facts = GetFacts(pid);
            if (facts is null) return true;
            var title = ReadTitle(hwnd);
            if (string.Equals(className, "CabinetWClass", StringComparison.Ordinal)) explorerHwnds.Add(hwnd);
            found.Add(new TrackedWindow(hwnd, pid, facts.StartTicks, facts.ImagePath, title, null, NativeMethods.IsIconic(hwnd), facts.SameUser, facts.Elevated));
            return true;
        }, 0);

        foreach (var stale in _processCache.Keys.Where(k => !seenPids.Contains(k)).ToList()) _processCache.Remove(stale);

        var folders = explorerHwnds.Count > 0 ? ExplorerLocationReader.ReadOpenFolders() : null;

        // Desktop ids come from the documented IVirtualDesktopManager through the desktop adapter. A window with an unknown
        // desktop stays null and is therefore never shown as "on this desktop" while the desktop service is active.
        var withDesktops = new List<TrackedWindow>(found.Count);
        foreach (var w in found)
        {
            Guid? desktop = null;
            try
            {
                var r = _desktops.GetWindowDesktopAsync(w.Hwnd, CancellationToken.None).GetAwaiter().GetResult();
                if (r.Success) desktop = r.Value;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // The desktop service is gone (shutdown); keep desktop unknown.
            }

            string? folderPath = null;
            if (folders is not null && explorerHwnds.Contains(w.Hwnd)) folders.TryGetValue(w.Hwnd, out folderPath);
            withDesktops.Add(w with { DesktopId = desktop, FolderPath = folderPath });
        }

        var changed = !SameWindows(Windows, withDesktops);
        Volatile.Write(ref _windows, withDesktops);

        List<TaskCompletionSource> waiters;
        lock (_refreshLock)
        {
            waiters = [.. _refreshWaiters];
            _refreshWaiters.Clear();
        }

        foreach (var w in waiters) w.TrySetResult();
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool SameWindows(IReadOnlyList<TrackedWindow> a, IReadOnlyList<TrackedWindow> b) => a.SequenceEqual(b);

    private static bool IsEligible(nint hwnd, out string className)
    {
        className = "";
        if (!NativeMethods.IsWindowVisible(hwnd)) return false;
        if (NativeMethods.GetWindow(hwnd, 4 /* GW_OWNER */) != 0) return false;
        var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        if ((style & NativeMethods.WsExToolWindow) != 0 && (style & NativeMethods.WsExAppWindow) == 0) return false;
        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        if (NativeMethods.GetWindowTextLengthW(hwnd) == 0) return false;
        var cls = new char[64];
        var n = NativeMethods.GetClassNameW(hwnd, cls, cls.Length);
        className = new string(cls, 0, Math.Max(n, 0));
        return !IgnoredClasses.Contains(className, StringComparer.Ordinal);
    }

    private static string ReadTitle(nint hwnd)
    {
        var length = NativeMethods.GetWindowTextLengthW(hwnd);
        if (length <= 0) return "";
        var buffer = new char[Math.Min(length + 1, 512)];
        var read = NativeMethods.GetWindowTextW(hwnd, buffer, buffer.Length);
        return new string(buffer, 0, Math.Max(read, 0));
    }

    private sealed record ProcessFacts(long StartTicks, string? ImagePath, bool SameUser, bool Elevated);

    private ProcessFacts? GetFacts(int pid)
    {
        if (_processCache.TryGetValue(pid, out var cached)) return cached;
        using var handle = ProcessHandle.OpenLimited(pid);
        if (handle is null) return null;
        var start = ProcessIdentity.GetStartTicks(handle);
        if (start is null) return null;
        var (sameUser, elevated) = ProcessIdentity.GetTokenFacts(handle, _currentUser);
        var facts = new ProcessFacts(start.Value, ProcessIdentity.GetImagePath(handle), sameUser, elevated);
        _processCache[pid] = facts;
        return facts;
    }

    // ---- matching ---------------------------------------------------------------------------------------------------

    public async Task<TrackedWindow?> WaitForWindowAsync(int processId, long processStartTicks, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutSource = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        try
        {
            while (true)
            {
                var windows = await RefreshAsync(linked.Token).ConfigureAwait(false);
                var match = windows.FirstOrDefault(w => BelongsTo(w, processId, processStartTicks));
                if (match is not null) return match;
                await Task.Delay(120, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Same process instance, or a descendant whose parent chain reaches it with consistent creation times.</summary>
    private static bool BelongsTo(TrackedWindow window, int processId, long processStartTicks)
    {
        if (window.ProcessId == processId) return window.ProcessStartTicks == processStartTicks;
        if (window.ProcessStartTicks < processStartTicks) return false;

        var currentPid = window.ProcessId;
        var currentStart = window.ProcessStartTicks;
        for (var depth = 0; depth < 4; depth++)
        {
            using var handle = ProcessHandle.OpenLimited(currentPid);
            if (handle is null) return false;
            if (ProcessIdentity.GetParentId(handle) is not { } parent || parent <= 0) return false;
            var parentStart = ProcessIdentity.GetStartTicks(parent);
            // A parent that started after its child is a reused PID, not a real ancestor.
            if (parentStart is null || parentStart > currentStart) return false;
            if (parent == processId) return parentStart == processStartTicks;
            currentPid = parent;
            currentStart = parentStart.Value;
        }

        return false;
    }

    public TrackedWindow? FindReusable(Pin pin, LaunchMode mode, Guid? desktopId) =>
        Windows.FirstOrDefault(w => RunningMatcher.MatchesContext(w, mode) && RunningMatcher.Matches(pin, w) && (desktopId is null || w.DesktopId == desktopId));

    // ---- actions ----------------------------------------------------------------------------------------------------

    public Task<Result> ActivateAsync(nint hwnd, CancellationToken cancellationToken)
    {
        if (!NativeMethods.IsWindow(hwnd)) return Task.FromResult(Result.Fail("gone", "The window no longer exists."));
        if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SwRestore);
        // Windows allows this because the process received the last input event (the click on the dock). No input is
        // synthesized to force the foreground; if Windows declines, the window is restored but not raised.
        return Task.FromResult(NativeMethods.SetForegroundWindow(hwnd)
            ? Result.Ok
            : Result.Fail("foregroundDenied", "Windows did not allow bringing the window to the front."));
    }

    public Task<Result> MinimizeAsync(nint hwnd, CancellationToken cancellationToken) =>
        Task.FromResult(NativeMethods.IsWindow(hwnd)
            ? MinimizeCore(hwnd)
            : Result.Fail("gone", "The window no longer exists."));

    public Task<Result> ToggleWindowAsync(nint hwnd, CancellationToken cancellationToken)
    {
        if (!NativeMethods.IsWindow(hwnd)) return Task.FromResult(Result.Fail("gone", "The window no longer exists."));
        // The dock never activates (WS_EX_NOACTIVATE), so GetForegroundWindow still reports the user's active app.
        if (!NativeMethods.IsIconic(hwnd) && NativeMethods.GetForegroundWindow() == hwnd)
            return Task.FromResult(MinimizeCore(hwnd));
        return ActivateAsync(hwnd, cancellationToken);
    }

    public Result ShowSystemMenu(nint hwnd, nint ownerHwnd) => SystemMenu.Show(hwnd, ownerHwnd);

    public Task<Result> CloseWindowAsync(nint hwnd, CancellationToken cancellationToken)
    {
        if (!NativeMethods.IsWindow(hwnd)) return Task.FromResult(Result.Fail("gone", "The window no longer exists."));
        // Graceful close only: apps with unsaved work keep their own confirmation dialog, and UIPI refuses higher-integrity targets cleanly.
        if (NativeMethods.PostMessageW(hwnd, NativeMethods.WmClose, 0, 0))
            return Task.FromResult(Result.Ok);
        var err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        return Task.FromResult(err == 5
            ? Result.Fail("closeDenied", "Windows did not allow closing the window.", err)
            : Result.Fail("closeFailed", "The window could not be closed.", err));
    }

    private static Result MinimizeCore(nint hwnd)
    {
        NativeMethods.ShowWindow(hwnd, NativeMethods.SwShowMinimized);
        return Result.Ok;
    }

    public WindowPlacement? CapturePlacement(nint hwnd)
    {
        var wp = new WindowPlacementNative { Length = System.Runtime.InteropServices.Marshal.SizeOf<WindowPlacementNative>() };
        if (!NativeMethods.IsWindow(hwnd) || !NativeMethods.GetWindowPlacement(hwnd, ref wp)) return null;
        var monitors = Monitors.Enumerate();
        if (monitors.Count == 0) return null;

        // rcNormalPosition is in workspace coordinates (relative to the primary work area); convert to screen pixels.
        var offset = Monitors.WorkspaceOffset(monitors);
        var n = wp.NormalPosition;
        var screen = new RectPx(n.Left + offset.X, n.Top + offset.Y, n.Right + offset.X, n.Bottom + offset.Y);
        var maximized = wp.ShowCmd == NativeMethods.ShowCmdMaximized || (wp.Flags & NativeMethods.WpfRestoreToMaximized) != 0;
        return PlacementMath.Capture(screen, maximized ? WindowShowState.Maximized : WindowShowState.Normal, PlacementMath.MonitorFor(screen, monitors));
    }

    public Result RestorePlacement(nint hwnd, WindowPlacement placement)
    {
        if (!NativeMethods.IsWindow(hwnd)) return Result.Fail("gone", "The window no longer exists.");
        var monitors = Monitors.Enumerate();
        if (PlacementMath.Resolve(placement, monitors) is not { } resolved) return Result.Fail("noMonitor", "No monitor is available.");

        var offset = Monitors.WorkspaceOffset(monitors);
        var wp = new WindowPlacementNative
        {
            Length = System.Runtime.InteropServices.Marshal.SizeOf<WindowPlacementNative>(),
            ShowCmd = placement.State == WindowShowState.Maximized ? NativeMethods.SwShowMaximized : NativeMethods.SwShowNormal,
            NormalPosition = new NativeRect
            {
                Left = resolved.Rect.Left - offset.X, Top = resolved.Rect.Top - offset.Y,
                Right = resolved.Rect.Right - offset.X, Bottom = resolved.Rect.Bottom - offset.Y,
            },
            MinPosition = new NativePoint { X = -1, Y = -1 },
            MaxPosition = new NativePoint { X = -1, Y = -1 },
        };
        return NativeMethods.SetWindowPlacement(hwnd, ref wp)
            ? Result.Ok
            : Result.Fail("accessDenied", "Windows refused to move the window (it may be elevated or belong to another user).", NativeMethods.Win32Error);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sta.Post(() =>
        {
            foreach (var hook in _hooks) NativeMethods.UnhookWinEvent(hook);
            _hooks.Clear();
        });
        _sta.Dispose();
        lock (_refreshLock)
        {
            foreach (var w in _refreshWaiters) w.TrySetCanceled();
            _refreshWaiters.Clear();
        }
    }
}
