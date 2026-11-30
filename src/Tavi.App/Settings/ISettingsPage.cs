using Microsoft.UI.Xaml.Controls;
using Tavi.App.Infrastructure;
using Tavi.Application.Workspaces;
using Tavi.Core;

namespace Tavi.App;

/// <summary>A Settings section. Pages read <see cref="AppState"/> and change things only through the coordinator.</summary>
internal interface ISettingsPage
{
    void Bind(UiContext ui, Microsoft.UI.Xaml.Window owner);

    /// <summary>(Re)applies localized texts; called at start and when the language changes.</summary>
    void ApplyText();

    /// <summary>Called on the UI thread after every state change.</summary>
    void Refresh(AppState state);
}

internal static class PageExtensions
{
    /// <summary>Shows a failed result in the page's error bar. Success clears it.</summary>
    public static bool Report(this InfoBar bar, Result result)
    {
        bar.IsOpen = !result.Success;
        if (!result.Success) bar.Message = result.Error?.Message ?? Loc.Get("error.generic");
        return result.Success;
    }
}
