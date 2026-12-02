using Microsoft.UI.Dispatching;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;

namespace Tavi.App.Infrastructure;

public enum SettingsSection
{
    Workspaces,
    Entries,
    Dock,
    Startup,
    ImportExport,
    Diagnostics,
}

/// <summary>What windows need from the rest of the app: services, the UI dispatcher and navigation callbacks.</summary>
internal sealed class UiContext(AppServices services, DispatcherQueue dispatcher)
{
    public AppServices Services { get; } = services;
    public DispatcherQueue Dispatcher { get; } = dispatcher;
    public IWorkspaceCoordinator Coordinator => Services.Coordinator;
    public IWindowTracker Windows => Services.Windows;
    public IIconProvider Icons => Services.Icons;

    /// <summary>Opens (or focuses) Settings; set by the app shell. The optional pin id selects an entry, the group id receives a new entry.</summary>
    public Action<SettingsSection, Guid?, Guid?> ShowSettings { get; set; } = (_, _, _) => { };

    public PopupWindow Popup { get; set; } = null!;
    public Action RequestExit { get; set; } = () => { };
}
