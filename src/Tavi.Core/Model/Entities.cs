using System.Text.Json.Serialization;

namespace Tavi.Core.Model;

/// <summary>
/// Monitor-aware placement of a launched window. Bounds are logical (DIP) and relative to the work-area origin of the
/// monitor identified by its device name, so they survive DPI and arrangement changes. Never contains HWND or PID.
/// </summary>
public sealed record WindowPlacement(string? MonitorDevice, int X, int Y, int Width, int Height, WindowShowState State);

public enum PinIconKind
{
    /// <summary>Target's own window or shell icon (default).</summary>
    Default,
    /// <summary>Built-in Windows Segoe Fluent / MDL2 glyph (hex codepoint).</summary>
    WindowsGlyph,
    /// <summary>Built-in vector SVG icon with optional path and background colors.</summary>
    CustomSvg,
    /// <summary>Specific icon extracted from a local/UNC .exe, .dll or .ico file at <see cref="PinIcon.Index"/>.</summary>
    FileIcon,
}

/// <summary>Optional custom icon for a pin or workspace. Colors are hex strings (#RRGGBB or #AARRGGBB).</summary>
public sealed record PinIcon(
    PinIconKind Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PathColor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BackgroundColor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Index = null);

/// <summary>
/// A dock entry: either a launchable leaf or a group. Immutable; edit with <c>with</c> expressions or Tree operations.
/// Groups are virtual collections: only <see cref="Children"/> is meaningful for them.
/// </summary>
public sealed record Pin
{
    public required Guid Id { get; init; }
    public required ItemKind Kind { get; init; }
    public string Name { get; init; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkingDirectory { get; init; }
    public LaunchMode LaunchMode { get; init; } = LaunchMode.Normal;
    /// <summary>Optional DOMAIN\user or UPN suggestion for the credential prompt. Never a secret.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UsernameHint { get; init; }
    public bool AutoStart { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IconPath { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PinIcon? Icon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindowPlacement? Placement { get; init; }
    public ReviewState ReviewState { get; init; } = ReviewState.Trusted;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Pin>? Children { get; init; }

    [JsonIgnore]
    public bool IsGroup => Kind == ItemKind.Group;
}

public sealed record Workspace
{
    public required Guid Id { get; init; }
    public string Name { get; init; } = "";
    /// <summary>GUID of the bound native desktop; local only, stripped from exports. Null means unbound.</summary>
    public Guid? NativeDesktopId { get; init; }
    public bool AutoStartOnFirstActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PinIcon? Icon { get; init; }
    public IReadOnlyList<Pin> Pins { get; init; } = [];
}

public sealed record DockSettings
{
    public DockMode Mode { get; init; } = DockMode.Supplementary;
    public DockPlacement Placement { get; init; } = DockPlacement.BottomCenter;
    /// <summary>Optional AppBar work-area reservation. Off by default and not offered until proven (docs/04).</summary>
    public bool ReserveSpace { get; init; }
    public int IconSizeDip { get; init; } = 32;
    public int BottomGapDip { get; init; } = 10;
    public ThemeSetting Theme { get; init; } = ThemeSetting.System;
    /// <summary>Workspaces shown as dock shortcuts, in the order the user chose. Missing ids are ignored.</summary>
    public IReadOnlyList<Guid> WorkspaceShortcuts { get; init; } = [];
    /// <summary>Optional custom icon for the default Global workspace shortcut in the dock.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PinIcon? GlobalIcon { get; init; }

    /// <summary>
    /// Selects a display mode. Entering the taskbar-hidden mode docks the dock at the bottom: its edge guard, clock and
    /// taskbar toggle are laid out for the bottom edge (docs/04 mode C).
    /// </summary>
    public DockSettings WithMode(DockMode mode) =>
        mode == DockMode.TaskbarHidden && Mode != DockMode.TaskbarHidden
            ? this with { Mode = mode, Placement = DockPlacement.BottomCenter }
            : this with { Mode = mode };
}

public sealed record TaviConfig
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public DockSettings Dock { get; init; } = new();
    /// <summary>"system", "en" or "de".</summary>
    public string Language { get; init; } = "system";
    public IReadOnlyList<Pin> GlobalPins { get; init; } = [];
    public IReadOnlyList<Workspace> Workspaces { get; init; } = [];
}

/// <summary>Per-workspace launch behaviour used by the startup coordinator.</summary>
public sealed record StartupPolicy(bool AutoStartOnFirstActivation, TimeSpan EntryTimeout, bool Sequential = true)
{
    public static StartupPolicy For(Workspace workspace) => new(workspace.AutoStartOnFirstActivation, TimeSpan.FromSeconds(15));
}
