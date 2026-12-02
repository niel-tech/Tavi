using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavi.App.Infrastructure;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Windows.Graphics;

namespace Tavi.App;

/// <summary>Settings shell: navigation, the configuration-status banner and the six pages. Pages never talk to adapters directly.</summary>
internal sealed partial class SettingsWindow : Window
{
    private readonly UiContext _ui;
    private readonly Dictionary<SettingsSection, ISettingsPage> _pages = [];
    private SettingsSection _current = SettingsSection.Workspaces;
    private bool _loaded;

    public SettingsWindow(UiContext ui)
    {
        _ui = ui;
        InitializeComponent();

        var workspaces = new WorkspacesPage();
        var entries = new EntriesPage();
        _pages[SettingsSection.Workspaces] = workspaces;
        _pages[SettingsSection.Entries] = entries;
        _pages[SettingsSection.Dock] = new DockPage();
        _pages[SettingsSection.Startup] = new StartupPage();
        _pages[SettingsSection.ImportExport] = new ImportExportPage();
        _pages[SettingsSection.Diagnostics] = new DiagnosticsPage();
        foreach (var page in _pages.Values) page.Bind(ui, this);

        ApplyText();
        _ui.Coordinator.StateChanged += OnStateChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) =>
        {
            _ui.Coordinator.StateChanged -= OnStateChanged;
            Loc.LanguageChanged -= OnLanguageChanged;
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        // Size in DIP, converted with the scale of the monitor the window opened on.
        var scale = Root.XamlRoot.RasterizationScale;
        AppWindow.Resize(new SizeInt32((int)(1120 * scale), (int)(720 * scale)));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Tavi.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        Show(_current);
    }

    private void OnStateChanged(object? sender, AppState state) => _ui.Dispatcher.TryEnqueue(() => Refresh(state));

    private void OnLanguageChanged(object? sender, EventArgs e) => _ui.Dispatcher.TryEnqueue(ApplyText);

    private void ApplyText()
    {
        Title = Loc.Get("settings.title");
        // Icons are set in code: NavigationViewItem.Icon takes an IconElement, and a bare symbol name in XAML does not convert.
        WorkspacesItem.Content = Loc.Get("nav.workspaces");
        WorkspacesItem.Icon = new SymbolIcon(Symbol.Home);
        EntriesItem.Content = Loc.Get("nav.entries");
        EntriesItem.Icon = new SymbolIcon(Symbol.List);
        DockItem.Content = Loc.Get("nav.dock");
        DockItem.Icon = new SymbolIcon(Symbol.Pin);
        StartupItem.Content = Loc.Get("nav.startup");
        StartupItem.Icon = new SymbolIcon(Symbol.Play);
        IoItem.Content = Loc.Get("nav.importExport");
        IoItem.Icon = new SymbolIcon(Symbol.Sync);
        DiagItem.Content = Loc.Get("nav.diagnostics");
        DiagItem.Icon = new SymbolIcon(Symbol.Help);
        RestoreButton.Content = Loc.Get("tray.restoreBackup");
        EmptyButton.Content = Loc.Get("tray.startEmpty");
        foreach (var page in _pages.Values) page.ApplyText();
        Refresh(_ui.Coordinator.State);
    }

    public void Navigate(SettingsSection section, Guid? selectPin, Guid? addToGroup)
    {
        if (section == SettingsSection.Entries) ((EntriesPage)_pages[SettingsSection.Entries]).Show(selectPin, addToGroup);
        if (_loaded) Show(section);
        else _current = section;
    }

    private void Show(SettingsSection section)
    {
        _current = section;
        Host.Content = _pages[section];
        var item = Nav.MenuItems.OfType<NavigationViewItem>().First(i => (string)i.Tag == section.ToString());
        if (!ReferenceEquals(Nav.SelectedItem, item)) Nav.SelectedItem = item;
        _pages[section].Refresh(_ui.Coordinator.State);
    }

    private void OnNavChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag } && Enum.TryParse<SettingsSection>(tag, out var section) && section != _current)
            Show(section);
    }

    private void Refresh(AppState state)
    {
        // Only the visible page is rendered; the others refresh when they are shown.
        if (_pages.TryGetValue(_current, out var page) && Host.Content == page) page.Refresh(state);

        switch (state.ConfigStatus)
        {
            case ConfigLoadStatus.NeedsRecovery:
                StateBar.Severity = InfoBarSeverity.Error;
                StateBar.Title = Loc.Get("state.needsRecovery");
                StateBar.Message = Loc.Get("state.needsRecoveryBody");
                RecoveryActions.Visibility = Visibility.Visible;
                RestoreButton.IsEnabled = state.BackupAvailable;
                StateBar.IsOpen = true;
                break;
            case ConfigLoadStatus.ReadOnly:
                StateBar.Severity = InfoBarSeverity.Warning;
                StateBar.Title = Loc.Get("state.readOnly");
                StateBar.Message = Loc.Get("state.readOnlyBody");
                RecoveryActions.Visibility = Visibility.Collapsed;
                StateBar.IsOpen = true;
                break;
            default:
                StateBar.IsOpen = false;
                break;
        }
    }

    private async void OnRestore(object sender, RoutedEventArgs e) => await _ui.Coordinator.RecoverConfigFromBackupAsync(CancellationToken.None);

    private async void OnStartEmpty(object sender, RoutedEventArgs e) => await _ui.Coordinator.StartEmptyConfigAsync(CancellationToken.None);
}
