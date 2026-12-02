using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavi.App.Infrastructure;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Tavi.Core;

namespace Tavi.App;

/// <summary>
/// Start of Tavi at Windows sign-in (docs/08 section 3). The switch shows what the Startup folder actually contains, read
/// on every refresh, and never what a setting says: the registration is machine-local and not part of the configuration,
/// so it works the same while the configuration is read-only and is neither exported nor created by an import.
/// </summary>
internal sealed partial class StartupPage : UserControl, ISettingsPage
{
    private UiContext? _ui;
    // Starts true so the initial IsOn value set by XAML does not count as a user action.
    private bool _updating = true;
    private bool _busy;
    // Each refresh runs on its own thread; only the newest answer may update the page.
    private int _refreshVersion;

    public StartupPage()
    {
        InitializeComponent();
        _updating = false;
    }

    public void Bind(UiContext ui, Window owner)
    {
        _ui = ui;
        ApplyText();
    }

    public void ApplyText()
    {
        PageTitle.Text = Loc.Get("startup.title");
        Intro.Text = Loc.Get("startup.intro");
        AutostartSwitch.Header = Loc.Get("startup.switch");
        AutostartSwitch.OnContent = AutostartSwitch.OffContent = "";
        RepairButton.Content = Loc.Get("startup.repair");
        FolderButton.Content = Loc.Get("startup.openFolder");
        AppsButton.Content = Loc.Get("startup.openApps");
        OsNote.Text = Loc.Get("startup.osNote");
        WorkspaceNote.Text = Loc.Get("startup.workspaceNote");
        if (_ui is not null) Refresh(_ui.Coordinator.State);
    }

    public void Refresh(AppState state) => _ = RefreshStatusAsync();

    private async Task RefreshStatusAsync()
    {
        if (_ui is null) return;
        var version = ++_refreshVersion;
        var status = await _ui.Services.Startup.GetStatusAsync(CancellationToken.None);
        if (version == _refreshVersion) Apply(status);
    }

    private void Apply(StartupRegistrationStatus status)
    {
        var service = _ui!.Services.Startup;
        _updating = true;
        try
        {
            var registered = status.State is StartupRegistrationState.Registered or StartupRegistrationState.Repairable;
            AutostartSwitch.IsOn = registered;
            // Turning it on needs a usable executable; turning an existing entry off is always possible. A foreign file
            // or an unreadable folder blocks both: Tavi would have to touch something that is not its own.
            AutostartSwitch.IsEnabled = !_busy && (registered || (status.State == StartupRegistrationState.Absent && service.Availability.IsUsable));
            StatusText.Text = status.State switch
            {
                StartupRegistrationState.Absent when !service.Availability.IsUsable => Loc.Get("startup.unavailable"),
                StartupRegistrationState.Error => status.Error is { } error ? Message(error) : Loc.Get("startup.state.error"),
                _ => Loc.Get("startup.state." + status.State.ToString().ToLowerInvariant()),
            };
            RepairButton.Visibility = status.State == StartupRegistrationState.Repairable ? Visibility.Visible : Visibility.Collapsed;
            RepairButton.IsEnabled = !_busy && service.Availability.IsUsable;
            FolderButton.Visibility = status.State is StartupRegistrationState.Conflict or StartupRegistrationState.Error ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _updating = false;
        }
    }

    private static string Message(ErrorInfo error) => Loc.Get("startup.error." + error.Code);

    private async void OnToggled(object sender, RoutedEventArgs e)
    {
        if (_updating || _ui is null) return;
        var enable = AutostartSwitch.IsOn;
        var service = _ui.Services.Startup;
        await RunAsync(() => enable ? service.EnableAsync(CancellationToken.None) : service.DisableAsync(CancellationToken.None));
    }

    private async void OnRepair(object sender, RoutedEventArgs e)
    {
        if (_ui is null) return;
        var service = _ui.Services.Startup;
        await RunAsync(() => service.RepairAsync(CancellationToken.None));
    }

    /// <summary>
    /// One explicit change at a time. Whatever the outcome, the page is re-read afterwards so the switch always shows the
    /// real state of the Startup folder, also when the change was refused.
    /// </summary>
    private async Task RunAsync(Func<Task<Result>> change)
    {
        _busy = true;
        AutostartSwitch.IsEnabled = false;
        RepairButton.IsEnabled = false;
        try
        {
            var result = await change();
            if (result.Success) ErrorBar.IsOpen = false;
            else
            {
                ErrorBar.Message = result.Error is { } error ? Message(error) : Loc.Get("error.generic");
                ErrorBar.IsOpen = true;
            }
        }
        finally
        {
            _busy = false;
        }

        await RefreshStatusAsync();
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (_ui is not null) App.OpenFolder(_ui.Services.Startup.StartupFolder);
    }

    // A fixed Windows Settings address, not data from the configuration.
    private void OnOpenStartupApps(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true })?.Dispose();
}
