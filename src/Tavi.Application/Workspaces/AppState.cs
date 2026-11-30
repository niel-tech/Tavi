using Tavi.Application.Ports;
using Tavi.Core;
using Tavi.Core.Model;

namespace Tavi.Application.Workspaces;

public sealed record StartupEntryResult(Guid PinId, string Name, LaunchResult Result, bool Skipped = false);

public sealed record StartupStatus(
    bool IsRunning,
    Guid WorkspaceId,
    IReadOnlyList<StartupEntryResult> Results,
    int Total,
    string? Notice = null);

/// <summary>
/// Immutable snapshot of everything the UI renders. Replaced as a whole by the coordinator; never mutated in place.
/// Window and HWND data is deliberately absent: it is volatile and lives in <see cref="IWindowTracker"/>.
/// </summary>
public sealed record AppState
{
    public TaviConfig Config { get; init; } = new();
    public ConfigLoadStatus ConfigStatus { get; init; } = ConfigLoadStatus.CreatedDefault;
    public string? ConfigMessage { get; init; }
    public bool BackupAvailable { get; init; }
    public VirtualDesktopCapabilities Capabilities { get; init; } = VirtualDesktopCapabilities.None("Not initialized.");
    /// <summary>Null when the desktop service is unavailable; Tavi then behaves as a global-only dock.</summary>
    public DesktopSnapshot? Desktops { get; init; }
    public Guid? ActiveWorkspaceId { get; init; }
    /// <summary>Workspaces whose bound desktop no longer exists. They stay in the configuration until the user rebinds or removes them.</summary>
    public IReadOnlyList<Guid> OrphanedWorkspaceIds { get; init; } = [];
    public StartupStatus? Startup { get; init; }
    public string? Notice { get; init; }

    public bool CanSave => ConfigStatus is ConfigLoadStatus.Loaded or ConfigLoadStatus.CreatedDefault;
    public Guid? CurrentDesktopId => Desktops?.CurrentId;
    public Workspace? ActiveWorkspace => ActiveWorkspaceId is { } id ? Config.Workspaces.FirstOrDefault(w => w.Id == id) : null;
}
