using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Tavi.Core;
using Tavi.Core.Model;

namespace Tavi.Application.Tests;

public static class T
{
    public static Pin Exe(string name = "App", string target = @"C:\Tools\app.exe", bool autoStart = false, LaunchMode mode = LaunchMode.Normal) => new()
    {
        Id = Guid.NewGuid(), Kind = ItemKind.Executable, Name = name, Target = target, AutoStart = autoStart, LaunchMode = mode,
    };

    public static Pin Group(string name, params Pin[] children) => new() { Id = Guid.NewGuid(), Kind = ItemKind.Group, Name = name, Children = children };

    public static Workspace Ws(string name, Guid? desktop = null, bool autoStart = false, params Pin[] pins) => new()
    {
        Id = Guid.NewGuid(), Name = name, NativeDesktopId = desktop, AutoStartOnFirstActivation = autoStart, Pins = pins,
    };

    public static TaviConfig Config(IReadOnlyList<Workspace>? workspaces = null, IReadOnlyList<Pin>? global = null) =>
        new() { Workspaces = workspaces ?? [], GlobalPins = global ?? [] };
}

public sealed class FakeDesktops : IVirtualDesktopService
{
    private int _snapshotCalls;
    public List<DesktopInfo> Desktops { get; } = [];
    public Guid Current { get; set; }
    public VirtualDesktopCapabilities Capabilities { get; set; } = All();
    public bool Unavailable { get; set; }
    public Func<Task>? SnapshotGate { get; set; }
    public List<Guid> Switched { get; } = [];
    public List<(Guid Id, Guid Fallback)> Removed { get; } = [];
    public List<(nint Hwnd, Guid Desktop)> Moved { get; } = [];
    public int SnapshotCalls => Volatile.Read(ref _snapshotCalls);

    public event EventHandler? Invalidated;

    public static VirtualDesktopCapabilities All() => new(
        Capability.Available, Capability.Available, Capability.Available, Capability.Available,
        Capability.Available, Capability.Available, Capability.Available, Capability.Available, "fake");

    public FakeDesktops(int count = 2)
    {
        for (var i = 0; i < count; i++) Desktops.Add(new DesktopInfo(Guid.NewGuid(), $"Desktop {i + 1}", i));
        Current = Desktops[0].Id;
    }

    public void Raise() => Invalidated?.Invoke(this, EventArgs.Empty);

    public async Task<Result<DesktopSnapshot>> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _snapshotCalls);
        if (SnapshotGate is { } gate) await gate().ConfigureAwait(false);
        return Unavailable
            ? Result<DesktopSnapshot>.Fail("unavailable", "Desktop service unavailable.")
            : Result<DesktopSnapshot>.Ok(new DesktopSnapshot(Desktops.ToList(), Current));
    }

    public Task<Result<DesktopInfo>> CreateAsync(string? name, CancellationToken cancellationToken)
    {
        var info = new DesktopInfo(Guid.NewGuid(), name, Desktops.Count);
        Desktops.Add(info);
        return Task.FromResult(Result<DesktopInfo>.Ok(info));
    }

    public Task<Result> RenameAsync(Guid desktopId, string name, CancellationToken cancellationToken) => Task.FromResult(Result.Ok);

    public Task<Result> SwitchAsync(Guid desktopId, CancellationToken cancellationToken)
    {
        Switched.Add(desktopId);
        Current = desktopId;
        Raise();
        return Task.FromResult(Result.Ok);
    }

    public Task<Result> RemoveAsync(Guid desktopId, Guid fallbackDesktopId, CancellationToken cancellationToken)
    {
        Removed.Add((desktopId, fallbackDesktopId));
        Desktops.RemoveAll(d => d.Id == desktopId);
        if (Current == desktopId) Current = fallbackDesktopId;
        return Task.FromResult(Result.Ok);
    }

    public Task<Result<Guid?>> GetWindowDesktopAsync(nint hwnd, CancellationToken cancellationToken) => Task.FromResult(Result<Guid?>.Ok(Current));

    public Task<Result> MoveWindowAsync(nint hwnd, Guid desktopId, CancellationToken cancellationToken)
    {
        Moved.Add((hwnd, desktopId));
        return Task.FromResult(Result.Ok);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class FakeLauncher : ILaunchService
{
    public List<LaunchRequest> Requests { get; } = [];
    public Func<LaunchRequest, CancellationToken, Task<LaunchResult>>? Handler { get; set; }

    public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Handler is null
            ? Task.FromResult(new LaunchResult(LaunchOutcome.Started, ProcessId: 100 + Requests.Count, ProcessStartTicks: 1))
            : Handler(request, cancellationToken);
    }
}

public sealed class FakeWindows : IWindowTracker
{
    public List<TrackedWindow> List { get; } = [];
    public TrackedWindow? WindowToFind { get; set; }
    public TrackedWindow? Reusable { get; set; }
    public Result RestoreResult { get; set; } = Result.Ok;
    public List<nint> Activated { get; } = [];
    public List<(nint Hwnd, WindowPlacement Placement)> Restored { get; } = [];
    public WindowPlacement? Captured { get; set; }
    public bool Started { get; private set; }

    public IReadOnlyList<TrackedWindow> Windows => List;
    public event EventHandler? Changed;

    public void Start() => Started = true;
    public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    public Task<IReadOnlyList<TrackedWindow>> RefreshAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TrackedWindow>>(List);
    public Task<TrackedWindow?> WaitForWindowAsync(int processId, long processStartTicks, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(WindowToFind);
    public Result ActivateResult { get; set; } = Result.Ok;
    public TrackedWindow? FindReusable(Pin pin, LaunchMode mode, Guid? desktopId) =>
        Reusable is { } w && RunningMatcher.MatchesContext(w, mode) ? w : null;

    public Task<Result> ActivateAsync(nint hwnd, CancellationToken cancellationToken)
    {
        Activated.Add(hwnd);
        return Task.FromResult(ActivateResult);
    }

    public Task<Result> MinimizeAsync(nint hwnd, CancellationToken cancellationToken) => Task.FromResult(Result.Ok);
    public Task<Result> ToggleWindowAsync(nint hwnd, CancellationToken cancellationToken) => ActivateAsync(hwnd, cancellationToken);
    public Task<Result> CloseWindowAsync(nint hwnd, CancellationToken cancellationToken) => Task.FromResult(Result.Ok);
    public Result ShowSystemMenu(nint hwnd, nint ownerHwnd) => Result.Ok;
    public WindowPlacement? CapturePlacement(nint hwnd) => Captured;

    public Result RestorePlacement(nint hwnd, WindowPlacement placement)
    {
        Restored.Add((hwnd, placement));
        return RestoreResult;
    }

    public void Dispose()
    {
    }
}

public sealed class MemoryStore : IConfigurationStore
{
    public TaviConfig Initial { get; set; } = new();
    public ConfigLoadStatus Status { get; set; } = ConfigLoadStatus.Loaded;
    public List<TaviConfig> Saved { get; } = [];
    public Result SaveResult { get; set; } = Result.Ok;
    public string FilePath => "memory";

    public Task<ConfigLoadResult> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(new ConfigLoadResult(Status, Initial, null, false));

    public Task<Result> SaveAsync(TaviConfig config, CancellationToken cancellationToken)
    {
        if (SaveResult.Success) Saved.Add(config);
        return Task.FromResult(SaveResult);
    }

    public Task<Result<TaviConfig>> RecoverFromBackupAsync(CancellationToken cancellationToken) => Task.FromResult(Result<TaviConfig>.Ok(Initial));
    public Task<Result<TaviConfig>> StartEmptyKeepingCorruptFileAsync(CancellationToken cancellationToken) => Task.FromResult(Result<TaviConfig>.Ok(new TaviConfig()));
    public Task<Result> BackupCurrentAsync(CancellationToken cancellationToken) => Task.FromResult(Result.Ok);
    public void Dispose()
    {
    }
}
