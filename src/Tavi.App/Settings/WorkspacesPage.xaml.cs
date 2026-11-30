using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavi.App.Infrastructure;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Tavi.Core;
using Tavi.Core.Model;

namespace Tavi.App;

/// <summary>
/// Workspaces: rename, icon, bind to a native desktop, create or remove that desktop, switch, start. Everything that touches
/// a native desktop goes through the coordinator; destructive steps ask first and never close applications.
/// </summary>
internal sealed partial class WorkspacesPage : UserControl, ISettingsPage
{
    private UiContext _ui = null!;
    private Window _owner = null!;
    private Guid? _selected;
    private bool _updating;
    private bool _showAllIcons;
    private int _fileIconLoadEpoch;

    public WorkspacesPage() => InitializeComponent();

    public void Bind(UiContext ui, Window owner)
    {
        _ui = ui;
        _owner = owner;
        BuildColorSwatches();
        ApplyText();
    }

    public void ApplyText()
    {
        PageTitle.Text = Loc.Get("ws.title");
        AddButton.Content = Loc.Get("ws.add");
        RemoveButton.Content = Loc.Get("ws.remove");
        NameBox.Header = Loc.Get("ws.name");
        IconHeader.Text = Loc.Get("entries.iconSection");
        ResetIconButton.Content = Loc.Get("ws.iconReset");
        IconKindBox.Header = Loc.Get("entries.iconMode");
        IconFileBox.Header = Loc.Get("entries.iconFile");
        BrowseIconFileButton.Content = Loc.Get("entries.browse");
        FileIconsEmptyText.Text = Loc.Get("entries.iconFileEmpty");
        PathColorLabel.Text = Loc.Get("entries.iconPathColor");
        BgColorLabel.Text = Loc.Get("entries.iconBackgroundColor");
        var previousKind = SelectedIconKind();
        IconKindBox.Items.Clear();
        IconKindBox.Items.Add(new ComboBoxItem { Content = Loc.Get("entries.iconModeDefault"), Tag = PinIconKind.Default });
        IconKindBox.Items.Add(new ComboBoxItem { Content = Loc.Get("entries.iconModeWindows"), Tag = PinIconKind.WindowsGlyph });
        IconKindBox.Items.Add(new ComboBoxItem { Content = Loc.Get("entries.iconModeSvg"), Tag = PinIconKind.CustomSvg });
        IconKindBox.Items.Add(new ComboBoxItem { Content = Loc.Get("entries.iconModeFile"), Tag = PinIconKind.FileIcon });
        IconKindBox.SelectedItem = IconKindBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (PinIconKind)i.Tag == previousKind) ?? IconKindBox.Items[0];
        AutoStartSwitch.Header = Loc.Get("ws.autoStart");
        AutoStartSwitch.OnContent = AutoStartSwitch.OffContent = "";
        AutoStartNote.Text = Loc.Get("ws.autoStartNote");
        DockShortcutSwitch.Header = Loc.Get("ws.dockShortcut");
        DockShortcutSwitch.OnContent = DockShortcutSwitch.OffContent = "";
        DockShortcutNote.Text = Loc.Get("ws.dockShortcutNote");
        DockEarlierButton.Content = Loc.Get("ws.dockEarlier");
        DockLaterButton.Content = Loc.Get("ws.dockLater");
        GlobalNote.Text = Loc.Get("ws.globalNote");
        DesktopHeader.Text = Loc.Get("ws.desktop");
        DesktopBox.Header = Loc.Get("ws.desktopChoose");
        BindButton.Content = Loc.Get("ws.bind");
        UnbindButton.Content = Loc.Get("ws.unbind");
        CreateButton.Content = Loc.Get("ws.createDesktop");
        SwitchButton.Content = Loc.Get("ws.switch");
        RemoveDesktopButton.Content = Loc.Get("ws.removeDesktop");
        StartupHeader.Text = Loc.Get("ws.startup");
        StartButton.Content = Loc.Get("ws.start");
        CancelStartButton.Content = Loc.Get("ws.cancelStart");
        EmptyHint.Text = Loc.Get("ws.empty");
        if (_ui is not null) Refresh(_ui.Coordinator.State);
    }

    public void Select(Guid? id) => _selected = id;

    public void Refresh(AppState state)
    {
        _updating = true;
        try
        {
            var canSave = state.CanSave;
            var known = _selected == DockProjector.GlobalShortcutId || state.Config.Workspaces.Any(w => w.Id == _selected);
            if (!known) _selected = state.Config.Workspaces.FirstOrDefault()?.Id ?? DockProjector.GlobalShortcutId;

            List.Items.Clear();
            AddRow(DockProjector.GlobalShortcutId, Loc.Get("dock.global"), state.ActiveWorkspaceId is null ? Loc.Get("ws.current") : Loc.Get("ws.globalStatus"), state.Config.Dock.GlobalIcon);
            foreach (var ws in state.Config.Workspaces) AddRow(ws.Id, ws.Name, StatusOf(state, ws), ws.Icon);

            AddButton.IsEnabled = canSave;
            var global = _selected == DockProjector.GlobalShortcutId;
            var workspace = global ? null : state.Config.Workspaces.FirstOrDefault(w => w.Id == _selected);
            RemoveButton.IsEnabled = canSave && workspace is not null;
            Detail.Visibility = Visibility.Visible;
            EmptyHint.Visibility = Visibility.Collapsed;
            if (global) FillGlobal(state, canSave);
            else if (workspace is not null) FillDetail(state, workspace, canSave);
        }
        finally
        {
            _updating = false;
        }
    }

    private void AddRow(Guid id, string name, string status, PinIcon? icon)
    {
        var iconHost = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        UiHelpers.BindWorkspaceIcon(iconHost, _ui.Icons, icon, id == DockProjector.GlobalShortcutId ? "\uE774" : "\uE7F4", 22, scale, 0.72);

        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = name });
        text.Children.Add(new TextBlock { Text = status, FontSize = 12, Opacity = 0.7 });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(0, 4, 0, 4) };
        row.Children.Add(iconHost);
        row.Children.Add(text);
        var item = new ListViewItem { Content = row, Tag = id };
        List.Items.Add(item);
        if (id == _selected) List.SelectedItem = item;
    }

    private static string StatusOf(AppState state, Workspace ws)
    {
        if (ws.NativeDesktopId is not { } id) return Loc.Get("ws.unbound");
        if (state.OrphanedWorkspaceIds.Contains(ws.Id)) return Loc.Get("ws.missing");
        return state.Desktops is null ? Loc.Get("menu.noDesktops") : DesktopName(state, id);
    }

    private static string DesktopName(AppState state, Guid id)
    {
        var info = state.Desktops?.Desktops.FirstOrDefault(d => d.Id == id);
        return info is null ? Loc.Get("ws.missing") : string.IsNullOrWhiteSpace(info.Name) ? Loc.Format("menu.desktopName", info.Index + 1) : info.Name!;
    }

    private void FillGlobal(AppState state, bool canSave)
    {
        NameBox.Text = Loc.Get("dock.global");
        NameBox.IsEnabled = false;
        ShowWorkspaceFields(false);
        FillIconEditor(Loc.Get("dock.global"), isGlobal: true, state.Config.Dock.GlobalIcon, canSave);
        ApplyShortcut(state, DockProjector.GlobalShortcutId, canSave);
        SwitchButton.IsEnabled = state.Capabilities.Switch.IsUsable && state.ActiveWorkspaceId is not null;
    }

    private void ShowWorkspaceFields(bool show)
    {
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AutoStartSwitch.Visibility = visibility;
        AutoStartNote.Visibility = visibility;
        DesktopSection.Visibility = visibility;
        StartupSection.Visibility = visibility;
        GlobalNote.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyShortcut(AppState state, Guid id, bool canSave)
    {
        var raw = state.Config.Dock.WorkspaceShortcuts;
        var shortcuts = raw.Contains(DockProjector.GlobalShortcutId)
            ? raw
            : [DockProjector.GlobalShortcutId, .. raw];
        var isGlobal = id == DockProjector.GlobalShortcutId;
        var index = shortcuts.ToList().IndexOf(id);
        DockShortcutSwitch.IsOn = isGlobal || index >= 0;
        // Global is always shown as the default workspace icon on the dock; additional workspaces are toggled here.
        DockShortcutSwitch.IsEnabled = canSave && !isGlobal;
        DockEarlierButton.IsEnabled = canSave && index > 0;
        DockLaterButton.IsEnabled = canSave && index >= 0 && index < shortcuts.Count - 1;
    }

    private void FillDetail(AppState state, Workspace ws, bool canSave)
    {
        ShowWorkspaceFields(true);
        // Do not overwrite text the user is typing.
        if (NameBox.FocusState == FocusState.Unfocused) NameBox.Text = ws.Name;
        NameBox.IsEnabled = canSave;
        FillIconEditor(ws.Name, isGlobal: false, ws.Icon, canSave);
        AutoStartSwitch.IsOn = ws.AutoStartOnFirstActivation;
        AutoStartSwitch.IsEnabled = canSave;
        ApplyShortcut(state, ws.Id, canSave);

        var orphaned = state.OrphanedWorkspaceIds.Contains(ws.Id);
        var bound = ws.NativeDesktopId is not null && !orphaned;
        var caps = state.Capabilities;
        DesktopStatus.Text = StatusOf(state, ws) + (state.ActiveWorkspaceId == ws.Id ? "  \u2022  " + Loc.Get("ws.current") : "");

        DesktopBox.Items.Clear();
        var boundElsewhere = state.Config.Workspaces.Where(w => w.Id != ws.Id && w.NativeDesktopId is not null).Select(w => w.NativeDesktopId!.Value).ToHashSet();
        foreach (var desktop in state.Desktops?.Desktops ?? [])
        {
            if (boundElsewhere.Contains(desktop.Id)) continue;
            var label = string.IsNullOrWhiteSpace(desktop.Name) ? Loc.Format("menu.desktopName", desktop.Index + 1) : desktop.Name!;
            DesktopBox.Items.Add(new ComboBoxItem { Content = label, Tag = desktop.Id });
        }

        DesktopBox.SelectedItem = DesktopBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (Guid)i.Tag == ws.NativeDesktopId) ?? DesktopBox.Items.FirstOrDefault();
        DesktopBox.IsEnabled = canSave && state.Desktops is not null;
        BindButton.IsEnabled = canSave && state.Desktops is not null && DesktopBox.SelectedItem is not null;
        UnbindButton.IsEnabled = canSave && ws.NativeDesktopId is not null;
        CreateButton.IsEnabled = canSave && caps.Create.IsUsable && ws.NativeDesktopId is null;
        SwitchButton.IsEnabled = caps.Switch.IsUsable && bound && state.ActiveWorkspaceId != ws.Id;
        RemoveDesktopButton.IsEnabled = canSave && caps.Remove.IsUsable && bound;

        // Every disabled desktop operation says why (docs/03): the user never has to guess.
        var reasons = new List<string>();
        if (state.Desktops is null) reasons.Add(caps.Description);
        else
        {
            if (!caps.Create.IsUsable && caps.Create.Reason is { } r1) reasons.Add(r1);
            if (!caps.Switch.IsUsable && caps.Switch.Reason is { } r2) reasons.Add(r2);
            if (!caps.Remove.IsUsable && caps.Remove.Reason is { } r3) reasons.Add(r3);
        }

        CapabilityNote.Text = string.Join(" ", reasons.Distinct());
        CapabilityNote.Visibility = reasons.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var startup = state.Startup is { } s && s.WorkspaceId == ws.Id ? s : null;
        var active = state.ActiveWorkspaceId == ws.Id;
        StartButton.IsEnabled = active && startup?.IsRunning != true;
        CancelStartButton.IsEnabled = startup?.IsRunning == true;
        StartNote.Text = active ? "" : Loc.Get("ws.startNeedsActive");
        StartNote.Visibility = active ? Visibility.Collapsed : Visibility.Visible;

        StartupResults.Items.Clear();
        if (startup is not null)
        {
            StartupResults.Items.Add(new TextBlock { Text = Loc.Format("ws.startProgress", startup.Results.Count, startup.Total), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var r in startup.Results)
            {
                var text = r.Skipped ? Loc.Get("launch.skipped") : Loc.Describe(r.Result);
                StartupResults.Items.Add(new TextBlock { Text = $"{r.Name}: {text}", TextWrapping = TextWrapping.Wrap });
            }
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _ui is null || List.SelectedItem is not ListViewItem { Tag: Guid id }) return;
        _selected = id;
        _showAllIcons = false;
        Refresh(_ui.Coordinator.State);
    }

    private Workspace? Current() => _ui.Coordinator.State.Config.Workspaces.FirstOrDefault(w => w.Id == _selected);

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        var name = await Dialogs.AskTextAsync(XamlRoot, Loc.Get("ws.add"), Loc.Get("ws.name"));
        if (name is null) return;
        var result = await _ui.Coordinator.CreateWorkspaceAsync(name, CancellationToken.None);
        if (!ErrorBar.Report(result.AsResult())) return;
        _selected = result.Value;
        // Creating a workspace directly creates and binds a matching native virtual desktop when supported.
        if (_ui.Coordinator.State.Capabilities.Create.IsUsable)
            ErrorBar.Report(await _ui.Coordinator.CreateDesktopForWorkspaceAsync(result.Value, CancellationToken.None));
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Current() is not { } ws) return;
        if (!await Dialogs.ConfirmAsync(XamlRoot, Loc.Get("ws.remove"), Loc.Format("ws.removeBody", ws.Name), Loc.Get("ws.remove"), destructive: true)) return;
        ErrorBar.Report(await _ui.Coordinator.RemoveWorkspaceAsync(ws.Id, CancellationToken.None));
    }

    private async void OnNameCommit(object sender, RoutedEventArgs e)
    {
        if (_updating || Current() is not { } ws) return;
        var name = NameBox.Text.Trim();
        if (name.Length == 0 || name == ws.Name)
        {
            NameBox.Text = ws.Name;
            return;
        }

        ErrorBar.Report(await _ui.Coordinator.UpdateConfigAsync(c => Result<TaviConfig>.Ok(c with
        {
            Workspaces = c.Workspaces.Select(w => w.Id == ws.Id ? w with { Name = name } : w).ToList(),
        }), CancellationToken.None));
    }

    private void OnNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Enter) List.Focus(FocusState.Programmatic);
    }

    private Guid? SelectedShortcutId() =>
        _selected == DockProjector.GlobalShortcutId || Current() is not null ? _selected : null;

    private async void OnDockShortcutToggled(object sender, RoutedEventArgs e)
    {
        if (_updating || SelectedShortcutId() is not { } id) return;
        var on = DockShortcutSwitch.IsOn;
        ErrorBar.Report(await _ui.Coordinator.UpdateConfigAsync(c =>
        {
            var ids = c.Dock.WorkspaceShortcuts.Where(x => x != id).ToList();
            if (on) ids.Add(id);
            return Result<TaviConfig>.Ok(c with { Dock = c.Dock with { WorkspaceShortcuts = ids } });
        }, CancellationToken.None));
    }

    private async void OnDockEarlier(object sender, RoutedEventArgs e) => await MoveShortcut(-1);

    private async void OnDockLater(object sender, RoutedEventArgs e) => await MoveShortcut(1);

    private async Task MoveShortcut(int delta)
    {
        if (_updating || SelectedShortcutId() is not { } id) return;
        ErrorBar.Report(await _ui.Coordinator.UpdateConfigAsync(c =>
        {
            var ids = c.Dock.WorkspaceShortcuts.Contains(DockProjector.GlobalShortcutId)
                ? c.Dock.WorkspaceShortcuts.ToList()
                : [DockProjector.GlobalShortcutId, .. c.Dock.WorkspaceShortcuts];
            var index = ids.IndexOf(id);
            var next = index + delta;
            if (index < 0 || next < 0 || next >= ids.Count) return Result<TaviConfig>.Ok(c);
            (ids[index], ids[next]) = (ids[next], ids[index]);
            return Result<TaviConfig>.Ok(c with { Dock = c.Dock with { WorkspaceShortcuts = ids } });
        }, CancellationToken.None));
    }

    private async void OnAutoStartToggled(object sender, RoutedEventArgs e)
    {
        if (_updating || Current() is not { } ws || ws.AutoStartOnFirstActivation == AutoStartSwitch.IsOn) return;
        var on = AutoStartSwitch.IsOn;
        ErrorBar.Report(await _ui.Coordinator.UpdateConfigAsync(c => Result<TaviConfig>.Ok(c with
        {
            Workspaces = c.Workspaces.Select(w => w.Id == ws.Id ? w with { AutoStartOnFirstActivation = on } : w).ToList(),
        }), CancellationToken.None));
    }

    private async void OnBind(object sender, RoutedEventArgs e)
    {
        if (Current() is not { } ws || DesktopBox.SelectedItem is not ComboBoxItem { Tag: Guid desktop }) return;
        ErrorBar.Report(await _ui.Coordinator.BindWorkspaceAsync(ws.Id, desktop, CancellationToken.None));
    }

    private async void OnUnbind(object sender, RoutedEventArgs e)
    {
        if (Current() is { } ws) ErrorBar.Report(await _ui.Coordinator.UnbindWorkspaceAsync(ws.Id, CancellationToken.None));
    }

    private async void OnCreateDesktop(object sender, RoutedEventArgs e)
    {
        if (Current() is { } ws) ErrorBar.Report(await _ui.Coordinator.CreateDesktopForWorkspaceAsync(ws.Id, CancellationToken.None));
    }

    private async void OnSwitch(object sender, RoutedEventArgs e)
    {
        if (_selected == DockProjector.GlobalShortcutId)
            ErrorBar.Report(await _ui.Coordinator.SwitchToGlobalAsync(CancellationToken.None));
        else if (Current() is { } ws)
            ErrorBar.Report(await _ui.Coordinator.SwitchToWorkspaceAsync(ws.Id, CancellationToken.None));
    }

    private async void OnRemoveDesktop(object sender, RoutedEventArgs e)
    {
        if (Current() is not { } ws) return;
        // Windows moves the desktop's windows to a neighbouring desktop; Tavi closes nothing. The user still confirms explicitly.
        if (!await Dialogs.ConfirmAsync(XamlRoot, Loc.Get("ws.removeDesktop"), Loc.Format("ws.removeDesktopBody", ws.Name), Loc.Get("ws.removeDesktop"), destructive: true)) return;
        ErrorBar.Report(await _ui.Coordinator.RemoveNativeDesktopAsync(ws.Id, confirmed: true, CancellationToken.None));
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (Current() is not { } ws) return;
        var result = await _ui.Coordinator.StartWorkspaceAsync(ws.Id, null, CancellationToken.None);
        ErrorBar.Report(result.AsResult());
    }

    private void OnCancelStart(object sender, RoutedEventArgs e) => _ui.Coordinator.CancelStartup();

    // ---- icon editor --------------------------------------------------------------------------------------------------

    private PinIconKind SelectedIconKind() =>
        IconKindBox.SelectedItem is ComboBoxItem { Tag: PinIconKind k } ? k : PinIconKind.Default;

    private (string Name, bool IsGlobal, PinIcon? Icon) SelectedIconTarget()
    {
        var state = _ui.Coordinator.State;
        if (_selected == DockProjector.GlobalShortcutId)
            return (Loc.Get("dock.global"), true, state.Config.Dock.GlobalIcon);
        var ws = Current();
        return ws is not null ? (ws.Name, false, ws.Icon) : ("", false, null);
    }

    private void FillIconEditor(string name, bool isGlobal, PinIcon? icon, bool canSave)
    {
        var kind = icon?.Kind ?? PinIconKind.Default;
        IconKindBox.SelectedItem = IconKindBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (PinIconKind)i.Tag == kind) ?? IconKindBox.Items[0];
        IconKindBox.IsEnabled = canSave;
        ResetIconButton.IsEnabled = canSave && icon is not null && icon.Kind != PinIconKind.Default;

        if (IconFileBox.FocusState == FocusState.Unfocused) IconFileBox.Text = kind == PinIconKind.FileIcon ? (icon?.Key ?? "") : "";
        IconFileBox.IsEnabled = BrowseIconFileButton.IsEnabled = canSave;
        if (PathColorBox.FocusState == FocusState.Unfocused) PathColorBox.Text = icon?.PathColor ?? "";
        if (BgColorBox.FocusState == FocusState.Unfocused) BgColorBox.Text = icon?.BackgroundColor ?? "";
        PathColorBox.IsEnabled = BgColorBox.IsEnabled = canSave;

        IconPickerPanel.Visibility = kind is PinIconKind.WindowsGlyph or PinIconKind.CustomSvg ? Visibility.Visible : Visibility.Collapsed;
        FileIconPanel.Visibility = kind == PinIconKind.FileIcon ? Visibility.Visible : Visibility.Collapsed;
        SvgColorsPanel.Visibility = kind == PinIconKind.CustomSvg ? Visibility.Visible : Visibility.Collapsed;
        RenderIconPreview(isGlobal, icon);
        if (IconPickerPanel.Visibility == Visibility.Visible) RenderIconSuggestions(name, isGlobal, icon, canSave);
        if (FileIconPanel.Visibility == Visibility.Visible) _ = LoadFileIconsAsync(IconFileBox.Text.Trim(), icon?.Index ?? 0, canSave);
    }

    private void RenderIconPreview(bool isGlobal, PinIcon? icon)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        UiHelpers.BindWorkspaceIcon(IconPreview, _ui.Icons, icon, isGlobal ? "\uE774" : "\uE7F4", 32, scale, 0.62);
    }

    private void OnIconFileChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating || SelectedIconKind() != PinIconKind.FileIcon) return;
        var path = IconFileBox.Text.Trim();
        _ = LoadFileIconsAsync(path, 0, _ui.Coordinator.State.CanSave);
    }

    private async void OnBrowseIconFile(object sender, RoutedEventArgs e)
    {
        var path = await Dialogs.PickFileAsync(_owner, ".exe", ".dll", ".ico");
        if (path is null) return;
        IconFileBox.Text = path;
        await SaveIconAsync(new PinIcon(PinIconKind.FileIcon, path, Index: 0));
    }

    private async Task LoadFileIconsAsync(string path, int selectedIndex, bool canSave)
    {
        var epoch = ++_fileIconLoadEpoch;
        FileIconsGrid.Children.Clear();
        FileIconsEmptyText.Visibility = Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(path) || !PathClassifier.IsAbsoluteFilePath(path)) return;

        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        var px = Math.Max(64, (int)Math.Ceiling(32 * scale * 2));
        var icons = await _ui.Icons.ListFileIconsAsync(path, px, 60, CancellationToken.None);
        if (epoch != _fileIconLoadEpoch || SelectedIconKind() != PinIconKind.FileIcon) return;

        if (icons.Count == 0)
        {
            FileIconsEmptyText.Visibility = Visibility.Visible;
            return;
        }

        StackPanel? row = null;
        for (var i = 0; i < icons.Count; i++)
        {
            if (i % 6 == 0)
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                FileIconsGrid.Children.Add(row);
            }

            var index = i;
            var selected = index == selectedIndex;
            var button = new Button
            {
                Width = 44, Height = 44, Padding = new Thickness(4), IsEnabled = canSave,
                Content = new Image { Source = UiHelpers.ToBitmap(icons[i]), Width = 32, Height = 32, Stretch = Stretch.Uniform },
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = UiHelpers.ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush"),
            };
            ToolTipService.SetToolTip(button, $"#{index}");
            AutomationHelper.Name(button, $"Icon {index}");
            button.Click += async (_, _) => await SaveIconAsync(new PinIcon(PinIconKind.FileIcon, path, Index: index));
            row!.Children.Add(button);
        }
    }

    private void RenderIconSuggestions(string name, bool isGlobal, PinIcon? current, bool canSave)
    {
        IconSuggestionsPanel.Children.Clear();
        var kind = SelectedIconKind();
        var catalog = kind == PinIconKind.WindowsGlyph ? IconCatalog.WindowsGlyphs : IconCatalog.CustomSvgs;
        var ordered = IconCatalog.Suggest(catalog, name, isGlobal ? "globe" : "workspace");
        var visible = _showAllIcons ? ordered : ordered.Take(5).ToList();
        var isGerman = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("de", StringComparison.OrdinalIgnoreCase);
        var pathColor = CleanValidColor(PathColorBox.Text);
        var bgColor = CleanValidColor(BgColorBox.Text);

        StackPanel? row = null;
        for (var i = 0; i < visible.Count; i++)
        {
            if (i % 5 == 0)
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                IconSuggestionsPanel.Children.Add(row);
            }

            var entry = visible[i];
            var selected = string.Equals(entry.Key, current?.Key, StringComparison.OrdinalIgnoreCase);
            var cell = new Grid { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (kind == PinIconKind.WindowsGlyph)
                cell.Children.Add(UiHelpers.Glyph(entry.Data, 20));
            else
                cell.Children.Add(UiHelpers.RenderSvg(entry.Data, 28, pathColor, bgColor));

            var button = new Button
            {
                Width = 44, Height = 44, Padding = new Thickness(0), Content = cell, IsEnabled = canSave,
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = UiHelpers.ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush"),
            };
            var label = isGerman ? entry.LabelDe : entry.LabelEn;
            ToolTipService.SetToolTip(button, label);
            AutomationHelper.Name(button, label);
            button.Click += async (_, _) =>
            {
                var next = kind == PinIconKind.WindowsGlyph
                    ? new PinIcon(PinIconKind.WindowsGlyph, entry.Key)
                    : new PinIcon(PinIconKind.CustomSvg, entry.Key, CleanValidColor(PathColorBox.Text), CleanValidColor(BgColorBox.Text));
                await SaveIconAsync(next);
            };
            row!.Children.Add(button);
        }

        IconMoreButton.Content = Loc.Get(_showAllIcons ? "entries.iconShowLess" : "entries.iconShowMore");
        IconMoreButton.Visibility = ordered.Count > 5 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BuildColorSwatches()
    {
        void Fill(StackPanel target, TextBox box, string clearLabel)
        {
            target.Children.Clear();
            var clear = new Button
            {
                Width = 26, Height = 26, Padding = new Thickness(0),
                Content = UiHelpers.Glyph("\uE711", 11),
            };
            ToolTipService.SetToolTip(clear, clearLabel);
            AutomationHelper.Name(clear, clearLabel);
            clear.Click += (_, _) => box.Text = "";
            target.Children.Add(clear);

            foreach (var hex in IconCatalog.ColorSwatches)
            {
                if (!UiHelpers.TryParseColor(hex, out var color)) continue;
                var swatch = new Button
                {
                    Width = 24, Height = 24, Padding = new Thickness(0), CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(color),
                    BorderThickness = new Thickness(1),
                    BorderBrush = UiHelpers.ThemeBrush("ControlStrokeColorDefaultBrush"),
                };
                ToolTipService.SetToolTip(swatch, hex);
                AutomationHelper.Name(swatch, hex);
                var chosen = hex;
                swatch.Click += (_, _) => box.Text = chosen;
                target.Children.Add(swatch);
            }
        }

        Fill(PathColorSwatches, PathColorBox, Loc.Get("entries.iconColorDefault"));
        Fill(BgColorSwatches, BgColorBox, Loc.Get("entries.iconColorTransparent"));
    }

    private static string? CleanValidColor(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length > 0 && IconCatalog.IsValidHexColor(trimmed) ? trimmed : null;
    }

    private async void OnIconKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || SelectedShortcutId() is null) return;
        _showAllIcons = false;
        var (name, isGlobal, current) = SelectedIconTarget();
        var kind = SelectedIconKind();
        if (kind == PinIconKind.FileIcon)
        {
            IconPickerPanel.Visibility = Visibility.Collapsed;
            SvgColorsPanel.Visibility = Visibility.Collapsed;
            FileIconPanel.Visibility = Visibility.Visible;
            var path = IconFileBox.Text.Trim();
            if (PathClassifier.IsAbsoluteFilePath(path))
                await SaveIconAsync(new PinIcon(PinIconKind.FileIcon, path, Index: 0));
            return;
        }

        PinIcon? next = kind switch
        {
            PinIconKind.WindowsGlyph => new PinIcon(PinIconKind.WindowsGlyph,
                IconCatalog.FindWindowsGlyph(current?.Key)?.Key ?? IconCatalog.Suggest(IconCatalog.WindowsGlyphs, name, isGlobal ? "globe" : "workspace")[0].Key),
            PinIconKind.CustomSvg => new PinIcon(PinIconKind.CustomSvg,
                IconCatalog.FindCustomSvg(current?.Key)?.Key ?? IconCatalog.Suggest(IconCatalog.CustomSvgs, name, isGlobal ? "globe" : "workspace")[0].Key,
                CleanValidColor(PathColorBox.Text), CleanValidColor(BgColorBox.Text)),
            _ => null,
        };
        await SaveIconAsync(next);
    }

    private async void OnResetIcon(object sender, RoutedEventArgs e)
    {
        if (_updating || SelectedShortcutId() is null) return;
        _showAllIcons = false;
        await SaveIconAsync(null);
    }

    private void OnToggleMoreIcons(object sender, RoutedEventArgs e)
    {
        _showAllIcons = !_showAllIcons;
        var (name, isGlobal, current) = SelectedIconTarget();
        RenderIconSuggestions(name, isGlobal, current, _ui.Coordinator.State.CanSave);
    }

    private async void OnSvgColorChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating || SelectedIconKind() != PinIconKind.CustomSvg) return;
        var pathRaw = PathColorBox.Text.Trim();
        var bgRaw = BgColorBox.Text.Trim();
        // Wait until incomplete hex input is either empty or valid before persisting.
        if ((pathRaw.Length > 0 && !IconCatalog.IsValidHexColor(pathRaw)) || (bgRaw.Length > 0 && !IconCatalog.IsValidHexColor(bgRaw)))
            return;
        var (name, isGlobal, current) = SelectedIconTarget();
        var key = IconCatalog.FindCustomSvg(current?.Key)?.Key ?? IconCatalog.Suggest(IconCatalog.CustomSvgs, name, isGlobal ? "globe" : "workspace")[0].Key;
        await SaveIconAsync(new PinIcon(PinIconKind.CustomSvg, key, pathRaw.Length == 0 ? null : pathRaw, bgRaw.Length == 0 ? null : bgRaw));
    }

    private async Task SaveIconAsync(PinIcon? icon)
    {
        if (SelectedShortcutId() is not { } id) return;
        ErrorBar.Report(await _ui.Coordinator.UpdateConfigAsync(c =>
        {
            if (id == DockProjector.GlobalShortcutId)
                return Result<TaviConfig>.Ok(c with { Dock = c.Dock with { GlobalIcon = icon } });
            return Result<TaviConfig>.Ok(c with
            {
                Workspaces = c.Workspaces.Select(w => w.Id == id ? w with { Icon = icon } : w).ToList(),
            });
        }, CancellationToken.None));
    }
}
