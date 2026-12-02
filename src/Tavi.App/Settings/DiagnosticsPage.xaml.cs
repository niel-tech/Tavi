using System.Reflection;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Tavi.App.Infrastructure;
using Tavi.Application.Workspaces;
using Tavi.Core;
using Tavi.Core.Tree;

namespace Tavi.App;

/// <summary>
/// What Tavi detected and what it can do on this machine. The report deliberately excludes names, paths, titles and
/// account data so it is safe to paste into an issue.
/// </summary>
internal sealed partial class DiagnosticsPage : UserControl, ISettingsPage
{
    private UiContext _ui = null!;

    public DiagnosticsPage() => InitializeComponent();

    public void Bind(UiContext ui, Window owner)
    {
        _ui = ui;
        ApplyText();
    }

    public void ApplyText()
    {
        PageTitle.Text = Loc.Get("diag.title");
        Note.Text = Loc.Get("diag.note");
        RefreshButton.Content = Loc.Get("diag.refresh");
        CopyButton.Content = Loc.Get("diag.copy");
        LogsButton.Content = Loc.Get("diag.logs");
        if (_ui is not null) Refresh(_ui.Coordinator.State);
    }

    public void Refresh(AppState state) => Report.Text = BuildReport(state);

    private string BuildReport(AppState state)
    {
        var sb = new StringBuilder();
        var version = typeof(DiagnosticsPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        sb.AppendLine($"Tavi {version.Split('+')[0]}");
        sb.AppendLine($"Windows {Environment.OSVersion.Version.Major}.{Environment.OSVersion.Version.Minor}.{Environment.OSVersion.Version.Build}.{Ubr()}  {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
        sb.AppendLine($".NET {Environment.Version}");
        sb.AppendLine();

        var caps = state.Capabilities;
        sb.AppendLine($"Virtual desktops: {caps.Description}");
        void Cap(string name, Capability c) => sb.AppendLine($"  {name,-12} {c.State}{(c.Reason is null ? "" : " - " + c.Reason)}");
        Cap("enumerate", caps.Enumerate);
        Cap("observe", caps.Observe);
        Cap("switch", caps.Switch);
        Cap("create", caps.Create);
        Cap("rename", caps.Rename);
        Cap("remove", caps.Remove);
        Cap("windowQuery", caps.WindowQuery);
        Cap("windowMove", caps.WindowMove);
        sb.AppendLine($"  desktops: {state.Desktops?.Desktops.Count.ToString() ?? "n/a"}  orphaned workspaces: {state.OrphanedWorkspaceIds.Count}");
        sb.AppendLine();

        var dock = _ui.Services.Dock.Status;
        sb.AppendLine($"Dock: requested {dock.RequestedMode}, effective {dock.EffectiveMode}{(dock.FallbackReason is null ? "" : " (" + dock.FallbackReason + ")")}, visible {dock.Visible}, overflow {dock.Overflow}");
        if (dock.Taskbar is { } tb) sb.AppendLine($"  taskbar: edge {tb.Edge}, auto-hide {tb.AutoHide}");
        Cap("taskbarHidden", _ui.Services.Dock.Capabilities.TaskbarHidden);
        sb.AppendLine($"  bounds: {dock.Bounds.Width}x{dock.Bounds.Height}");
        if (dock.Message.Length > 0) sb.AppendLine($"  note: {dock.Message}");
        sb.AppendLine();

        sb.AppendLine("Start with Windows:");
        Cap("registration", _ui.Services.Startup.Availability);
        sb.AppendLine();

        var entries = ConfigTree.TotalEntries(state.Config);
        sb.AppendLine($"Configuration: {state.ConfigStatus}, can save {state.CanSave}, backup {state.BackupAvailable}");
        sb.AppendLine($"  workspaces: {state.Config.Workspaces.Count}, entries: {entries}");
        if (state.ConfigMessage is { Length: > 0 } message) sb.AppendLine($"  note: {message}");
        sb.AppendLine($"Tracked windows: {_ui.Windows.Windows.Count}");
        return sb.ToString().TrimEnd();
    }

    private static string Ubr()
    {
        // Update build revision: the part of the build number that distinguishes servicing levels (docs/compatibility.md).
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return key?.GetValue("UBR")?.ToString() ?? "?";
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await _ui.Coordinator.RefreshAsync(CancellationToken.None);

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(Report.Text);
        global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }

    private void OnLogs(object sender, RoutedEventArgs e) => App.OpenFolder(_ui.Services.LogDirectory);
}
