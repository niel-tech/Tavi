using Tavi.Core.Model;
using Tavi.Core.Tree;
using Tavi.Core.Validation;

namespace Tavi.Core.Serialization;

public sealed record ExportOptions(bool StripNativeBindings = true, bool StripUsernameHints = false);

/// <param name="Reason">"localPath" or "usernameHint": things the user must look at before sharing the file.</param>
public sealed record ExportReviewItem(Guid PinId, string Name, string Reason, string Detail);

public sealed record ExportPackage(string Json, IReadOnlyList<ExportReviewItem> ReviewItems);

public sealed record ImportConflict(string Kind, string Description);

public sealed record ImportPreview(
    bool IsValid,
    TaviConfig? Config,
    IReadOnlyList<ValidationIssue> Issues,
    IReadOnlyList<ImportConflict> Conflicts,
    int EntryCount,
    int NeedsReviewCount,
    string? ParseError);

/// <summary>
/// Export, import preview and the two import strategies. Nothing here touches the disk or the network: imported entries
/// are only data, never probed and never executed (docs/06).
/// </summary>
public static class ConfigPortability
{
    public static ExportPackage Export(TaviConfig config, ExportOptions? options = null)
    {
        options ??= new ExportOptions();
        var items = new List<ExportReviewItem>();
        foreach (var pin in ConfigTree.AllPins(config).Where(p => !p.IsGroup))
        {
            if (pin.UsernameHint is { } hint && !options.StripUsernameHints) items.Add(new ExportReviewItem(pin.Id, pin.Name, "usernameHint", hint));
            if (pin.Target is { } t && PathClassifier.Classify(t) == TargetKind.LocalAbsolute) items.Add(new ExportReviewItem(pin.Id, pin.Name, "localPath", t));
        }

        var portable = config with
        {
            Workspaces = config.Workspaces.Select(w => w with
            {
                NativeDesktopId = options.StripNativeBindings ? null : w.NativeDesktopId,
                Pins = StripHints(w.Pins, options),
            }).ToList(),
            GlobalPins = StripHints(config.GlobalPins, options),
        };
        return new ExportPackage(ConfigSerializer.Serialize(portable), items);
    }

    private static List<Pin> StripHints(IReadOnlyList<Pin> pins, ExportOptions options) => pins.Select(p => p with
    {
        UsernameHint = options.StripUsernameHints ? null : p.UsernameHint,
        Children = p.Children is null ? null : StripHints(p.Children, options),
    }).ToList();

    public static ImportPreview Preview(TaviConfig current, string json)
    {
        var parsed = ConfigSerializer.Deserialize(json);
        if (!parsed.Success) return new ImportPreview(false, null, [], [], 0, 0, parsed.Error!.Message);

        var imported = parsed.Value!;
        var validation = ConfigValidator.Validate(imported);
        var conflicts = new List<ImportConflict>();
        foreach (var ws in imported.Workspaces.Where(w => current.Workspaces.Any(c => string.Equals(c.Name, w.Name, StringComparison.OrdinalIgnoreCase))))
            conflicts.Add(new ImportConflict("workspaceName", $"A workspace named \"{ws.Name}\" already exists."));
        var existingIds = ConfigTree.AllPins(current).Select(p => p.Id).Concat(current.Workspaces.Select(w => w.Id)).ToHashSet();
        var clashing = ConfigTree.AllPins(imported).Count(p => existingIds.Contains(p.Id)) + imported.Workspaces.Count(w => existingIds.Contains(w.Id));
        if (clashing > 0) conflicts.Add(new ImportConflict("id", $"{clashing} entries share ids with existing ones; merge assigns new ids."));

        var all = ConfigTree.AllPins(imported).ToList();
        return new ImportPreview(validation.IsValid, imported, validation.Issues, conflicts, all.Count, all.Count(RequiresReview), null);
    }

    /// <summary>Appends the imported entries to the current configuration with new ids, review required, no bindings.</summary>
    public static Result<TaviConfig> Merge(TaviConfig current, TaviConfig imported)
    {
        var sanitized = Sanitize(imported);
        var merged = current with
        {
            GlobalPins = [.. current.GlobalPins, .. sanitized.GlobalPins.Select(PinTree.CopyWithNewIds)],
            Workspaces =
            [
                .. current.Workspaces,
                .. sanitized.Workspaces.Select(w => w with { Id = Guid.NewGuid(), NativeDesktopId = null, Pins = w.Pins.Select(PinTree.CopyWithNewIds).ToList() }),
            ],
        };
        var validation = ConfigValidator.Validate(merged);
        return validation.IsValid ? Result<TaviConfig>.Ok(merged) : Result<TaviConfig>.Fail("invalid", validation.Issues[0].Message);
    }

    /// <summary>Replaces everything except the machine-local dock settings; the caller must back up the old file first.</summary>
    public static Result<TaviConfig> Replace(TaviConfig current, TaviConfig imported)
    {
        var replaced = Sanitize(imported) with { Dock = current.Dock, Language = current.Language };
        var validation = ConfigValidator.Validate(replaced);
        return validation.IsValid ? Result<TaviConfig>.Ok(replaced) : Result<TaviConfig>.Fail("invalid", validation.Issues[0].Message);
    }

    public static TaviConfig MarkReviewed(TaviConfig config, Guid pinId)
    {
        var found = ConfigTree.Find(config, pinId);
        if (found is null) return config;
        var updated = ConfigTree.Update(config, found.Value.Pin with { ReviewState = ReviewState.Trusted });
        return updated.Success ? updated.Value! : config;
    }

    public static bool RequiresReview(Pin pin) =>
        pin.Kind is ItemKind.Executable or ItemKind.Script or ItemKind.Shortcut or ItemKind.File or ItemKind.Rdp;

    /// <summary>Clears every flag that could make imported data act on its own.</summary>
    private static TaviConfig Sanitize(TaviConfig config) => config with
    {
        GlobalPins = SanitizePins(config.GlobalPins),
        Workspaces = config.Workspaces.Select(w => w with
        {
            NativeDesktopId = null,
            AutoStartOnFirstActivation = false,
            Pins = SanitizePins(w.Pins),
        }).ToList(),
    };

    private static List<Pin> SanitizePins(IReadOnlyList<Pin> pins) => pins.Select(p => p with
    {
        AutoStart = false,
        ReviewState = p.IsGroup || !RequiresReview(p) ? p.ReviewState : ReviewState.NeedsReview,
        Children = p.Children is null ? null : SanitizePins(p.Children),
    }).ToList();
}
