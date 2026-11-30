using Tavi.Core.Launch;
using Tavi.Core.Model;

namespace Tavi.Core.Validation;

public sealed record ValidationIssue(string Code, string Path, string Message);

public sealed record ValidationResult(IReadOnlyList<ValidationIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
    public static ValidationResult Valid { get; } = new([]);
}

/// <summary>Which launch modes exist for which kind (docs/05 table). Single source for validator, planner and editor.</summary>
public static class KindModes
{
    public static bool IsAllowed(ItemKind kind, LaunchMode mode) => kind switch
    {
        ItemKind.Executable or ItemKind.Script or ItemKind.Shortcut => true,
        // Associations and Explorer cannot run under another identity or elevated (docs/05).
        _ => mode == LaunchMode.Normal,
    };

    public static IEnumerable<LaunchMode> Allowed(ItemKind kind) => Enum.GetValues<LaunchMode>().Where(m => IsAllowed(kind, m));
}

/// <summary>Pure structural and safety validation of a configuration, run before every save and for every import.</summary>
public static class ConfigValidator
{
    public static ValidationResult Validate(TaviConfig config)
    {
        var issues = new List<ValidationIssue>();
        void Add(string code, string path, string message) => issues.Add(new ValidationIssue(code, path, message));

        if (config.SchemaVersion != TaviConfig.CurrentSchemaVersion)
            Add("schemaVersion", "schemaVersion", $"Unsupported schema version {config.SchemaVersion}.");
        if (config.Language is not ("system" or "en" or "de"))
            Add("language", "language", "Language must be system, en or de.");

        ValidateDock(config.Dock, Add);

        var ids = new HashSet<Guid>();
        var total = 0;

        if (config.Workspaces.Count > Limits.MaxWorkspaces) Add("tooManyWorkspaces", "workspaces", $"At most {Limits.MaxWorkspaces} workspaces.");

        ValidatePins(config.GlobalPins, "globalPins", 1, ids, ref total, Add);

        var desktopIds = new HashSet<Guid>();
        for (var i = 0; i < config.Workspaces.Count; i++)
        {
            var ws = config.Workspaces[i];
            var path = $"workspaces[{i}]";
            if (ws.Id == Guid.Empty || !ids.Add(ws.Id)) Add("duplicateId", path + ".id", "Workspace id is empty or not unique.");
            if (string.IsNullOrWhiteSpace(ws.Name) || ws.Name.Length > Limits.MaxNameLength) Add("name", path + ".name", "Workspace name is required and bounded.");
            if (ws.NativeDesktopId is { } d && (d == Guid.Empty || !desktopIds.Add(d))) Add("duplicateBinding", path + ".nativeDesktopId", "A native desktop can be bound to one workspace only.");
            if (ws.Icon is { } wsIcon) ValidateIcon(wsIcon, path + ".icon", Add);
            ValidatePins(ws.Pins, path + ".pins", 1, ids, ref total, Add);
        }

        if (total > Limits.MaxEntries) Add("tooManyEntries", "", $"At most {Limits.MaxEntries} entries in total.");
        return issues.Count == 0 ? ValidationResult.Valid : new ValidationResult(issues);
    }

    private static void ValidateDock(DockSettings dock, Action<string, string, string> add)
    {
        if (!Enum.IsDefined(dock.Mode)) add("dockMode", "dock.mode", "Unknown dock mode.");
        if (!Enum.IsDefined(dock.Placement)) add("dockPlacement", "dock.placement", "Unknown placement.");
        if (!Enum.IsDefined(dock.Theme)) add("theme", "dock.theme", "Unknown theme.");
        if (dock.IconSizeDip is < 12 or > 32) add("iconSize", "dock.iconSizeDip", "Icon size must be 12 to 32 DIP.");
        if (dock.BottomGapDip is < 0 or > 100) add("bottomGap", "dock.bottomGapDip", "Bottom gap must be 0 to 100 DIP.");
        if (dock.WorkspaceShortcuts.Count > Limits.MaxWorkspaces) add("dockShortcut", "dock.workspaceShortcuts", "Too many workspace shortcuts.");
        // Guid.Empty is Global, which is not a workspace. Any other id may be missing and is ignored when drawing the dock.
        var seen = new HashSet<Guid>();
        if (dock.WorkspaceShortcuts.Any(id => !seen.Add(id)))
            add("dockShortcut", "dock.workspaceShortcuts", "A workspace shortcut is repeated.");
        if (dock.GlobalIcon is { } globalIcon) ValidateIcon(globalIcon, "dock.globalIcon", add);
    }

    private static void ValidatePins(IReadOnlyList<Pin> pins, string path, int depth, HashSet<Guid> ids, ref int total, Action<string, string, string> add)
    {
        if (depth > Limits.MaxDepth) { add("tooDeep", path, $"Nesting deeper than {Limits.MaxDepth} levels."); return; }
        for (var i = 0; i < pins.Count; i++)
        {
            total++;
            var pin = pins[i];
            var p = $"{path}[{i}]";
            if (pin.Id == Guid.Empty || !ids.Add(pin.Id)) add("duplicateId", p + ".id", "Entry id is empty or not unique.");
            ValidatePin(pin, p, add);
            if (pin.IsGroup && pin.Children is { Count: > 0 } children)
                ValidatePins(children, p + ".children", depth + 1, ids, ref total, add);
        }
    }

    public static ValidationResult ValidatePin(Pin pin)
    {
        var issues = new List<ValidationIssue>();
        ValidatePin(pin, "pin", (c, p, m) => issues.Add(new ValidationIssue(c, p, m)));
        return issues.Count == 0 ? ValidationResult.Valid : new ValidationResult(issues);
    }

    private static void ValidatePin(Pin pin, string p, Action<string, string, string> add)
    {
        if (!Enum.IsDefined(pin.Kind)) { add("kind", p + ".kind", "Unknown kind."); return; }
        if (!Enum.IsDefined(pin.LaunchMode)) { add("launchMode", p + ".launchMode", "Unknown launch mode."); return; }
        if (!Enum.IsDefined(pin.ReviewState)) add("reviewState", p + ".reviewState", "Unknown review state.");
        if (pin.Name.Length > Limits.MaxNameLength) add("name", p + ".name", "Name is too long.");
        if (pin.Name.Any(char.IsControl)) add("name", p + ".name", "Name contains control characters.");

        if (!KindModes.IsAllowed(pin.Kind, pin.LaunchMode))
            add("modeNotAllowed", p + ".launchMode", $"{pin.LaunchMode} is not available for {pin.Kind} entries.");

        if (pin.UsernameHint is { } hint)
        {
            if (hint.Length > Limits.MaxUsernameHintLength || hint.Any(char.IsControl) || hint.Contains(':'))
                add("usernameHint", p + ".usernameHint", "Username hint must be a short DOMAIN\\user or UPN without secrets.");
        }

        if (pin.Icon is { } customIcon) ValidateIcon(customIcon, p + ".icon", add);

        if (pin.IsGroup)
        {
            if (pin.Children is null) add("children", p + ".children", "A group requires a children list.");
            if (pin.Target is not null || pin.WorkingDirectory is not null || pin.Arguments.Count > 0 || pin.UsernameHint is not null
                || pin.AutoStart || pin.Placement is not null || pin.LaunchMode != LaunchMode.Normal)
                add("groupLeafFields", p, "A group has children only; it has no target, arguments, mode or startup flag.");
            return;
        }

        if (pin.Children is not null) add("children", p + ".children", "Only groups have children.");
        ValidateTarget(pin, p, add);

        if (pin.Arguments.Count > Limits.MaxArguments) add("arguments", p + ".arguments", "Too many arguments.");
        foreach (var a in pin.Arguments)
        {
            if (a.Length > Limits.MaxArgumentLength || a.Contains('\0')) { add("arguments", p + ".arguments", "An argument is too long or contains NUL."); break; }
        }

        if (pin.WorkingDirectory is { } wd && !PathClassifier.IsAbsoluteFilePath(wd))
            add("workingDirectory", p + ".workingDirectory", "Working directory must be an absolute local or UNC path.");
        if (pin.IconPath is { } icon && !PathClassifier.IsAbsoluteFilePath(icon))
            add("iconPath", p + ".iconPath", "Icon path must be an absolute local or UNC path.");
        if (pin.Placement is { } pl && (pl.Width is <= 0 or > 20000 || pl.Height is <= 0 or > 20000 || Math.Abs(pl.X) > 100000 || Math.Abs(pl.Y) > 100000 || !Enum.IsDefined(pl.State)))
            add("placement", p + ".placement", "Placement bounds are out of range.");
        if (pin.Kind == ItemKind.Shortcut && pin.LaunchMode != LaunchMode.Normal && pin.Target is { } t && WindowsPath.HasExtension(t, ".url"))
            add("modeNotAllowed", p + ".launchMode", ".url shortcuts can only be opened normally.");
    }

    private static void ValidateIcon(PinIcon icon, string p, Action<string, string, string> add)
    {
        if (!Enum.IsDefined(icon.Kind)) { add("icon", p + ".kind", "Unknown icon kind."); return; }
        switch (icon.Kind)
        {
            case PinIconKind.WindowsGlyph:
                if (!IconCatalog.IsValidGlyphKey(icon.Key)) add("icon", p + ".key", "Windows icon key must be a valid glyph codepoint.");
                break;
            case PinIconKind.CustomSvg:
                if (IconCatalog.FindCustomSvg(icon.Key) is null) add("icon", p + ".key", "Unknown SVG icon key.");
                if (icon.PathColor is not null && !IconCatalog.IsValidHexColor(icon.PathColor))
                    add("icon", p + ".pathColor", "Path color must be a #RRGGBB or #AARRGGBB hex value.");
                if (icon.BackgroundColor is not null && !IconCatalog.IsValidHexColor(icon.BackgroundColor))
                    add("icon", p + ".backgroundColor", "Background color must be a #RRGGBB or #AARRGGBB hex value.");
                break;
            case PinIconKind.FileIcon:
                if (string.IsNullOrWhiteSpace(icon.Key) || !PathClassifier.IsAbsoluteFilePath(icon.Key))
                    add("icon", p + ".key", "Icon file must be an absolute local or UNC path.");
                if (icon.Index is < 0)
                    add("icon", p + ".index", "Icon index must be non-negative.");
                break;
        }
    }

    private static void ValidateTarget(Pin pin, string p, Action<string, string, string> add)
    {
        var target = pin.Target;
        if (string.IsNullOrWhiteSpace(target)) { add("target", p + ".target", "A target is required."); return; }
        if (target.Length > Limits.MaxTargetLength) { add("target", p + ".target", "Target is too long."); return; }

        if (pin.Kind == ItemKind.Url)
        {
            if (!PathClassifier.IsHttpUrl(target)) add("target", p + ".target", "Only http and https URLs without credentials are allowed.");
            return;
        }

        var kind = PathClassifier.Classify(target);
        if (kind is not (TargetKind.LocalAbsolute or TargetKind.Unc))
        {
            var why = kind switch
            {
                TargetKind.Relative => "relative paths are not allowed",
                TargetKind.Device => "device paths are not allowed",
                TargetKind.UriScheme => "URI schemes are not allowed",
                _ => "the path contains invalid characters",
            };
            add("target", p + ".target", $"Target rejected: {why}.");
            return;
        }

        var ok = pin.Kind switch
        {
            ItemKind.Executable => WindowsPath.HasExtension(target, ".exe"),
            ItemKind.Script => WindowsPath.HasExtension(target, ".ps1"),
            ItemKind.Shortcut => WindowsPath.HasExtension(target, ".lnk", ".url"),
            ItemKind.Rdp => WindowsPath.HasExtension(target, ".rdp"),
            _ => true,
        };
        if (!ok) add("targetExtension", p + ".target", $"The file type does not match a {pin.Kind} entry.");

        if (pin.Kind == ItemKind.Executable && ok)
        {
            try { _ = CommandLineEncoder.Encode(target, pin.Arguments); }
            catch (ArgumentException) { add("arguments", p + ".arguments", "The command line would exceed the Windows limit."); }
        }
    }
}
