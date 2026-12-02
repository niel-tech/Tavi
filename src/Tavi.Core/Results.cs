namespace Tavi.Core;

/// <summary>A user-presentable error with a stable code and an optional native error number. Never contains secrets.</summary>
public sealed record ErrorInfo(string Code, string Message, int? NativeError = null);

public readonly record struct Result(bool Success, ErrorInfo? Error = null)
{
    public static Result Ok { get; } = new(true);
    public static Result Fail(string code, string message, int? nativeError = null) => new(false, new ErrorInfo(code, message, nativeError));
    public static Result Fail(ErrorInfo error) => new(false, error);
}

public readonly record struct Result<T>(bool Success, T? Value, ErrorInfo? Error = null)
{
    public static Result<T> Ok(T value) => new(true, value);
    public static Result<T> Fail(string code, string message, int? nativeError = null) => new(false, default, new ErrorInfo(code, message, nativeError));
    public static Result<T> Fail(ErrorInfo error) => new(false, default, error);
    public Result AsResult() => new(Success, Error);
}

public enum CapabilityState
{
    Available,
    /// <summary>Known not to work on this system; the control must be disabled with the reason shown.</summary>
    Unsupported,
    /// <summary>Works as far as observed but the build is not on the validated list.</summary>
    Unverified,
}

public sealed record Capability(CapabilityState State, string? Reason = null)
{
    public bool IsUsable => State == CapabilityState.Available;
    public static Capability Available { get; } = new(CapabilityState.Available);
    public static Capability Unsupported(string reason) => new(CapabilityState.Unsupported, reason);
    public static Capability Unverified(string reason) => new(CapabilityState.Unverified, reason);
}

/// <summary>What the native desktop adapter can do on this machine. Every operation is checked before it is offered.</summary>
public sealed record VirtualDesktopCapabilities(
    Capability Enumerate,
    Capability Observe,
    Capability Switch,
    Capability Create,
    Capability Rename,
    Capability Remove,
    Capability WindowQuery,
    Capability WindowMove,
    string Description)
{
    public static VirtualDesktopCapabilities None(string reason) => new(
        Capability.Unsupported(reason), Capability.Unsupported(reason), Capability.Unsupported(reason),
        Capability.Unsupported(reason), Capability.Unsupported(reason), Capability.Unsupported(reason),
        Capability.Unsupported(reason), Capability.Unsupported(reason), reason);
}

/// <summary>
/// Dock features that depend on the Windows build (docs/04 mode C). Probed once by the dock host when it attaches and
/// checked before a mode is offered, so an unsupported system never has its taskbar changed.
/// </summary>
public sealed record DockCapabilities(Capability TaskbarHidden)
{
    /// <summary>
    /// Lowest Windows build for the taskbar-hidden mode: Windows 11 (build 22000). Tavi targets Windows 11 only, and
    /// build 22000 is the one build the rest of the dock is validated on (docs/compatibility.md). The check is a lower
    /// bound; it does not claim validation of later builds.
    /// </summary>
    public const int MinimumTaskbarHiddenBuild = 22000;

    public static DockCapabilities Unprobed { get; } = new(Capability.Unverified("The dock has not been attached yet."));

    public static DockCapabilities Evaluate(int windowsBuild, bool taskbarFound)
    {
        if (windowsBuild < MinimumTaskbarHiddenBuild)
            return new(Capability.Unsupported($"The taskbar-hidden mode needs Windows 11 build {MinimumTaskbarHiddenBuild} or later; this system runs build {windowsBuild}."));
        if (!taskbarFound)
            return new(Capability.Unsupported("No Windows taskbar was found, so there is nothing to hide."));
        return new(Capability.Available);
    }
}

public enum LaunchOutcome
{
    Started,
    Activated,
    Cancelled,
    Denied,
    Unsupported,
    Failed,
    /// <summary>The process was created but something that was requested (placement, network access) is not verified.</summary>
    Unverified,
}

public enum LaunchErrorCode
{
    None,
    InvalidPlan,
    PathNotFound,
    AccessDenied,
    /// <summary>
    /// Windows refused to bring an existing window to the front. For windows of higher integrity (administrator context)
    /// Windows (UIPI) does not allow an unelevated process to do this, so only the user can raise them (taskbar, Alt+Tab).
    /// </summary>
    ForegroundDenied,
    /// <summary>The other account was denied access, usually because it cannot read the program file.</summary>
    IdentityAccessDenied,
    /// <summary>Windows error 740.</summary>
    ElevationRequired,
    /// <summary>Windows error 1219: an SMB session with other credentials already exists.</summary>
    CredentialConflict,
    InvalidCredentials,
    SecondaryLogonUnavailable,
    PolicyDenied,
    Timeout,
    Cancelled,
    NotReviewed,
    Unknown,
}

public enum PlacementStatus
{
    NotRequested,
    Restored,
    /// <summary>Requested but no positively matched window was found in time, or Windows refused the move.</summary>
    Unverified,
}

/// <summary>Result of one launch attempt. A process id proves process creation, not successful network authentication.</summary>
public sealed record LaunchResult(
    LaunchOutcome Outcome,
    LaunchErrorCode Error = LaunchErrorCode.None,
    int? ProcessId = null,
    int? NativeError = null,
    string Message = "",
    PlacementStatus Placement = PlacementStatus.NotRequested,
    long? ProcessStartTicks = null)
{
    public bool IsSuccess => Outcome is LaunchOutcome.Started or LaunchOutcome.Activated or LaunchOutcome.Unverified;
}
