using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Tavi.App.Infrastructure;
using Tavi.Application.Ports;
using Tavi.Windows.Dock;
using Tavi.Windows.Shell;
using Tavi.Windows.Startup;

namespace Tavi.App;

public partial class App : Microsoft.UI.Xaml.Application
{
    private const int CmdMenu = 1, CmdSettings = 2, CmdToggleDock = 3, CmdRestoreBackup = 4, CmdStartEmpty = 5, CmdLogs = 6, CmdExit = 7;
    private const uint ModAlt = 1, ModControl = 2;

    private readonly SingleInstance _instance;
    private readonly bool _autostart;
    private DispatcherQueue? _dispatcher;
    private AppServices? _services;
    private UiContext? _ui;
    private DockWindow? _dock;
    private SettingsWindow? _settings;
    private TrayIcon? _tray;
    private bool _dockVisible = true;
    private bool _exiting;

    internal App(SingleInstance instance, bool autostart)
    {
        _instance = instance;
        _autostart = autostart;
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            // Only the exception type and HRESULT are logged: messages can contain paths or account names.
            _services?.Log.LogError("Unhandled exception {Type} 0x{HResult:X8}", e.Exception.GetType().Name, e.Exception.HResult);
            e.Handled = true;
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        try
        {
            // A start from the Startup folder waits for the shell before anything is created, so the dock never attaches to
            // a taskbar that is still being built. The single-instance mutex is already held, so a manual start in the
            // meantime only signals this instance.
            if (_autostart) await ShellReadiness.WaitAsync(CancellationToken.None);
            _services = await AppServices.CreateAsync();
            await _services.Coordinator.InitializeAsync(CancellationToken.None);
            Loc.Apply(_services.Coordinator.State.Config.Language);

            _ui = new UiContext(_services, _dispatcher) { RequestExit = Exit };
            _ui.ShowSettings = ShowSettings;
            _ui.Popup = new PopupWindow(_ui);
            _dock = new DockWindow(_ui);
            try
            {
                CreateTray();
            }
            catch (Exception ex) when (ex is InvalidOperationException or EntryPointNotFoundException or System.ComponentModel.Win32Exception)
            {
                // The tray is a convenience and recovery surface; the dock keeps working without it.
                _services.Log.LogWarning("Tray unavailable: {Type} in {Site}", ex.GetType().Name, ex.TargetSite?.Name);
            }

            _services.Coordinator.StateChanged += (_, state) => _dispatcher.TryEnqueue(() => Loc.Apply(state.Config.Language));
            _instance.Listen(() => _dispatcher.TryEnqueue(() => ShowSettings(SettingsSection.Workspaces, null, null)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Startup failed before any UI exists. The log is the only evidence a user can send; then leave cleanly.
            // The throwing method name is code, not user data, and is what makes a field report actionable.
            // The file logger keeps the exception object and drops formatted arguments, so the exception has to be passed through.
            _services?.Log.LogCritical(ex, "Startup failed");
            Exit();
        }
    }

    private void CreateTray()
    {
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Tavi.ico");
        _tray = new TrayIcon("Tavi", icon, BuildTrayMenu, OnTrayCommand, () => _dock?.ShowKeyboardMenu());
        // Both shortcuts fail quietly when another program owns them; the tray menu offers the same actions.
        _tray.RegisterHotKey(1, ModControl | ModAlt, 0x54, () => ShowSettings(SettingsSection.Workspaces, null, null));
        _tray.RegisterHotKey(2, ModControl | ModAlt, 0x44, () => _dock?.ShowKeyboardMenu());
    }

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        var state = _ui!.Coordinator.State;
        var items = new List<TrayMenuItem>
        {
            new(CmdMenu, Loc.Get("tray.menu")),
            new(CmdSettings, Loc.Get("tray.settings")),
            new(CmdToggleDock, Loc.Get("tray.showDock"), Checked: _dockVisible),
        };

        // Recovery actions are offered only when the stored configuration could not be used (docs/06).
        if (state.ConfigStatus == ConfigLoadStatus.NeedsRecovery)
        {
            items.Add(new TrayMenuItem(0, "", Separator: true));
            items.Add(new TrayMenuItem(CmdRestoreBackup, Loc.Get("tray.restoreBackup"), Enabled: state.BackupAvailable));
            items.Add(new TrayMenuItem(CmdStartEmpty, Loc.Get("tray.startEmpty")));
        }

        items.Add(new TrayMenuItem(0, "", Separator: true));
        items.Add(new TrayMenuItem(CmdLogs, Loc.Get("tray.openLogs")));
        items.Add(new TrayMenuItem(CmdExit, Loc.Get("tray.exit")));
        return items;
    }

    private async void OnTrayCommand(int command)
    {
        switch (command)
        {
            case CmdMenu:
                _dock?.ShowKeyboardMenu();
                break;
            case CmdSettings:
                ShowSettings(SettingsSection.Workspaces, null, null);
                break;
            case CmdToggleDock:
                _dockVisible = !_dockVisible;
                _services!.Dock.SetVisible(_dockVisible);
                break;
            case CmdRestoreBackup:
                await _ui!.Coordinator.RecoverConfigFromBackupAsync(CancellationToken.None);
                break;
            case CmdStartEmpty:
                await _ui!.Coordinator.StartEmptyConfigAsync(CancellationToken.None);
                break;
            case CmdLogs:
                OpenFolder(_services!.LogDirectory);
                break;
            case CmdExit:
                Exit();
                break;
        }
    }

    internal static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        // explorer.exe with a folder argument only opens a view; nothing is executed from the folder.
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false })?.Dispose();
    }

    private async void ShowSettings(SettingsSection section, Guid? selectPin, Guid? addToGroup)
    {
        if (_ui is null) return;
        // Tavi cannot move its window to another desktop (WindowMove is unsupported), and activating it there would
        // switch the desktop behind the user's back. Settings save immediately, so it is reopened here instead.
        if (_settings is { } open && await IsOnAnotherDesktopAsync(open) && ReferenceEquals(_settings, open))
        {
            _settings = null;
            open.Close();
        }
        if (_settings is null)
        {
            var created = new SettingsWindow(_ui);
            created.Closed += (_, _) => { if (ReferenceEquals(_settings, created)) _settings = null; };
            _settings = created;
        }

        _settings.Navigate(section, selectPin, addToGroup);
        _settings.Activate();
        Tavi.Windows.WindowShaping.BringToFront(UiHelpers.HandleOf(_settings));
    }

    private async Task<bool> IsOnAnotherDesktopAsync(Window window)
    {
        if (_ui?.Coordinator.State.CurrentDesktopId is not { } current) return false;
        var desktop = await _ui.Services.Desktops.GetWindowDesktopAsync(UiHelpers.HandleOf(window), CancellationToken.None);
        return desktop.Success && desktop.Value is { } id && id != current;
    }

    private new async void Exit()
    {
        if (_exiting) return;
        _exiting = true;
        // Order matters: stop UI first, then adapters. No desktop is removed and no application is closed here.
        _tray?.Dispose();
        _settings?.Close();
        _ui?.Popup.Close();
        _dock?.Close();
        if (_services is not null) await _services.DisposeAsync();
        // The single-instance mutex is released by Program.Main's using block on this same (main) thread.
        base.Exit();
    }
}
