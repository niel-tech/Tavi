using Tavi.Core.Model;

namespace Tavi.Core.Tests;

internal static class TestData
{
    public static Pin Exe(string name = "App", string target = @"C:\Tools\App.exe", LaunchMode mode = LaunchMode.Normal) => new()
    {
        Id = Guid.NewGuid(), Kind = ItemKind.Executable, Name = name, Target = target, LaunchMode = mode,
    };

    public static Pin Group(string name, params Pin[] children) => new()
    {
        Id = Guid.NewGuid(), Kind = ItemKind.Group, Name = name, Children = children,
    };

    public static Workspace Workspace(string name, params Pin[] pins) => new() { Id = Guid.NewGuid(), Name = name, Pins = pins };

    public static TaviConfig Config(IEnumerable<Pin>? global = null, params Workspace[] workspaces) => new()
    {
        GlobalPins = global?.ToList() ?? [],
        Workspaces = workspaces,
    };

    /// <summary>A chain of nested groups with <paramref name="levels"/> levels containing one executable at the bottom.</summary>
    public static Pin Nested(int levels)
    {
        var pin = Exe("leaf");
        for (var i = 1; i < levels; i++) pin = Group("g" + i, pin);
        return pin;
    }
}
