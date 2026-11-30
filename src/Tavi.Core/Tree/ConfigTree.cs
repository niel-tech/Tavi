using Tavi.Core.Model;

namespace Tavi.Core.Tree;

/// <summary>Where a pin lives: the global list (<see cref="WorkspaceId"/> null) or a workspace, optionally inside a group.</summary>
public sealed record PinLocation(Guid? WorkspaceId, Guid? ParentGroupId = null);

/// <summary>Configuration-level tree operations across the global list and all workspaces.</summary>
public static class ConfigTree
{
    public static IReadOnlyList<Pin>? GetRoots(TaviConfig config, Guid? workspaceId) =>
        workspaceId is null ? config.GlobalPins : config.Workspaces.FirstOrDefault(w => w.Id == workspaceId)?.Pins;

    public static TaviConfig WithRoots(TaviConfig config, Guid? workspaceId, IReadOnlyList<Pin> roots) =>
        workspaceId is null
            ? config with { GlobalPins = roots }
            : config with { Workspaces = config.Workspaces.Select(w => w.Id == workspaceId ? w with { Pins = roots } : w).ToList() };

    public static (Guid? WorkspaceId, Pin Pin)? Find(TaviConfig config, Guid pinId)
    {
        var global = PinTree.Find(config.GlobalPins, pinId);
        if (global is not null) return (null, global);
        foreach (var ws in config.Workspaces)
        {
            var pin = PinTree.Find(ws.Pins, pinId);
            if (pin is not null) return (ws.Id, pin);
        }

        return null;
    }

    public static IEnumerable<Pin> AllPins(TaviConfig config) =>
        PinTree.Flatten(config.GlobalPins).Concat(config.Workspaces.SelectMany(w => PinTree.Flatten(w.Pins)));

    public static int TotalEntries(TaviConfig config) => PinTree.Count(config.GlobalPins) + config.Workspaces.Sum(w => PinTree.Count(w.Pins));

    public static Result<TaviConfig> Add(TaviConfig config, PinLocation target, int index, Pin pin)
    {
        if (TotalEntries(config) + PinTree.Count([pin]) > Limits.MaxEntries)
            return Result<TaviConfig>.Fail("tooManyEntries", $"At most {Limits.MaxEntries} entries are allowed.");
        if (AllPins(config).Any(p => PinTree.Flatten([pin]).Any(n => n.Id == p.Id)))
            return Result<TaviConfig>.Fail("duplicateId", "An entry with this id already exists.");
        var roots = GetRoots(config, target.WorkspaceId);
        if (roots is null) return Result<TaviConfig>.Fail("workspaceNotFound", "The workspace does not exist.");
        var inserted = PinTree.Insert(roots, target.ParentGroupId, index, pin);
        return inserted.Success ? Result<TaviConfig>.Ok(WithRoots(config, target.WorkspaceId, inserted.Value!)) : Result<TaviConfig>.Fail(inserted.Error!);
    }

    public static Result<TaviConfig> Remove(TaviConfig config, Guid pinId)
    {
        var found = Find(config, pinId);
        if (found is null) return Result<TaviConfig>.Fail("notFound", "The entry does not exist.");
        var removed = PinTree.Remove(GetRoots(config, found.Value.WorkspaceId)!, pinId, out _);
        return removed.Success ? Result<TaviConfig>.Ok(WithRoots(config, found.Value.WorkspaceId, removed.Value!)) : Result<TaviConfig>.Fail(removed.Error!);
    }

    public static Result<TaviConfig> Update(TaviConfig config, Pin pin)
    {
        var found = Find(config, pin.Id);
        if (found is null) return Result<TaviConfig>.Fail("notFound", "The entry does not exist.");
        var updated = PinTree.Update(GetRoots(config, found.Value.WorkspaceId)!, pin);
        return updated.Success ? Result<TaviConfig>.Ok(WithRoots(config, found.Value.WorkspaceId, updated.Value!)) : Result<TaviConfig>.Fail(updated.Error!);
    }

    /// <summary>Moves a pin (keeping its ids). Refuses a target inside the moved subtree so no cycle can arise.</summary>
    public static Result<TaviConfig> Move(TaviConfig config, Guid pinId, PinLocation target, int index)
    {
        var found = Find(config, pinId);
        if (found is null) return Result<TaviConfig>.Fail("notFound", "The entry does not exist.");
        if (target.ParentGroupId is { } parent && PinTree.IsSelfOrDescendant(found.Value.Pin, parent))
            return Result<TaviConfig>.Fail("cycle", "A group cannot be moved into itself or one of its descendants.");

        var removed = Remove(config, pinId);
        if (!removed.Success) return removed;
        var added = Add(removed.Value!, target, index, found.Value.Pin);
        return added.Success ? added : Result<TaviConfig>.Fail(added.Error!);
    }

    /// <summary>Copies a pin recursively with new ids. Copying into the copy's own subtree is impossible because ids are new.</summary>
    public static Result<TaviConfig> Copy(TaviConfig config, Guid pinId, PinLocation target, int index)
    {
        var found = Find(config, pinId);
        return found is null
            ? Result<TaviConfig>.Fail("notFound", "The entry does not exist.")
            : Add(config, target, index, PinTree.CopyWithNewIds(found.Value.Pin));
    }

    public static Result<TaviConfig> Reorder(TaviConfig config, Guid pinId, int newIndex)
    {
        var found = Find(config, pinId);
        if (found is null) return Result<TaviConfig>.Fail("notFound", "The entry does not exist.");
        var r = PinTree.Reorder(GetRoots(config, found.Value.WorkspaceId)!, pinId, newIndex);
        return r.Success ? Result<TaviConfig>.Ok(WithRoots(config, found.Value.WorkspaceId, r.Value!)) : Result<TaviConfig>.Fail(r.Error!);
    }
}
