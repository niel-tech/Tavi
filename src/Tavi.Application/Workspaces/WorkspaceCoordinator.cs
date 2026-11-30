using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tavi.Application.Ports;
using Tavi.Core;
using Tavi.Core.Model;
using Tavi.Core.Tree;

namespace Tavi.Application.Workspaces;

/// <summary>
/// Orchestrates configuration, native desktops, launching and window tracking.
/// Invariants: (1) state is replaced as a whole and published after the fact; (2) operations that change config or
/// desktops are serialized by <see cref="_transitions"/>, which is an async gate and is never held across a UI
/// callback; (3) desktop invalidations are coalesced into one re-read; (4) nothing here removes a desktop or closes a
/// window unless the caller passed an explicit confirmation; (5) the desktop the user is looking at is never changed
/// implicitly, only by SwitchToWorkspace/StartWorkspace which the user triggered.
/// </summary>
public sealed class WorkspaceCoordinator : IWorkspaceCoordinator
{
    private static readonly TimeSpan RefreshDebounce = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan SwitchSettleTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SwitchPollInterval = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan DefaultWindowTimeout = TimeSpan.FromSeconds(15);

    private readonly IConfigurationStore _store;
    private readonly IVirtualDesktopService _desktops;
    private readonly ILaunchService _launcher;
    private readonly IWindowTracker _windows;
    private readonly TimeProvider _time;
    private readonly ILogger _log;

    private readonly SemaphoreSlim _transitions = new(1, 1);
    private readonly object _stateLock = new();
    private readonly HashSet<Guid> _autoStartedWorkspaces = [];
    private AppState _state = new();
    private StartupRun? _startup;
    private int _refreshDirty;
    private int _refreshRunning;
    private TaskCompletionSource _refreshIdle = CompletedSignal();
    private bool _disposed;

    public WorkspaceCoordinator(
        IConfigurationStore store,
        IVirtualDesktopService desktops,
        ILaunchService launcher,
        IWindowTracker windows,
        TimeProvider? timeProvider = null,
        ILogger<WorkspaceCoordinator>? logger = null)
    {
        _store = store;
        _desktops = desktops;
        _launcher = launcher;
        _windows = windows;
        _time = timeProvider ?? TimeProvider.System;
        _log = logger ?? NullLogger<WorkspaceCoordinator>.Instance;
        _desktops.Invalidated += OnDesktopsInvalidated;
    }

    public AppState State
    {
        get
        {
            lock (_stateLock) return _state;
        }
    }

    public event EventHandler<AppState>? StateChanged;

    // ---- lifecycle ----------------------------------------------------------------------------------------------------

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        var loaded = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        Publish(s => s with
        {
            Config = loaded.Config,
            ConfigStatus = loaded.Status,
            ConfigMessage = loaded.Message,
            BackupAvailable = loaded.BackupAvailable,
            Capabilities = _desktops.Capabilities,
        });
        await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
        _windows.Start();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _desktops.Invalidated -= OnDesktopsInvalidated;
        CancelStartup();
        _transitions.Dispose();
    }

    // ---- desktop observation ------------------------------------------------------------------------------------------

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        RequestRefresh();
        await _refreshIdle.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void OnDesktopsInvalidated(object? sender, EventArgs e) => RequestRefresh();

    /// <summary>Any number of invalidations while a refresh runs lead to exactly one further refresh.</summary>
    private void RequestRefresh()
    {
        if (_disposed) return;
        Interlocked.Exchange(ref _refreshDirty, 1);
        if (Interlocked.CompareExchange(ref _refreshRunning, 1, 0) != 0) return;
        _refreshIdle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(RefreshLoopAsync);
    }

    private async Task RefreshLoopAsync()
    {
        var idle = _refreshIdle;
        try
        {
            while (true)
            {
                await Task.Delay(RefreshDebounce, _time, CancellationToken.None).ConfigureAwait(false);
                Interlocked.Exchange(ref _refreshDirty, 0);
                try
                {
                    await RefreshCoreAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _log.LogWarning(ex, "Desktop refresh failed");
                }

                if (Volatile.Read(ref _refreshDirty) == 0)
                {
                    Volatile.Write(ref _refreshRunning, 0);
                    // An invalidation can slip in between the check above and the reset; pick it up here.
                    if (Volatile.Read(ref _refreshDirty) == 1 && Interlocked.CompareExchange(ref _refreshRunning, 1, 0) == 0) continue;
                    break;
                }
            }
        }
        finally
        {
            idle.TrySetResult();
        }
    }

    private async Task RefreshCoreAsync(CancellationToken ct)
    {
        var snapshot = await _desktops.GetSnapshotAsync(ct).ConfigureAwait(false);
        var previous = State;

        if (!snapshot.Success)
        {
            Publish(s => s with
            {
                Desktops = null,
                ActiveWorkspaceId = null,
                OrphanedWorkspaceIds = [],
                Capabilities = _desktops.Capabilities,
                Notice = snapshot.Error!.Message,
            });
            return;
        }

        var snap = snapshot.Value!;
        var existing = snap.Desktops.Select(d => d.Id).ToHashSet();
        var next = Publish(s =>
        {
            // Unchanged observation: keep the same instance so UI subscribers are not woken for nothing.
            if (s.Desktops is { } old && SameSnapshot(old, snap) && s.Notice is null && ReferenceEquals(s.Capabilities, _desktops.Capabilities)) return s;
            var workspaces = s.Config.Workspaces;
            return s with
            {
                Desktops = snap,
                Capabilities = _desktops.Capabilities,
                ActiveWorkspaceId = workspaces.FirstOrDefault(w => w.NativeDesktopId == snap.CurrentId)?.Id,
                OrphanedWorkspaceIds = workspaces.Where(w => w.NativeDesktopId is { } id && !existing.Contains(id)).Select(w => w.Id).ToList(),
                Notice = null,
            };
        });

        if (previous.CurrentDesktopId != snap.CurrentId) OnDesktopChanged(next);
    }

    private void OnDesktopChanged(AppState state)
    {
        // A running startup belongs to one desktop; a different current desktop (user switched) ends it instead of
        // launching entries onto the wrong desktop.
        if (_startup is { } run && state.CurrentDesktopId is { } now && run.DesktopId is { } expected && now != expected)
            run.Cancel("Startup was cancelled because the active desktop changed.");

        if (state.ActiveWorkspace is { AutoStartOnFirstActivation: true } ws && _autoStartedWorkspaces.Add(ws.Id) && _startup is null)
        {
            // Opt-in, once per app session, only entries marked AutoStart (the coordinator never runs elevated/other-user
            // entries without their own consent prompt, which the launch service shows).
            _ = Task.Run(() => StartWorkspaceAsync(ws.Id, null, CancellationToken.None));
        }
    }

    // ---- configuration ------------------------------------------------------------------------------------------------

    public async Task<Result> UpdateConfigAsync(Func<TaviConfig, Result<TaviConfig>> edit, CancellationToken cancellationToken)
    {
        await _transitions.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await UpdateConfigLockedAsync(edit, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _transitions.Release();
        }
    }

    private async Task<Result> UpdateConfigLockedAsync(Func<TaviConfig, Result<TaviConfig>> edit, CancellationToken ct)
    {
        var current = State;
        if (!current.CanSave) return Result.Fail("notWritable", current.ConfigMessage ?? "The configuration cannot be saved right now.");
        var edited = edit(current.Config);
        if (!edited.Success) return edited.AsResult();
        var saved = await _store.SaveAsync(edited.Value!, ct).ConfigureAwait(false);
        if (!saved.Success) return saved;

        Publish(s =>
        {
            var snap = s.Desktops;
            var workspaces = edited.Value!.Workspaces;
            return s with
            {
                Config = edited.Value!,
                ActiveWorkspaceId = snap is null ? null : workspaces.FirstOrDefault(w => w.NativeDesktopId == snap.CurrentId)?.Id,
                OrphanedWorkspaceIds = snap is null ? [] : workspaces.Where(w => w.NativeDesktopId is { } id && snap.Desktops.All(d => d.Id != id)).Select(w => w.Id).ToList(),
            };
        });
        return Result.Ok;
    }

    public async Task<Result> RecoverConfigFromBackupAsync(CancellationToken cancellationToken)
    {
        var recovered = await _store.RecoverFromBackupAsync(cancellationToken).ConfigureAwait(false);
        if (!recovered.Success) return recovered.AsResult();
        Publish(s => s with { Config = recovered.Value!, ConfigStatus = ConfigLoadStatus.Loaded, ConfigMessage = null });
        await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
        return Result.Ok;
    }

    public async Task<Result> StartEmptyConfigAsync(CancellationToken cancellationToken)
    {
        var empty = await _store.StartEmptyKeepingCorruptFileAsync(cancellationToken).ConfigureAwait(false);
        if (!empty.Success) return empty.AsResult();
        Publish(s => s with { Config = empty.Value!, ConfigStatus = ConfigLoadStatus.CreatedDefault, ConfigMessage = null });
        await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
        return Result.Ok;
    }

    // ---- workspaces and desktops --------------------------------------------------------------------------------------

    public async Task<Result<Guid>> CreateWorkspaceAsync(string name, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var result = await UpdateConfigAsync(c => Result<TaviConfig>.Ok(c with
        {
            Workspaces = [.. c.Workspaces, new Workspace { Id = id, Name = name.Trim() }],
        }), cancellationToken).ConfigureAwait(false);
        return result.Success ? Result<Guid>.Ok(id) : Result<Guid>.Fail(result.Error!);
    }

    public async Task<Result> BindWorkspaceAsync(Guid workspaceId, Guid desktopId, CancellationToken cancellationToken)
    {
        // Re-read first: a GUID from a stale picker must not be bound (the desktop may have been closed in Task View).
        await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
        if (State.Desktops is not { } snap) return Result.Fail("unavailable", "Native desktops are not available on this system.");
        if (snap.Desktops.All(d => d.Id != desktopId)) return Result.Fail("staleDesktop", "That desktop no longer exists.");
        return await UpdateConfigAsync(c => SetBinding(c, workspaceId, desktopId), cancellationToken).ConfigureAwait(false);
    }

    public Task<Result> UnbindWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        UpdateConfigAsync(c => SetBinding(c, workspaceId, null), cancellationToken);

    private static Result<TaviConfig> SetBinding(TaviConfig config, Guid workspaceId, Guid? desktopId)
    {
        if (config.Workspaces.All(w => w.Id != workspaceId)) return Result<TaviConfig>.Fail("workspaceNotFound", "The workspace does not exist.");
        if (desktopId is { } d && config.Workspaces.FirstOrDefault(w => w.NativeDesktopId == d && w.Id != workspaceId) is { } other)
            return Result<TaviConfig>.Fail("alreadyBound", $"That desktop is already bound to \"{other.Name}\".");
        return Result<TaviConfig>.Ok(config with
        {
            Workspaces = config.Workspaces.Select(w => w.Id == workspaceId ? w with { NativeDesktopId = desktopId } : w).ToList(),
        });
    }

    public async Task<Result> CreateDesktopForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        var ws = State.Config.Workspaces.FirstOrDefault(w => w.Id == workspaceId);
        if (ws is null) return Result.Fail("workspaceNotFound", "The workspace does not exist.");
        if (!State.Capabilities.Create.IsUsable) return Result.Fail("unsupported", State.Capabilities.Create.Reason ?? "Creating desktops is not supported here.");
        if (!State.CanSave) return Result.Fail("notWritable", "The configuration cannot be saved right now.");

        var created = await _desktops.CreateAsync(ws.Name, cancellationToken).ConfigureAwait(false);
        if (!created.Success) return created.AsResult();

        var bound = await UpdateConfigAsync(c => SetBinding(c, workspaceId, created.Value!.Id), cancellationToken).ConfigureAwait(false);
        await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
        // If binding failed the new empty desktop remains; removing it would be an implicit removal, so it is reported instead.
        return bound.Success ? bound : Result.Fail(bound.Error!.Code, bound.Error.Message + " The new desktop was kept.");
    }

    public async Task<Result> SwitchToWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        await _transitions.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await SwitchLockedAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _transitions.Release();
        }
    }

    private async Task<Result> SwitchLockedAsync(Guid workspaceId, CancellationToken ct)
    {
        var ws = State.Config.Workspaces.FirstOrDefault(w => w.Id == workspaceId);
        if (ws is null) return Result.Fail("workspaceNotFound", "The workspace does not exist.");
        if (ws.NativeDesktopId is not { } desktopId) return Result.Fail("unbound", "This workspace is not bound to a native desktop.");
        if (!State.Capabilities.Switch.IsUsable) return Result.Fail("unsupported", State.Capabilities.Switch.Reason ?? "Switching desktops is not supported here.");

        await RefreshCoreAsync(ct).ConfigureAwait(false);
        if (State.Desktops is not { } snap || snap.Desktops.All(d => d.Id != desktopId))
            return Result.Fail("staleDesktop", "The bound desktop no longer exists. Rebind or recreate it in the workspace settings.");
        if (snap.CurrentId == desktopId) return Result.Ok;

        var switched = await _desktops.SwitchAsync(desktopId, ct).ConfigureAwait(false);
        return switched.Success ? await WaitUntilDesktopAsync(desktopId, ct).ConfigureAwait(false) : switched;
    }

    public async Task<Result> SwitchToGlobalAsync(CancellationToken cancellationToken)
    {
        await _transitions.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
            if (State.Desktops is not { } snap || !State.Capabilities.Switch.IsUsable)
                return Result.Fail("unsupported", State.Capabilities.Switch.Reason ?? "Switching desktops is not supported here.");

            var bound = State.Config.Workspaces.Select(w => w.NativeDesktopId).OfType<Guid>().ToHashSet();
            var target = snap.Desktops.FirstOrDefault(d => !bound.Contains(d.Id));
            if (target is null) return Result.Fail("noGlobalDesktop", "Every desktop already belongs to a workspace.");
            if (snap.CurrentId == target.Id) return Result.Ok;

            var switched = await _desktops.SwitchAsync(target.Id, cancellationToken).ConfigureAwait(false);
            return switched.Success ? await WaitUntilDesktopAsync(target.Id, cancellationToken).ConfigureAwait(false) : switched;
        }
        finally
        {
            _transitions.Release();
        }
    }

    /// <summary>Switches to a desktop that has no workspace. Used when the matched window is not on a bound desktop.</summary>
    private async Task<Result> SwitchToDesktopAsync(Guid desktopId, CancellationToken ct)
    {
        await _transitions.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!State.Capabilities.Switch.IsUsable)
                return Result.Fail("unsupported", State.Capabilities.Switch.Reason ?? "Switching desktops is not supported here.");
            var switched = await _desktops.SwitchAsync(desktopId, ct).ConfigureAwait(false);
            return switched.Success ? await WaitUntilDesktopAsync(desktopId, ct).ConfigureAwait(false) : switched;
        }
        finally
        {
            _transitions.Release();
        }
    }

    /// <summary>Returns only after the observed current desktop matches, so a following activation targets the right desktop.</summary>
    private async Task<Result> WaitUntilDesktopAsync(Guid desktopId, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(SwitchSettleTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            while (true)
            {
                await RefreshCoreAsync(linked.Token).ConfigureAwait(false);
                if (State.CurrentDesktopId == desktopId) return Result.Ok;
                await Task.Delay(SwitchPollInterval, _time, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return Result.Fail("switchNotObserved", "Windows did not report the desktop switch in time.");
        }
    }

    public Task<Result> RemoveWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        UpdateConfigAsync(c => c.Workspaces.Any(w => w.Id == workspaceId)
            ? Result<TaviConfig>.Ok(c with
            {
                Workspaces = c.Workspaces.Where(w => w.Id != workspaceId).ToList(),
                Dock = c.Dock with { WorkspaceShortcuts = c.Dock.WorkspaceShortcuts.Where(id => id != workspaceId).ToList() },
            })
            : Result<TaviConfig>.Fail("workspaceNotFound", "The workspace does not exist."), cancellationToken);

    public async Task<Result> RemoveNativeDesktopAsync(Guid workspaceId, bool confirmed, CancellationToken cancellationToken)
    {
        if (!confirmed) return Result.Fail("confirmationRequired", "Removing a native desktop needs explicit confirmation.");
        await _transitions.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var ws = State.Config.Workspaces.FirstOrDefault(w => w.Id == workspaceId);
            if (ws?.NativeDesktopId is not { } desktopId) return Result.Fail("unbound", "The workspace is not bound to a native desktop.");
            if (!State.Capabilities.Remove.IsUsable) return Result.Fail("unsupported", State.Capabilities.Remove.Reason ?? "Removing desktops is not supported here.");

            await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
            var snap = State.Desktops;
            if (snap is null || snap.Desktops.All(d => d.Id != desktopId)) return Result.Fail("staleDesktop", "The desktop no longer exists.");
            var fallback = snap.CurrentId != desktopId
                ? snap.CurrentId
                : snap.Desktops.FirstOrDefault(d => d.Id != desktopId)?.Id;
            if (fallback is not { } fallbackId) return Result.Fail("lastDesktop", "The last desktop cannot be removed.");

            // Windows moves the desktop's windows to the fallback desktop; nothing is closed (docs/03).
            var removed = await _desktops.RemoveAsync(desktopId, fallbackId, cancellationToken).ConfigureAwait(false);
            if (!removed.Success) return removed;
            await UpdateConfigLockedAsync(c => SetBinding(c, workspaceId, null), cancellationToken).ConfigureAwait(false);
            await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
            return Result.Ok;
        }
        finally
        {
            _transitions.Release();
        }
    }

    // ---- launching ----------------------------------------------------------------------------------------------------

    public async Task<Result<IReadOnlyList<StartupEntryResult>>> StartWorkspaceAsync(
        Guid workspaceId, IProgress<StartupEntryResult>? progress, CancellationToken cancellationToken)
    {
        var ws = State.Config.Workspaces.FirstOrDefault(w => w.Id == workspaceId);
        if (ws is null) return Result<IReadOnlyList<StartupEntryResult>>.Fail("workspaceNotFound", "The workspace does not exist.");
        if (_startup is not null) return Result<IReadOnlyList<StartupEntryResult>>.Fail("busy", "A startup is already running.");

        if (ws.NativeDesktopId is not null && State.CurrentDesktopId != ws.NativeDesktopId)
        {
            var switched = await SwitchToWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
            if (!switched.Success) return Result<IReadOnlyList<StartupEntryResult>>.Fail(switched.Error!);
        }

        var run = new StartupRun(CancellationTokenSource.CreateLinkedTokenSource(cancellationToken), State.CurrentDesktopId);
        if (Interlocked.CompareExchange(ref _startup, run, null) is not null)
        {
            run.Dispose();
            return Result<IReadOnlyList<StartupEntryResult>>.Fail("busy", "A startup is already running.");
        }

        var entries = PinTree.Flatten(ws.Pins).Where(p => !p.IsGroup && p.AutoStart).ToList();
        var results = new List<StartupEntryResult>();
        var policy = StartupPolicy.For(ws);

        void Report(bool running, string? notice = null) => Publish(s => s with { Startup = new StartupStatus(running, ws.Id, results.ToList(), entries.Count, notice ?? run.Notice) });
        Report(true);
        try
        {
            foreach (var pin in entries)
            {
                StartupEntryResult entry;
                if (run.Token.IsCancellationRequested)
                {
                    entry = new StartupEntryResult(pin.Id, pin.Name, new LaunchResult(LaunchOutcome.Cancelled, LaunchErrorCode.Cancelled, Message: run.Notice ?? "Cancelled."), Skipped: true);
                }
                else
                {
                    var r = await LaunchLeafAsync(pin, null, newInstance: false, policy.EntryTimeout, run.Token).ConfigureAwait(false);
                    entry = new StartupEntryResult(pin.Id, pin.Name, r);
                }

                results.Add(entry);
                progress?.Report(entry);
                Report(true);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _startup, null);
            Report(false);
            run.Dispose();
        }

        return Result<IReadOnlyList<StartupEntryResult>>.Ok(results);
    }

    public void CancelStartup() => _startup?.Cancel("Startup was cancelled.");

    public Task<LaunchResult> LaunchPinAsync(Pin pin, LaunchMode? modeOverride, bool newInstance, CancellationToken cancellationToken) =>
        LaunchLeafAsync(pin, modeOverride, newInstance, DefaultWindowTimeout, cancellationToken);

    private async Task<LaunchResult> LaunchLeafAsync(Pin pin, LaunchMode? mode, bool newInstance, TimeSpan windowTimeout, CancellationToken ct)
    {
        try
        {
            var effectiveMode = mode ?? pin.LaunchMode;
            var desktopId = State.CurrentDesktopId;

            // Reuse is a property of the click, not of the entry: a normal click activates an open window of the same
            // program in the matching context (docs/05). Network-only credentials live on one process and are never reused.
            if (!newInstance && effectiveMode != LaunchMode.NetworkOnly)
            {
                var onThis = desktopId is null ? null : _windows.FindReusable(pin, effectiveMode, desktopId);
                // A tracker that ignores the desktop filter can hand back a window from somewhere else. That is not "here".
                var hereWindow = onThis is not null && (onThis.DesktopId is null || onThis.DesktopId == desktopId) ? onThis : null;
                if (hereWindow is not null)
                {
                    var brought = await _windows.ActivateAsync(hereWindow.Hwnd, ct).ConfigureAwait(false);
                    if (brought.Success)
                        return new LaunchResult(LaunchOutcome.Activated, ProcessId: hereWindow.ProcessId, Message: "Activated the existing window on this desktop.");
                    // For elevated / other-user windows UIPI may refuse activation; report honestly instead of starting a duplicate.
                    if (effectiveMode != LaunchMode.Normal)
                        return new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.ForegroundDenied, Message: brought.Error?.Message ?? "Windows did not allow bringing the existing window to the front.");
                }

                // A second start of a program that is already open on another desktop does not show a window here.
                if (hereWindow is null && _windows.FindReusable(pin, effectiveMode, null) is { } elsewhere
                    && elsewhere.DesktopId is { } there && desktopId is { } current && there != current)
                {
                    var workspace = State.Config.Workspaces.FirstOrDefault(w => w.NativeDesktopId == there);
                    var switched = workspace is not null
                        ? await SwitchToWorkspaceAsync(workspace.Id, ct).ConfigureAwait(false)
                        : await SwitchToDesktopAsync(there, ct).ConfigureAwait(false);
                    if (!switched.Success)
                        return new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.Unknown, Message: switched.Error?.Message ?? "Could not switch to that desktop.");

                    var brought = await _windows.ActivateAsync(elsewhere.Hwnd, ct).ConfigureAwait(false);
                    return brought.Success
                        ? new LaunchResult(LaunchOutcome.Activated, ProcessId: elsewhere.ProcessId, Message: "Switched to the desktop where the window is already open and brought it forward.")
                        : new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.ForegroundDenied, Message: brought.Error?.Message ?? "Could not bring the window forward.");
                }
            }

            var launched = await _launcher.LaunchAsync(new LaunchRequest(pin, mode), ct).ConfigureAwait(false);
            if (!launched.IsSuccess || pin.Placement is null) return launched;

            // Placement needs a window that is positively tied to the new process. Anything less is reported as Unverified.
            if (launched.ProcessId is not { } pid || launched.ProcessStartTicks is not { } ticks)
                return launched with { Outcome = LaunchOutcome.Unverified, Placement = PlacementStatus.Unverified, Message = "Started, but no process handle is available to find its window, so the saved position was not applied." };

            using var timeout = new CancellationTokenSource(windowTimeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            TrackedWindow? window;
            try
            {
                window = await _windows.WaitForWindowAsync(pid, ticks, windowTimeout, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                window = null;
            }

            if (window is null)
                return launched with { Outcome = LaunchOutcome.Unverified, Placement = PlacementStatus.Unverified, Message = "Started, but its window was not found in time, so the saved position was not applied." };

            if (desktopId is { } here && window.DesktopId is { } actual && actual != here && State.Capabilities.WindowMove.IsUsable)
                await _desktops.MoveWindowAsync(window.Hwnd, here, ct).ConfigureAwait(false);

            var placed = _windows.RestorePlacement(window.Hwnd, pin.Placement);
            return placed.Success
                ? launched with { Placement = PlacementStatus.Restored }
                : launched with { Outcome = LaunchOutcome.Unverified, Placement = PlacementStatus.Unverified, Message = placed.Error!.Message };
        }
        catch (OperationCanceledException)
        {
            return new LaunchResult(LaunchOutcome.Cancelled, LaunchErrorCode.Cancelled, Message: "Cancelled.");
        }
    }

    public async Task<Result> CapturePlacementAsync(Guid pinId, nint hwnd, CancellationToken cancellationToken)
    {
        var placement = _windows.CapturePlacement(hwnd);
        if (placement is null) return Result.Fail("noWindow", "The window is gone or cannot be read.");
        return await UpdateConfigAsync(c => ConfigTree.Find(c, pinId) is { } found
            ? ConfigTree.Update(c, found.Pin with { Placement = placement })
            : Result<TaviConfig>.Fail("notFound", "The entry does not exist."), cancellationToken).ConfigureAwait(false);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private AppState Publish(Func<AppState, AppState> change)
    {
        AppState next;
        lock (_stateLock)
        {
            next = change(_state);
            if (ReferenceEquals(next, _state) || next == _state) return _state;
            _state = next;
        }

        StateChanged?.Invoke(this, next);
        return next;
    }

    private static bool SameSnapshot(DesktopSnapshot a, DesktopSnapshot b) =>
        a.CurrentId == b.CurrentId && a.Desktops.SequenceEqual(b.Desktops);

    private static TaskCompletionSource CompletedSignal()
    {
        var tcs = new TaskCompletionSource();
        tcs.SetResult();
        return tcs;
    }

    private sealed class StartupRun(CancellationTokenSource cts, Guid? desktopId) : IDisposable
    {
        public Guid? DesktopId { get; } = desktopId;
        public CancellationToken Token => cts.Token;
        public string? Notice { get; private set; }

        public void Cancel(string notice)
        {
            Notice ??= notice;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose() => cts.Dispose();
    }
}
