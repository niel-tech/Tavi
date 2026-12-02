using Tavi.Core;
using Tavi.Core.Geometry;
using Tavi.Core.Model;

namespace Tavi.Application.Ports;

// ---- virtual desktops -------------------------------------------------------------------------------------------------

public sealed record DesktopInfo(Guid Id, string? Name, int Index);

public sealed record DesktopSnapshot(IReadOnlyList<DesktopInfo> Desktops, Guid CurrentId);

/// <summary>
/// Native virtual desktops. Implementations are validated per Windows build; where a capability is not
/// <see cref="CapabilityState.Available"/> the matching method returns a typed failure instead of guessing.
/// </summary>
public interface IVirtualDesktopService : IAsyncDisposable
{
    VirtualDesktopCapabilities Capabilities { get; }

    /// <summary>Raised from any thread when something may have changed. It carries no data: callers re-read the snapshot.</summary>
    event EventHandler? Invalidated;

    Task<Result<DesktopSnapshot>> GetSnapshotAsync(CancellationToken cancellationToken);
    Task<Result<DesktopInfo>> CreateAsync(string? name, CancellationToken cancellationToken);
    Task<Result> RenameAsync(Guid desktopId, string name, CancellationToken cancellationToken);
    Task<Result> SwitchAsync(Guid desktopId, CancellationToken cancellationToken);
    Task<Result> RemoveAsync(Guid desktopId, Guid fallbackDesktopId, CancellationToken cancellationToken);
    Task<Result<Guid?>> GetWindowDesktopAsync(nint hwnd, CancellationToken cancellationToken);
    Task<Result> MoveWindowAsync(nint hwnd, Guid desktopId, CancellationToken cancellationToken);
}

// ---- dock host --------------------------------------------------------------------------------------------------------

public sealed record DockStatus(
    DockMode RequestedMode,
    DockMode EffectiveMode,
    string? FallbackReason,
    RectPx Bounds,
    bool Visible,
    bool Overflow,
    TaskbarInfo? Taskbar,
    string Message);

/// <summary>Places and shapes the dock HWND. Owns monitor, DPI, taskbar and display-change handling.</summary>
public interface IDockHost : IDisposable
{
    DockStatus Status { get; }
    /// <summary>Build and taskbar checks, probed when the dock attaches. Settings offers a mode only when it is usable.</summary>
    DockCapabilities Capabilities { get; }
    event EventHandler? StatusChanged;

    void Attach(nint hwnd);
    void Update(DockSettings settings, DockContent content);
    void SetVisible(bool visible);

    /// <summary>Shows or hides the native taskbar in the taskbar-hidden mode (docs/04 mode C). Has no effect in other modes.</summary>
    void ToggleTaskbar();

    /// <summary>Releases everything Tavi acquired (hooks, optional AppBar registration, a taskbar Tavi hid). Safe to call repeatedly.</summary>
    void Detach();
}

// ---- Windows sign-in startup -------------------------------------------------------------------------------------------

/// <summary>What the Startup folder actually contains for Tavi. It is read from the shortcut, never inferred from settings.</summary>
public enum StartupRegistrationState
{
    /// <summary>No <c>Tavi.lnk</c>: Tavi does not start with Windows.</summary>
    Absent,
    /// <summary>Tavi's own shortcut points at the running executable.</summary>
    Registered,
    /// <summary>Tavi's own shortcut exists but points elsewhere, for example after the portable file was moved.</summary>
    Repairable,
    /// <summary>A <c>Tavi.lnk</c> exists that Tavi did not create. It is never changed or removed.</summary>
    Conflict,
    /// <summary>The Startup folder or the shortcut cannot be read.</summary>
    Error,
}

public sealed record StartupRegistrationStatus(StartupRegistrationState State, ErrorInfo? Error = null);

/// <summary>
/// Opt-in start of Tavi at Windows sign-in (docs/08 section 3), a machine-local registration that is not part of the
/// configuration, never exported and never created by an import. Every change is an explicit user action. Whether Windows
/// itself has switched the entry off in its Startup Apps list is not read (no documented API), so a registered entry is
/// not proof that Tavi starts at the next sign-in.
/// </summary>
public interface IStartupRegistrationService
{
    /// <summary>Whether a registration can be created for this executable; the reason is shown in Diagnostics.</summary>
    Capability Availability { get; }

    string StartupFolder { get; }

    Task<StartupRegistrationStatus> GetStatusAsync(CancellationToken cancellationToken);

    /// <summary>Creates the shortcut when none exists. Fails with a conflict or repair hint instead of replacing anything.</summary>
    Task<Result> EnableAsync(CancellationToken cancellationToken);

    /// <summary>Points Tavi's own shortcut at the running executable. Nothing else is rewritten.</summary>
    Task<Result> RepairAsync(CancellationToken cancellationToken);

    /// <summary>Removes Tavi's own shortcut. A foreign <c>Tavi.lnk</c> stays.</summary>
    Task<Result> DisableAsync(CancellationToken cancellationToken);
}

// ---- launching --------------------------------------------------------------------------------------------------------

public sealed record LaunchRequest(Pin Pin, LaunchMode? ModeOverride = null);

public interface ILaunchService
{
    Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// An ephemeral credential. The password lives in a char buffer that is zeroed on dispose; it is never stored, logged,
/// serialized or passed on a command line.
/// </summary>
public sealed class CredentialLease : IDisposable
{
    private char[]? _password;

    public CredentialLease(string userName, char[] password)
    {
        UserName = userName;
        _password = password;
    }

    public string UserName { get; }
    public ReadOnlySpan<char> Password => _password ?? [];

    public void Dispose()
    {
        if (_password is { } p) Array.Clear(p);
        _password = null;
    }
}

public sealed record CredentialPromptRequest(string? UsernameHint, string Caption, string Message, nint OwnerHwnd = 0);

public interface ICredentialPrompt
{
    /// <summary>Returns null when the user cancels; cancellation is not an error and must not be retried.</summary>
    Task<CredentialLease?> PromptAsync(CredentialPromptRequest request, CancellationToken cancellationToken);
}

// ---- windows ----------------------------------------------------------------------------------------------------------

public sealed record TrackedWindow(
    nint Hwnd,
    int ProcessId,
    long ProcessStartTicks,
    string? ImagePath,
    string Title,
    Guid? DesktopId,
    bool IsMinimized,
    bool SameUser,
    bool IsElevated,
    string? FolderPath = null);

public interface IWindowTracker : IDisposable
{
    IReadOnlyList<TrackedWindow> Windows { get; }
    event EventHandler? Changed;

    void Start();
    Task<IReadOnlyList<TrackedWindow>> RefreshAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Waits for a top-level window that is positively tied to the process: same PID and start time, or a verified
    /// descendant. A title match is never evidence.
    /// </summary>
    Task<TrackedWindow?> WaitForWindowAsync(int processId, long processStartTicks, TimeSpan timeout, CancellationToken cancellationToken);

    TrackedWindow? FindReusable(Pin pin, LaunchMode mode, Guid? desktopId);
    Task<Result> ActivateAsync(nint hwnd, CancellationToken cancellationToken);
    Task<Result> MinimizeAsync(nint hwnd, CancellationToken cancellationToken);
    /// <summary>Minimizes the window if it is currently the active foreground window; otherwise restores and activates it.</summary>
    Task<Result> ToggleWindowAsync(nint hwnd, CancellationToken cancellationToken);
    /// <summary>Asks the window to close gracefully via WM_CLOSE on an explicit user click. Never terminates the process.</summary>
    Task<Result> CloseWindowAsync(nint hwnd, CancellationToken cancellationToken);

    /// <summary>
    /// Shows that window's own system menu at the pointer and posts the chosen command to it. The menu is the application's,
    /// not Tavi's. <paramref name="ownerHwnd"/> is a window of this process, required so the menu dismisses on an outside click.
    /// Must run on a thread that pumps messages. A refused command (a higher-integrity window) is a failure, never forced.
    /// </summary>
    Result ShowSystemMenu(nint hwnd, nint ownerHwnd);
    WindowPlacement? CapturePlacement(nint hwnd);
    Result RestorePlacement(nint hwnd, WindowPlacement placement);
}

// ---- icons ------------------------------------------------------------------------------------------------------------

/// <summary>Premultiplied BGRA pixels, top-down rows, 4 bytes per pixel.</summary>
public sealed record IconImage(int Width, int Height, byte[] Bgra);

public interface IIconProvider
{
    /// <summary>Never blocks the caller on network IO; returns null (generic icon) after the bounded timeout or on failure.</summary>
    Task<IconImage?> GetIconAsync(string path, int sizePx, CancellationToken cancellationToken);

    /// <summary>
    /// Icon of a live window, then the process image when the window has none. Same timeout and failure behaviour as
    /// <see cref="GetIconAsync"/>.
    /// </summary>
    Task<IconImage?> GetWindowIconAsync(nint hwnd, string? imagePath, int sizePx, CancellationToken cancellationToken);

    /// <summary>Extracts a specific icon by index from a .exe, .dll or .ico file.</summary>
    Task<IconImage?> GetIconAtIndexAsync(string path, int index, int sizePx, CancellationToken cancellationToken);

    /// <summary>Lists up to <paramref name="maxCount"/> icons embedded in a .exe, .dll or .ico file for the icon picker.</summary>
    Task<IReadOnlyList<IconImage>> ListFileIconsAsync(string path, int sizePx, int maxCount, CancellationToken cancellationToken);

    /// <summary>Fetches and decodes the favicon for an http/https URL, cached per URL. Returns null on timeout or failure.</summary>
    Task<IconImage?> GetFaviconAsync(string url, int sizePx, CancellationToken cancellationToken);
}

// ---- configuration ----------------------------------------------------------------------------------------------------

public enum ConfigLoadStatus
{
    Loaded,
    /// <summary>No file yet: a usable default (global dock) is in use and nothing has been written.</summary>
    CreatedDefault,
    /// <summary>The primary file is unusable. Nothing is overwritten until the user chooses a recovery action.</summary>
    NeedsRecovery,
    /// <summary>Another Tavi instance holds the writer lock; this one is read-only.</summary>
    ReadOnly,
}

public sealed record ConfigLoadResult(ConfigLoadStatus Status, TaviConfig Config, string? Message, bool BackupAvailable);

public interface IConfigurationStore : IDisposable
{
    string FilePath { get; }
    Task<ConfigLoadResult> LoadAsync(CancellationToken cancellationToken);
    Task<Result> SaveAsync(TaviConfig config, CancellationToken cancellationToken);
    Task<Result<TaviConfig>> RecoverFromBackupAsync(CancellationToken cancellationToken);
    /// <summary>Keeps the unusable file under a new name, then continues with an empty configuration.</summary>
    Task<Result<TaviConfig>> StartEmptyKeepingCorruptFileAsync(CancellationToken cancellationToken);
    Task<Result> BackupCurrentAsync(CancellationToken cancellationToken);
}
