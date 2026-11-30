using Tavi.Application.Ports;
using Tavi.Core.Geometry;
using Tavi.Core.Model;
using Tavi.Core.Tree;

namespace Tavi.Application.Workspaces;

public enum DockItemKind
{
    /// <summary>Shows or hides the native taskbar. Only present in the taskbar-hidden mode, leftmost.</summary>
    TaskbarToggle,
    /// <summary>One-click workspace switch. Global is shown by default; additional workspaces can be added in Settings.</summary>
    WorkspaceShortcut,
    Pin,
    Group,
    Running,
    Separator,
    Settings,
}

/// <summary>Reorderable dock section delimited by vertical separators.</summary>
public enum DockSection
{
    None,
    WorkspaceShortcuts,
    GlobalPins,
    WorkspacePins,
}

/// <summary>One slot in the dock. <see cref="Windows"/> is only filled for running items and is volatile.</summary>
public sealed record DockItem(
    DockItemKind Kind,
    string Key,
    string Label,
    Pin? Pin = null,
    bool IsRunning = false,
    IReadOnlyList<nint>? Windows = null,
    string? ImagePath = null,
    Guid? WorkspaceId = null,
    DockSection Section = DockSection.None,
    PinIcon? Icon = null);

public sealed record DockModel(IReadOnlyList<DockItem> Items, DockContent Content);

/// <summary>
/// A running indicator is shown only on positive evidence: an executable pin whose full path equals the image path of a
/// window on the current desktop, or a folder pin whose base path equals or contains the open Explorer window's folder
/// path (from Shell <c>IShellWindows</c>). Associations, scripts and shortcuts have no reliable identity, so they never
/// claim to be running.
/// </summary>
public static class RunningMatcher
{
    public static bool Matches(Pin pin, TrackedWindow window)
    {
        if (pin.Kind == ItemKind.Folder) return FolderMatchLength(pin, window) > 0;
        if (pin.Kind != ItemKind.Executable || string.IsNullOrWhiteSpace(pin.Target) || window.ImagePath is null) return false;
        try
        {
            if (!Path.IsPathFullyQualified(pin.Target)) return false;
            return string.Equals(Path.GetFullPath(pin.Target), window.ImagePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the normalized base-path length if <paramref name="window"/> is an Explorer window showing
    /// <paramref name="pin"/>'s folder or any subfolder under it; otherwise 0.
    /// </summary>
    public static int FolderMatchLength(Pin pin, TrackedWindow window)
    {
        if (pin.Kind != ItemKind.Folder || string.IsNullOrWhiteSpace(pin.Target) || string.IsNullOrWhiteSpace(window.FolderPath))
            return 0;

        var basePath = NormalizeFolderPath(pin.Target);
        var currentPath = NormalizeFolderPath(window.FolderPath);
        if (basePath is null || currentPath is null) return 0;

        if (string.Equals(currentPath, basePath, StringComparison.OrdinalIgnoreCase))
            return basePath.Length;

        var prefix = basePath.EndsWith('\\') ? basePath : basePath + "\\";
        return currentPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? basePath.Length : 0;
    }

    private static string? NormalizeFolderPath(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return null;
            var full = Path.GetFullPath(path).Replace('/', '\\');
            if (full.Length == 3 && full[1] == ':' && full[2] == '\\') return full;
            return full.TrimEnd('\\');
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether an open window matches the security context of a requested launch mode (docs/05).
    /// Normal starts reuse only ordinary same-user windows. Elevated and other-user starts may reuse a running window
    /// outside the normal context (Tavi runs unelevated and cannot read foreign/elevated tokens, so both surface as
    /// not-same-user / elevated). Network-only credentials belong to a specific process and are never reused.
    /// </summary>
    public static bool MatchesContext(TrackedWindow window, LaunchMode mode) => mode switch
    {
        LaunchMode.Normal => window.SameUser && !window.IsElevated,
        LaunchMode.Elevated => window.IsElevated,
        LaunchMode.OtherUser or LaunchMode.OtherUserElevated => !window.SameUser,
        _ => false,
    };
}

/// <summary>Pure projection from application state and tracked windows to what the dock shows.</summary>
public static class DockProjector
{
    public const string TaskbarToggleKey = "taskbar-toggle";
    public const string SettingsKey = "settings";
    /// <summary>Global has no workspace. This id in <c>dock.workspaceShortcuts</c> is its default dock shortcut.</summary>
    public static readonly Guid GlobalShortcutId = Guid.Empty;

    public static DockModel Project(AppState state, IReadOnlyList<TrackedWindow> windows, DockMode mode, string globalLabel, string settingsLabel, string taskbarLabel = "")
    {
        var current = state.CurrentDesktopId;
        // With no desktop service every window counts as "here"; otherwise only windows positively on the current desktop.
        var here = windows.Where(w => current is null || w.DesktopId == current).ToList();

        var items = new List<DockItem>();
        // The taskbar-hidden mode has no native taskbar to switch windows with, so its unpinned windows share the same slot as Primary.
        if (mode == DockMode.TaskbarHidden)
        {
            items.Add(new DockItem(DockItemKind.TaskbarToggle, TaskbarToggleKey, taskbarLabel));
            items.Add(new DockItem(DockItemKind.Separator, "sep-taskbar", ""));
        }

        // Global is shown by default; additional workspace shortcuts keep the user's chosen order. Missing workspaces are skipped.
        var byId = state.Config.Workspaces.ToDictionary(w => w.Id);
        var shortcutIds = state.Config.Dock.WorkspaceShortcuts.Contains(GlobalShortcutId)
            ? state.Config.Dock.WorkspaceShortcuts
            : [GlobalShortcutId, .. state.Config.Dock.WorkspaceShortcuts];
        var shortcutCount = 0;
        foreach (var id in shortcutIds)
        {
            if (id == GlobalShortcutId)
            {
                items.Add(new DockItem(DockItemKind.WorkspaceShortcut, "ws-global", globalLabel, IsRunning: state.ActiveWorkspaceId is null, WorkspaceId: GlobalShortcutId, Section: DockSection.WorkspaceShortcuts, Icon: state.Config.Dock.GlobalIcon));
                shortcutCount++;
            }
            else if (byId.TryGetValue(id, out var shortcut))
            {
                items.Add(new DockItem(DockItemKind.WorkspaceShortcut, "ws-" + shortcut.Id.ToString("N"), shortcut.Name, IsRunning: shortcut.Id == state.ActiveWorkspaceId, WorkspaceId: shortcut.Id, Section: DockSection.WorkspaceShortcuts, Icon: shortcut.Icon));
                shortcutCount++;
            }
        }

        if (shortcutCount > 0) items.Add(new DockItem(DockItemKind.Separator, "sep-workspaces", ""));

        var claimed = new HashSet<nint>();
        var workspacePins = state.ActiveWorkspace is { } ws ? ws.Pins : [];
        // When nested folder pins exist (e.g. \\server\share and \\server\share\sub), each Explorer window matches only
        // the pin(s) with the most specific (longest) matching base path.
        var allVisibleFolders = PinTree.Flatten(state.Config.GlobalPins).Concat(PinTree.Flatten(workspacePins))
            .Where(p => p.Kind == ItemKind.Folder)
            .ToList();
        var bestFolderMatch = new Dictionary<nint, int>();
        if (allVisibleFolders.Count > 0)
        {
            foreach (var w in here)
            {
                if (string.IsNullOrWhiteSpace(w.FolderPath)) continue;
                var best = 0;
                foreach (var folderPin in allVisibleFolders)
                {
                    var len = RunningMatcher.FolderMatchLength(folderPin, w);
                    if (len > best) best = len;
                }

                if (best > 0) bestFolderMatch[w.Hwnd] = best;
            }
        }

        IEnumerable<DockItem> Project(IEnumerable<Pin> pins, DockSection section) => pins.Select(pin => ProjectPin(pin, here, claimed, bestFolderMatch, section));

        var global = Project(state.Config.GlobalPins, DockSection.GlobalPins).ToList();
        var workspace = Project(workspacePins, DockSection.WorkspacePins).ToList();
        items.AddRange(global);
        if (global.Count > 0 && workspace.Count > 0) items.Add(new DockItem(DockItemKind.Separator, "sep-pins", ""));
        items.AddRange(workspace);

        if (items.Count > 0 && items[^1].Kind != DockItemKind.Separator)
            items.Add(new DockItem(DockItemKind.Separator, "sep-settings", ""));
        // One button, directly left of Settings. Its menu lists every window of this desktop; pins keep their own icons.
        if ((mode is DockMode.Primary or DockMode.TaskbarHidden) && here.Count > 0)
            items.Add(new DockItem(DockItemKind.Running, "open-programs", "", Windows: here.Select(w => w.Hwnd).ToList()));
        items.Add(new DockItem(DockItemKind.Settings, SettingsKey, settingsLabel));
        var separators = items.Count(i => i.Kind == DockItemKind.Separator);
        return new DockModel(items, new DockContent(items.Count - separators, separators));
    }

    private static DockItem ProjectPin(Pin pin, List<TrackedWindow> here, HashSet<nint> claimed, Dictionary<nint, int> bestFolderMatch, DockSection section)
    {
        var matches = PinTree.Flatten([pin]).Where(p => !p.IsGroup).SelectMany(p => here.Where(w =>
            p.Kind == ItemKind.Folder
                ? bestFolderMatch.TryGetValue(w.Hwnd, out var best) && RunningMatcher.FolderMatchLength(p, w) == best
                : RunningMatcher.Matches(p, w)))
            .DistinctBy(w => w.Hwnd)
            .ToList();
        foreach (var w in matches) claimed.Add(w.Hwnd);
        return new DockItem(pin.IsGroup ? DockItemKind.Group : DockItemKind.Pin, pin.Id.ToString("N"), pin.Name, pin, matches.Count > 0, matches.Select(w => w.Hwnd).ToList(), Section: section);
    }
}
