using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Tavi.Core.Model;
using Tavi.Core.Tree;

namespace Tavi.App.Infrastructure;

/// <summary>A place an entry can be moved or copied to: the top level of a scope or one of its groups.</summary>
internal sealed record PinTarget(string Label, PinLocation Location);

internal static class PinTargets
{
    /// <summary>
    /// Every valid destination across the global list and all workspaces. Groups inside the moved subtree are excluded so a
    /// move can never create a cycle (the tree operation refuses it as well; this keeps the choice honest in the UI).
    /// </summary>
    public static IReadOnlyList<PinTarget> List(TaviConfig config, string globalLabel, Guid? excludeSubtreeOf)
    {
        var result = new List<PinTarget>();
        Pin? excluded = excludeSubtreeOf is { } id ? ConfigTree.Find(config, id)?.Pin : null;

        void Scope(Guid? workspaceId, string label, IReadOnlyList<Pin> roots)
        {
            result.Add(new PinTarget(label, new PinLocation(workspaceId)));
            Walk(roots, label);

            void Walk(IReadOnlyList<Pin> pins, string path)
            {
                foreach (var group in pins.Where(p => p.IsGroup))
                {
                    if (excluded is not null && PinTree.IsSelfOrDescendant(excluded, group.Id)) continue;
                    var label = path + "  \u203A  " + group.Name;
                    result.Add(new PinTarget(label, new PinLocation(workspaceId, group.Id)));
                    Walk(group.Children ?? [], label);
                }
            }
        }

        Scope(null, globalLabel, config.GlobalPins);
        foreach (var ws in config.Workspaces) Scope(ws.Id, ws.Name, ws.Pins);
        return result;
    }
}
