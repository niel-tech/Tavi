using Tavi.Core.Model;
using Tavi.Core.Tree;

namespace Tavi.Core.Tests;

public class TreeTests
{
    [Fact]
    public void Insert_keeps_order_and_clamps_index()
    {
        var a = TestData.Exe("a"); var b = TestData.Exe("b"); var c = TestData.Exe("c");
        IReadOnlyList<Pin> roots = [a, c];
        roots = PinTree.Insert(roots, null, 1, b).Value!;
        Assert.Equal(["a", "b", "c"], roots.Select(p => p.Name));
        roots = PinTree.Insert(roots, null, 99, TestData.Exe("d")).Value!;
        Assert.Equal("d", roots[^1].Name);
    }

    [Fact]
    public void Insert_rejects_duplicate_ids_non_groups_and_depth_overflow()
    {
        var a = TestData.Exe("a");
        Assert.Equal("duplicateId", PinTree.Insert([a], null, 0, a).Error!.Code);
        Assert.Equal("notAGroup", PinTree.Insert([a], a.Id, 0, TestData.Exe()).Error!.Code);
        Assert.Equal("parentNotFound", PinTree.Insert([a], Guid.NewGuid(), 0, TestData.Exe()).Error!.Code);

        var deep = TestData.Nested(8); // 8 levels already
        var innermost = PinTree.Flatten([deep]).Last(p => p.IsGroup);
        Assert.True(PinTree.Insert([deep], innermost.Id, 0, TestData.Group("fits at level 8")).Success);
        Assert.Equal("tooDeep", PinTree.Insert([deep], innermost.Id, 0, TestData.Group("too deep", TestData.Exe())).Error!.Code);
    }

    [Fact]
    public void Move_into_own_descendant_is_a_cycle()
    {
        var inner = TestData.Group("inner");
        var outer = TestData.Group("outer", inner);
        var config = TestData.Config([outer]);
        Assert.Equal("cycle", ConfigTree.Move(config, outer.Id, new PinLocation(null, inner.Id), 0).Error!.Code);
        Assert.Equal("cycle", ConfigTree.Move(config, outer.Id, new PinLocation(null, outer.Id), 0).Error!.Code);
    }

    [Fact]
    public void Move_between_workspaces_preserves_ids()
    {
        var pin = TestData.Exe("x");
        var ws1 = TestData.Workspace("one", pin);
        var ws2 = TestData.Workspace("two");
        var config = TestData.Config(null, ws1, ws2);
        var moved = ConfigTree.Move(config, pin.Id, new PinLocation(ws2.Id), 0).Value!;
        Assert.Empty(moved.Workspaces[0].Pins);
        Assert.Equal(pin.Id, moved.Workspaces[1].Pins.Single().Id);
    }

    [Fact]
    public void Copy_regenerates_ids_recursively()
    {
        var child = TestData.Exe("c");
        var group = TestData.Group("g", child);
        var config = TestData.Config([group]);
        var copied = ConfigTree.Copy(config, group.Id, new PinLocation(null), 1).Value!;
        var all = ConfigTree.AllPins(copied).ToList();
        Assert.Equal(4, all.Count);
        Assert.Equal(4, all.Select(p => p.Id).Distinct().Count());
        Assert.Equal("c", copied.GlobalPins[1].Children!.Single().Name);
    }

    [Fact]
    public void Move_within_a_list_uses_the_final_index()
    {
        var a = TestData.Exe("a"); var b = TestData.Exe("b"); var c = TestData.Exe("c");
        var config = TestData.Config([a, b, c]);
        var moved = ConfigTree.Move(config, a.Id, new PinLocation(null), 2).Value!;
        Assert.Equal(["b", "c", "a"], moved.GlobalPins.Select(p => p.Name));
        var reordered = ConfigTree.Reorder(moved, a.Id, 0).Value!;
        Assert.Equal(["a", "b", "c"], reordered.GlobalPins.Select(p => p.Name));
    }

    [Fact]
    public void Remove_and_update_work_inside_nested_groups()
    {
        var leaf = TestData.Exe("leaf");
        var g = TestData.Group("g", leaf);
        var config = TestData.Config([TestData.Group("top", g)]);
        var renamed = ConfigTree.Update(config, leaf with { Name = "renamed" }).Value!;
        Assert.Equal("renamed", PinTree.Find(renamed.GlobalPins, leaf.Id)!.Name);
        var removed = ConfigTree.Remove(renamed, leaf.Id).Value!;
        Assert.Null(PinTree.Find(removed.GlobalPins, leaf.Id));
        Assert.Equal("notFound", ConfigTree.Remove(removed, leaf.Id).Error!.Code);
    }

    [Fact]
    public void Add_enforces_global_entry_limit_and_unique_ids()
    {
        var pins = Enumerable.Range(0, 2000).Select(i => TestData.Exe("p" + i)).ToList();
        var config = TestData.Config(pins);
        Assert.Equal("tooManyEntries", ConfigTree.Add(config, new PinLocation(null), 0, TestData.Exe()).Error!.Code);
        var small = TestData.Config([TestData.Exe("x")]);
        Assert.Equal("duplicateId", ConfigTree.Add(small, new PinLocation(null), 0, small.GlobalPins[0]).Error!.Code);
    }

    [Fact]
    public void Operations_do_not_mutate_their_input()
    {
        var a = TestData.Exe("a");
        var config = TestData.Config([a]);
        _ = ConfigTree.Remove(config, a.Id);
        Assert.Single(config.GlobalPins);
    }
}
