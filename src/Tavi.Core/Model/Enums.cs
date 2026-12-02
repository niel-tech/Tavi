namespace Tavi.Core.Model;

/// <summary>Kind of a pin. Names are serialized in camelCase and are part of the settings schema.</summary>
public enum ItemKind
{
    Group,
    Executable,
    Folder,
    File,
    /// <summary>A .lnk or .url file.</summary>
    Shortcut,
    /// <summary>http or https only.</summary>
    Url,
    /// <summary>A .ps1 file, always run through the trusted local PowerShell host.</summary>
    Script,
    Rdp,
}

/// <summary>
/// Requested identity route. Network-only credentials are never combined with elevation.
/// <see cref="OtherUserElevated"/> is the other account plus that account's own UAC consent; Tavi itself stays unelevated (docs/05).
/// </summary>
public enum LaunchMode
{
    Normal,
    Elevated,
    OtherUser,
    OtherUserElevated,
    NetworkOnly,
}

/// <summary>
/// Supplementary (UI "Ergänzend"): dock above the visible taskbar. TaskbarHidden (UI "Primär"): Tavi also hides the native
/// taskbar, sets its auto-hide and places the dock at the bottom; see docs/04 mode C. Only offered when
/// <see cref="DockCapabilities"/> allows it.
/// </summary>
public enum DockMode
{
    Supplementary,
    TaskbarHidden,
}

public enum DockPlacement
{
    BottomCenter,
    /// <summary>Vertical capsule on the left edge, centered on the monitor.</summary>
    LeftCenter,
    /// <summary>Vertical capsule on the right edge, centered on the monitor.</summary>
    RightCenter,
}

public enum ThemeSetting
{
    System,
    Light,
    Dark,
}

/// <summary>
/// Imported executables, scripts and shortcuts start as <see cref="NeedsReview"/> and cannot run until the user
/// has reviewed them (docs/06). The state is persisted so it survives restarts.
/// </summary>
public enum ReviewState
{
    Trusted,
    NeedsReview,
}

public enum WindowShowState
{
    Normal,
    Maximized,
}
