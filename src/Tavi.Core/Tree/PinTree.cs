using Tavi.Core.Model;

namespace Tavi.Core.Tree;

/// <summary>
/// Pure, immutable operations on an ordered pin tree. Every operation returns a new list or a typed error; none mutates
/// its input. Index arguments are the final position after the operation.
/// </summary>
public static class PinTree
{
    public static int Count(IEnumerable<Pin> pins) => pins.Sum(p => 1 + (p.Children is null ? 0 : Count(p.Children)));

    /// <summary>Number of levels; roots are level 1 and an empty list has depth 0.</summary>
    public static int Depth(IReadOnlyList<Pin> pins) =>
        pins.Count == 0 ? 0 : pins.Max(p => 1 + (p.Children is { Count: > 0 } c ? Depth(c) : 0));

    public static IEnumerable<Pin> Flatten(IEnumerable<Pin> pins)
    {
        foreach (var p in pins)
        {
            yield return p;
            if (p.Children is not null)
            {
                foreach (var c in Flatten(p.Children)) yield return c;
            }
        }
    }

    public static Pin? Find(IEnumerable<Pin> roots, Guid id) => Flatten(roots).FirstOrDefault(p => p.Id == id);

    public static bool IsSelfOrDescendant(Pin ancestor, Guid id) => Flatten([ancestor]).Any(p => p.Id == id);

    /// <summary>Level of the pin: roots are 1. Zero when not found.</summary>
    public static int LevelOf(IReadOnlyList<Pin> roots, Guid id, int level = 1)
    {
        foreach (var p in roots)
        {
            if (p.Id == id) return level;
            if (p.Children is { Count: > 0 } c)
            {
                var found = LevelOf(c, id, level + 1);
                if (found > 0) return found;
            }
        }

        return 0;
    }

    public static bool TryLocate(IReadOnlyList<Pin> roots, Guid id, out Guid? parentId, out int index)
    {
        parentId = null; index = -1;
        return Locate(roots, null, id, ref parentId, ref index);
    }

    private static bool Locate(IReadOnlyList<Pin> list, Guid? parent, Guid id, ref Guid? parentId, ref int index)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Id == id) { parentId = parent; index = i; return true; }
            if (list[i].Children is { Count: > 0 } c && Locate(c, list[i].Id, id, ref parentId, ref index)) return true;
        }

        return false;
    }

    public static Result<IReadOnlyList<Pin>> Insert(IReadOnlyList<Pin> roots, Guid? parentId, int index, Pin pin)
    {
        if (Flatten(roots).Any(p => Flatten([pin]).Any(n => n.Id == p.Id)))
            return Result<IReadOnlyList<Pin>>.Fail("duplicateId", "An entry with this id already exists.");

        var parentLevel = 0;
        if (parentId is { } pid)
        {
            var parent = Find(roots, pid);
            if (parent is null) return Result<IReadOnlyList<Pin>>.Fail("parentNotFound", "The target group does not exist.");
            if (!parent.IsGroup) return Result<IReadOnlyList<Pin>>.Fail("notAGroup", "The target is not a group.");
            parentLevel = LevelOf(roots, pid);
        }

        if (parentLevel + Depth([pin]) > Limits.MaxDepth)
            return Result<IReadOnlyList<Pin>>.Fail("tooDeep", $"Nesting deeper than {Limits.MaxDepth} levels is not allowed.");

        var edited = WithList(roots, parentId, list => list.Insert(Math.Clamp(index, 0, list.Count), pin));
        return edited is null
            ? Result<IReadOnlyList<Pin>>.Fail("parentNotFound", "The target group does not exist.")
            : Result<IReadOnlyList<Pin>>.Ok(edited);
    }

    public static Result<IReadOnlyList<Pin>> Remove(IReadOnlyList<Pin> roots, Guid id, out Pin? removed)
    {
        removed = Find(roots, id);
        if (removed is null || !TryLocate(roots, id, out var parent, out var index))
            return Result<IReadOnlyList<Pin>>.Fail("notFound", "The entry does not exist.");
        var edited = WithList(roots, parent, list => list.RemoveAt(index));
        return Result<IReadOnlyList<Pin>>.Ok(edited!);
    }

    /// <summary>Replaces the entry with the same id; for groups the children of <paramref name="updated"/> are used.</summary>
    public static Result<IReadOnlyList<Pin>> Update(IReadOnlyList<Pin> roots, Pin updated)
    {
        if (!TryLocate(roots, updated.Id, out var parent, out var index))
            return Result<IReadOnlyList<Pin>>.Fail("notFound", "The entry does not exist.");
        var edited = WithList(roots, parent, list => list[index] = updated);
        return Result<IReadOnlyList<Pin>>.Ok(edited!);
    }

    public static Result<IReadOnlyList<Pin>> Reorder(IReadOnlyList<Pin> roots, Guid id, int newIndex)
    {
        if (!TryLocate(roots, id, out var parent, out var index))
            return Result<IReadOnlyList<Pin>>.Fail("notFound", "The entry does not exist.");
        var edited = WithList(roots, parent, list =>
        {
            var item = list[index];
            list.RemoveAt(index);
            list.Insert(Math.Clamp(newIndex, 0, list.Count), item);
        });
        return Result<IReadOnlyList<Pin>>.Ok(edited!);
    }

    /// <summary>Deep copy with freshly generated ids for the pin and all descendants.</summary>
    public static Pin CopyWithNewIds(Pin pin) => pin with
    {
        Id = Guid.NewGuid(),
        Children = pin.Children?.Select(CopyWithNewIds).ToList(),
    };

    private static List<Pin>? WithList(IReadOnlyList<Pin> roots, Guid? parentId, Action<List<Pin>> mutate)
    {
        if (parentId is null)
        {
            var copy = roots.ToList();
            mutate(copy);
            return copy;
        }

        var found = false;
        List<Pin> Rebuild(IReadOnlyList<Pin> list) => list.Select(p =>
        {
            if (p.Id == parentId)
            {
                found = true;
                var children = (p.Children ?? []).ToList();
                mutate(children);
                return p with { Children = children };
            }

            return p.Children is { Count: > 0 } c ? p with { Children = Rebuild(c) } : p;
        }).ToList();

        var result = Rebuild(roots);
        return found ? result : null;
    }
}
