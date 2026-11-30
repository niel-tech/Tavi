using Tavi.Core;
using Tavi.Core.Model;

namespace Tavi.Application.Workspaces;

/// <summary>
/// The single owner of configuration changes and of every operation that touches native desktops or launches
/// entries. UI code reads <see cref="State"/> and calls these methods; it never talks to adapters directly.
/// </summary>
public interface IWorkspaceCoordinator : IDisposable
{
    AppState State { get; }

    /// <summary>Raised from any thread after the state was replaced.</summary>
    event EventHandler<AppState>? StateChanged;

    Task InitializeAsync(CancellationToken cancellationToken);
    Task RefreshAsync(CancellationToken cancellationToken);

    /// <summary>The only way configuration changes: edit, validate, save atomically, publish. Nothing is published when saving fails.</summary>
    Task<Result> UpdateConfigAsync(Func<TaviConfig, Result<TaviConfig>> edit, CancellationToken cancellationToken);

    Task<Result<Guid>> CreateWorkspaceAsync(string name, CancellationToken cancellationToken);
    Task<Result> BindWorkspaceAsync(Guid workspaceId, Guid desktopId, CancellationToken cancellationToken);
    Task<Result> UnbindWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken);
    /// <summary>Creates a native desktop (without switching to it) and binds it.</summary>
    Task<Result> CreateDesktopForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken);
    Task<Result> SwitchToWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken);
    /// <summary>Switches to a native desktop that is not bound to a workspace. That is the Global view.</summary>
    Task<Result> SwitchToGlobalAsync(CancellationToken cancellationToken);
    /// <summary>Removes only the Tavi workspace. The native desktop and its windows are untouched.</summary>
    Task<Result> RemoveWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken);
    /// <summary>Removes the native desktop bound to the workspace. Requires <paramref name="confirmed"/>; the workspace stays, unbound.</summary>
    Task<Result> RemoveNativeDesktopAsync(Guid workspaceId, bool confirmed, CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<StartupEntryResult>>> StartWorkspaceAsync(Guid workspaceId, IProgress<StartupEntryResult>? progress, CancellationToken cancellationToken);
    void CancelStartup();

    /// <summary>
    /// Starts one leaf entry. A normal start activates the open window of the same program (here, or on the desktop where it is
    /// open) unless <paramref name="newInstance"/> is set. Elevated, other-user and network-only starts always start a process.
    /// </summary>
    Task<LaunchResult> LaunchPinAsync(Pin pin, LaunchMode? modeOverride, bool newInstance, CancellationToken cancellationToken);
    /// <summary>Stores the current bounds of a tracked window as the pin's placement.</summary>
    Task<Result> CapturePlacementAsync(Guid pinId, nint hwnd, CancellationToken cancellationToken);

    Task<Result> RecoverConfigFromBackupAsync(CancellationToken cancellationToken);
    Task<Result> StartEmptyConfigAsync(CancellationToken cancellationToken);
}
