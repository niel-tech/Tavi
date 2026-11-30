using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tavi.App.Infrastructure;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Tavi.Core;
using Tavi.Core.Launch;
using Tavi.Core.Model;
using Tavi.Core.Serialization;
using Tavi.Core.Tree;
using Tavi.Core.Validation;

namespace Tavi.App;

/// <summary>
/// Entries editor (docs/04): tree of the selected scope plus a detail form with explicit Save/Revert. Every change goes
/// through <see cref="ConfigTree"/> and the coordinator, so validation, limits and cycle protection are the same as for
/// the dock and for imports. Drag and the toolbar are two ways to run the same tree operations.
/// </summary>
internal sealed partial class EntriesPage : UserControl, ISettingsPage
{
    private readonly HashSet<Guid> _collapsed = [];
    private readonly Dictionary<TreeViewNode, Pin> _nodePins = [];
    private UiContext _ui = null!;
    private Window _owner = null!;
    private Guid? _scope;
    private Guid? _selectedId;
    private Guid? _pendingSelect;
    private Pin? _loaded;
    private IReadOnlyList<Pin>? _lastRoots;
    private bool _updating;
    private string? _selectedIconKey;
    private bool _showAllIcons;
    private int _selectedIconIndex;
    private int _fileIconLoadEpoch;

    public EntriesPage()
    {
        InitializeComponent();
        Tree.Expanding += (_, e) => { if (_nodePins.TryGetValue(e.Node, out var pin)) _collapsed.Remove(pin.Id); };
        Tree.Collapsed += (_, e) => { if (_nodePins.TryGetValue(e.Node, out var pin)) _collapsed.Add(pin.Id); };
    }

    /// <summary>
    /// Builds one tree row. The content is a native UIElement and the entry is looked up through <see cref="_nodePins"/>:
    /// a managed object stored in TreeViewNode.Content does not come back as its own type, so it cannot be used as the key.
    /// </summary>
    private TreeViewNode BuildNode(Pin pin)
    {
        var label = string.IsNullOrWhiteSpace(pin.Name) ? "\u2014" : pin.Name;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(UiHelpers.Glyph(UiHelpers.GlyphFor(pin.Kind), 14));
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        if (pin.ReviewState == ReviewState.NeedsReview)
            row.Children.Add(UiHelpers.Glyph("\uE7BA", 12));
        // The UIA name of a TreeViewItem otherwise falls back to the node's type name.
        AutomationHelper.Name(row, label);

        var node = new TreeViewNode { Content = row };
        _nodePins[node] = pin;
        foreach (var child in pin.Children ?? []) node.Children.Add(BuildNode(child));
        return node;
    }

    private Pin? SelectedPin() => Tree.SelectedNode is { } n && _nodePins.TryGetValue(n, out var pin) ? pin : null;

    public void Bind(UiContext ui, Window owner)
    {
        _ui = ui;
        _owner = owner;
        MoveButton.Flyout = TargetFlyout(move: true);
        CopyToButton.Flyout = TargetFlyout(move: false);
        CaptureButton.Click += OnCapture;
        ApplyText();
    }

    public void ApplyText()
    {
        PageTitle.Text = Loc.Get("entries.title");
        ScopeBox.Header = Loc.Get("entries.scope");
        Tip(AddFileButton, "entries.addFile");
        Tip(AddFolderButton, "entries.addFolder");
        Tip(AddUrlButton, "entries.addUrl");
        Tip(AddGroupButton, "entries.addGroup");
        Tip(UpButton, "entries.up");
        Tip(DownButton, "entries.down");
        Tip(CopyButton, "entries.duplicate");
        Tip(MoveButton, "entries.moveTo");
        Tip(CopyToButton, "entries.copyTo");
        Tip(RemoveButton, "entries.remove");
        NameBox.Header = Loc.Get("entries.name");
        TargetBox.Header = Loc.Get("entries.target");
        BrowseButton.Content = Loc.Get("entries.browse");
        ArgsBox.Header = Loc.Get("entries.arguments");
        WorkDirBox.Header = Loc.Get("entries.workingDirectory");
        ModeBox.Header = Loc.Get("entries.mode");
        HintBox.Header = Loc.Get("entries.usernameHint");
        AutoStartBox.Content = Loc.Get("entries.autoStart");
        IconHeader.Text = Loc.Get("entries.iconSection");
        IconKindBox.Header = Loc.Get("entries.iconMode");
        IconBox.Header = Loc.Get("entries.icon");
        IconFileBox.Header = Loc.Get("entries.iconFile");
        BrowseIconFileButton.Content = Loc.Get("entries.browse");
        FileIconsEmptyText.Text = Loc.Get("entries.iconFileEmpty");
        PathColorLabel.Text = Loc.Get("entries.iconPathColor");
        BgColorLabel.Text = Loc.Get("entries.iconBackgroundColor");
        BuildColorSwatches();
        PlacementHeader.Text = Loc.Get("entries.placement");
        CaptureButton.Content = Loc.Get("entries.capture");
        ClearPlacementButton.Content = Loc.Get("entries.clearPlacement");
        ReviewBar.Title = Loc.Get("entries.reviewTitle");
        ReviewBar.Message = Loc.Get("entries.reviewMessage");
        ReviewButton.Content = Loc.Get("entries.reviewAllow");
        SaveButton.Content = Loc.Get("common.save");
        RevertButton.Content = Loc.Get("common.revert");
        EmptyHint.Text = Loc.Get("entries.empty");
        if (_ui is not null)
        {
            _lastRoots = null;
            _loaded = null;
            Refresh(_ui.Coordinator.State);
        }
    }

    private static void Tip(Button button, string key)
    {
        var text = Loc.Get(key);
        ToolTipService.SetToolTip(button, text);
        AutomationHelper.Name(button, text);
    }

    /// <summary>Shows the given entry (any scope) or, when only a group is given, prepares adding into it.</summary>
    public void Show(Guid? selectPin, Guid? addToGroup)
    {
        var target = selectPin ?? addToGroup;
        if (target is not { } id || ConfigTree.Find(_ui.Coordinator.State.Config, id) is not { } found) return;
        _scope = found.WorkspaceId;
        _pendingSelect = id;
        _lastRoots = null;
        Refresh(_ui.Coordinator.State);
    }

    // ---- state -> view ------------------------------------------------------------------------------------------------

    public void Refresh(AppState state)
    {
        _updating = true;
        try
        {
            FillScopes(state);
            var canSave = state.CanSave;
            var roots = ConfigTree.GetRoots(state.Config, _scope) ?? [];
            if (!ReferenceEquals(roots, _lastRoots))
            {
                _lastRoots = roots;
                Tree.RootNodes.Clear();
                _nodePins.Clear();
                foreach (var pin in roots) Tree.RootNodes.Add(BuildNode(pin));
                ExpandAll(Tree.RootNodes);
            }

            var select = _pendingSelect ?? _selectedId;
            _pendingSelect = null;
            var node = select is { } id ? FindNode(Tree.RootNodes, id) : null;
            if (node is not null) Tree.SelectedNode = node;
            else if (select is not null) Tree.SelectedNode = null;
            _selectedId = SelectedPin()?.Id;

            var saved = _selectedId is { } sel ? ConfigTree.Find(state.Config, sel)?.Pin : null;
            if (!ReferenceEquals(saved, _loaded)) LoadEditor(saved);
            UpdateToolbar(state, canSave);
            Validate();
        }
        finally
        {
            _updating = false;
        }
    }

    private void FillScopes(AppState state)
    {
        var wanted = new List<(Guid? Id, string Name)> { (null, Loc.Get("dock.global")) };
        wanted.AddRange(state.Config.Workspaces.Select(w => ((Guid?)w.Id, w.Name)));
        if (wanted.All(w => w.Id != _scope)) _scope = null;

        var current = ScopeBox.Items.OfType<ComboBoxItem>().Select(i => ((Guid?)i.Tag, (string)i.Content)).ToList();
        if (!current.SequenceEqual(wanted.Select(w => (w.Id, w.Name))))
        {
            ScopeBox.Items.Clear();
            foreach (var (id, name) in wanted) ScopeBox.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        }

        ScopeBox.SelectedItem = ScopeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (Guid?)i.Tag == _scope);
    }

    private void ExpandAll(IList<TreeViewNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (_nodePins.TryGetValue(node, out var pin) && pin.IsGroup) node.IsExpanded = !_collapsed.Contains(pin.Id);
            ExpandAll(node.Children);
        }
    }

    private TreeViewNode? FindNode(IList<TreeViewNode> nodes, Guid id)
    {
        foreach (var node in nodes)
        {
            if (_nodePins.TryGetValue(node, out var pin) && pin.Id == id) return node;
            if (FindNode(node.Children, id) is { } nested) return nested;
        }

        return null;
    }

    private void UpdateToolbar(AppState state, bool canSave)
    {
        var selected = _selectedId;
        var hasSelection = selected is not null;
        var roots = ConfigTree.GetRoots(state.Config, _scope) ?? [];
        var index = -1;
        var count = 0;
        if (selected is { } id && PinTree.TryLocate(roots, id, out var parent, out index))
            count = parent is null ? roots.Count : PinTree.Find(roots, parent.Value)?.Children?.Count ?? 0;

        foreach (var b in new[] { AddFileButton, AddFolderButton, AddUrlButton, AddGroupButton }) b.IsEnabled = canSave;
        UpButton.IsEnabled = canSave && hasSelection && index > 0;
        DownButton.IsEnabled = canSave && hasSelection && index >= 0 && index < count - 1;
        CopyButton.IsEnabled = canSave && hasSelection;
        MoveButton.IsEnabled = canSave && hasSelection;
        CopyToButton.IsEnabled = canSave && hasSelection;
        RemoveButton.IsEnabled = canSave && hasSelection;
        Tree.CanDragItems = Tree.CanReorderItems = canSave;
    }

    // ---- editor -------------------------------------------------------------------------------------------------------

    private void LoadEditor(Pin? pin)
    {
        _loaded = pin;
        EditorHost.Visibility = pin is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Visibility = pin is null ? Visibility.Visible : Visibility.Collapsed;
        if (pin is null) return;

        var leaf = !pin.IsGroup;
        NameBox.Text = pin.Name;
        KindText.Text = Loc.Format("entries.kind", Loc.Get("kind." + pin.Kind));
        foreach (UIElement element in new UIElement[] { TargetRow, ArgsBox, WorkDirBox, ModeBox, ModeNote, HintBox, AutoStartBox, PlacementPanel, PreviewText })
            element.Visibility = leaf ? Visibility.Visible : Visibility.Collapsed;
        BrowseButton.Visibility = pin.Kind == ItemKind.Url ? Visibility.Collapsed : Visibility.Visible;
        ReviewBar.Visibility = pin.ReviewState == ReviewState.NeedsReview ? Visibility.Visible : Visibility.Collapsed;

        LoadIconEditor(pin);
        if (!leaf) return;

        TargetBox.Text = pin.Target ?? "";
        ArgsBox.Text = string.Join("\r", pin.Arguments);
        WorkDirBox.Text = pin.WorkingDirectory ?? "";
        HintBox.Text = pin.UsernameHint ?? "";
        AutoStartBox.IsChecked = pin.AutoStart;
        IconBox.Text = pin.IconPath ?? "";

        ModeBox.Items.Clear();
        foreach (var mode in KindModes.Allowed(pin.Kind)) ModeBox.Items.Add(new ComboBoxItem { Content = Loc.Get("mode." + mode), Tag = mode });
        ModeBox.SelectedItem = ModeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (LaunchMode)i.Tag == pin.LaunchMode);
        ModeBox.IsEnabled = ModeBox.Items.Count > 1;

        ShowPlacement(pin);
        UpdateModeDependents();
        PreviewText.Text = Preview(pin);
    }

    private void ShowPlacement(Pin pin)
    {
        PlacementText.Text = pin.Placement is { } p
            ? Loc.Format("entries.placementValue", p.X, p.Y, p.Width, p.Height, Loc.Get("state." + p.State))
            : Loc.Get("entries.placementNone");
        ClearPlacementButton.IsEnabled = pin.Placement is not null && _ui.Coordinator.State.CanSave;
        CaptureButton.IsEnabled = _ui.Coordinator.State.CanSave;
    }

    private void UpdateModeDependents()
    {
        var mode = SelectedMode();
        ModeNote.Text = mode switch
        {
            LaunchMode.Elevated => Loc.Get("mode.note.elevated"),
            LaunchMode.OtherUser => Loc.Get("mode.note.otherUser"),
            LaunchMode.OtherUserElevated => Loc.Get("mode.note.otherUserElevated"),
            LaunchMode.NetworkOnly => Loc.Get("mode.note.networkOnly"),
            _ => "",
        };
        ModeNote.Visibility = ModeNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        HintBox.IsEnabled = mode is LaunchMode.OtherUser or LaunchMode.OtherUserElevated or LaunchMode.NetworkOnly;
    }

    private LaunchMode SelectedMode() => ModeBox.SelectedItem is ComboBoxItem { Tag: LaunchMode m } ? m : LaunchMode.Normal;

    /// <summary>What would actually run, from the same planner the launcher uses. Informational; review decisions are made on this text.</summary>
    private static string Preview(Pin pin)
    {
        var context = new LaunchPlannerContext(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
        var plan = LaunchPlanner.Build(pin with { ReviewState = ReviewState.Trusted }, null, context);
        if (!plan.Success) return plan.Error!.Message;
        var p = plan.Value!;
        var command = p.Route is LaunchRoute.ShellOpen or LaunchRoute.ResolveShortcut ? p.FileName : p.CommandLine;
        return $"{Loc.Get("entries.preview")}\r\n{p.Route}\r\n{command}";
    }

    private Pin? Saved() => _selectedId is { } id ? ConfigTree.Find(_ui.Coordinator.State.Config, id)?.Pin : null;

    private Pin? BuildDraft()
    {
        if (Saved() is not { } saved) return null;
        var icon = BuildDraftIcon();
        if (saved.IsGroup) return saved with { Name = NameBox.Text.Trim(), Icon = icon };
        var mode = SelectedMode();
        static string? NullIfBlank(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        return saved with
        {
            Name = NameBox.Text.Trim(),
            Target = NullIfBlank(TargetBox.Text),
            Arguments = ArgsBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries),
            WorkingDirectory = NullIfBlank(WorkDirBox.Text),
            LaunchMode = mode,
            UsernameHint = mode is LaunchMode.OtherUser or LaunchMode.OtherUserElevated or LaunchMode.NetworkOnly ? NullIfBlank(HintBox.Text) : null,
            AutoStart = AutoStartBox.IsChecked == true,
            IconPath = SelectedIconKind() == PinIconKind.Default ? NullIfBlank(IconBox.Text) : null,
            Icon = icon,
        };
    }

    private static bool SamePin(Pin a, Pin b) =>
        a.Name == b.Name && a.Target == b.Target && a.Arguments.SequenceEqual(b.Arguments) && a.WorkingDirectory == b.WorkingDirectory
        && a.LaunchMode == b.LaunchMode && a.UsernameHint == b.UsernameHint && a.AutoStart == b.AutoStart
        && a.IconPath == b.IconPath && Equals(a.Icon, b.Icon);

    private void Validate()
    {
        if (Saved() is not { } saved || BuildDraft() is not { } draft)
        {
            SaveButton.IsEnabled = RevertButton.IsEnabled = false;
            ValidationText.Text = "";
            return;
        }

        var validation = ConfigValidator.ValidatePin(draft);
        var dirty = !SamePin(draft, saved);
        ValidationText.Text = validation.IsValid ? "" : string.Join("\r", validation.Issues.Select(i => i.Message));
        ValidationText.Visibility = validation.IsValid ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.IsEnabled = _ui.Coordinator.State.CanSave && validation.IsValid && dirty;
        RevertButton.IsEnabled = dirty;
    }

    private void OnEdited(object sender, object e)
    {
        if (_updating || _loaded is null) return;
        UpdateModeDependents();
        UpdateIconPreview();
        Validate();
    }

    // ---- icon picker --------------------------------------------------------------------------------------------------

    private void LoadIconEditor(Pin pin)
    {
        _showAllIcons = false;
        var kind = pin.Icon?.Kind ?? PinIconKind.Default;
        _selectedIconKey = pin.Icon?.Key;
        _selectedIconIndex = pin.Icon?.Index ?? 0;

        IconKindBox.Items.Clear();
        IconKindBox.Items.Add(new ComboBoxItem { Content = Loc.Get("entries.iconModeDefault"), Tag = PinIconKind.Default });
        IconKindBox.Items.Add(new ComboBoxItem { Content = Loc.Get("entries.iconModeWindows"), Tag = PinIconKind.WindowsGlyph });
        IconKindBox.Items.Add(new ComboBoxItem { Content = Loc.Get("entries.iconModeSvg"), Tag = PinIconKind.CustomSvg });
        IconKindBox.Items.Add(new ComboBoxItem { Content = Loc.Get("entries.iconModeFile"), Tag = PinIconKind.FileIcon });
        IconKindBox.SelectedItem = IconKindBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (PinIconKind)i.Tag == kind) ?? IconKindBox.Items[0];

        IconFileBox.Text = kind == PinIconKind.FileIcon ? (pin.Icon?.Key ?? "") : DefaultIconSourcePath(pin);
        PathColorBox.Text = pin.Icon?.PathColor ?? "";
        BgColorBox.Text = pin.Icon?.BackgroundColor ?? "";
        UpdateIconPickerVisibility(pin);
        UpdateIconPreview();
    }

    private static string DefaultIconSourcePath(Pin pin) =>
        !pin.IsGroup && !string.IsNullOrWhiteSpace(pin.Target) && WindowsPath.HasExtension(pin.Target, ".exe", ".dll", ".ico")
            ? pin.Target
            : "";

    private PinIconKind SelectedIconKind() =>
        IconKindBox.SelectedItem is ComboBoxItem { Tag: PinIconKind k } ? k : PinIconKind.Default;

    private PinIcon? BuildDraftIcon()
    {
        static string? CleanColor(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        var kind = SelectedIconKind();
        return kind switch
        {
            PinIconKind.WindowsGlyph => new PinIcon(PinIconKind.WindowsGlyph, _selectedIconKey ?? IconCatalog.WindowsGlyphs[0].Key),
            PinIconKind.CustomSvg => new PinIcon(PinIconKind.CustomSvg, _selectedIconKey ?? IconCatalog.CustomSvgs[0].Key, CleanColor(PathColorBox.Text), CleanColor(BgColorBox.Text)),
            PinIconKind.FileIcon => new PinIcon(PinIconKind.FileIcon, IconFileBox.Text.Trim(), Index: Math.Max(0, _selectedIconIndex)),
            _ => null,
        };
    }

    private void OnIconKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _loaded is null) return;
        _showAllIcons = false;
        var kind = SelectedIconKind();
        if (kind == PinIconKind.WindowsGlyph && IconCatalog.FindWindowsGlyph(_selectedIconKey) is null)
            _selectedIconKey = IconCatalog.Suggest(IconCatalog.WindowsGlyphs, _loaded)[0].Key;
        else if (kind == PinIconKind.CustomSvg && IconCatalog.FindCustomSvg(_selectedIconKey) is null)
            _selectedIconKey = IconCatalog.Suggest(IconCatalog.CustomSvgs, _loaded)[0].Key;
        else if (kind == PinIconKind.FileIcon && string.IsNullOrWhiteSpace(IconFileBox.Text))
        {
            _updating = true;
            IconFileBox.Text = DefaultIconSourcePath(_loaded);
            _selectedIconIndex = 0;
            _updating = false;
        }

        UpdateIconPickerVisibility(_loaded);
        UpdateIconPreview();
        Validate();
    }

    private void OnIconFileChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating || _loaded is null || SelectedIconKind() != PinIconKind.FileIcon) return;
        _selectedIconIndex = 0;
        _ = LoadFileIconsAsync(IconFileBox.Text.Trim());
        UpdateIconPreview();
        Validate();
    }

    private async void OnBrowseIconFile(object sender, RoutedEventArgs e)
    {
        var path = await Dialogs.PickFileAsync(_owner, ".exe", ".dll", ".ico");
        if (path is null) return;
        _selectedIconIndex = 0;
        IconFileBox.Text = path;
    }

    private async Task LoadFileIconsAsync(string path)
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

        RenderFileIcons(icons);
    }

    private void RenderFileIcons(IReadOnlyList<IconImage> icons)
    {
        FileIconsGrid.Children.Clear();
        StackPanel? row = null;
        for (var i = 0; i < icons.Count; i++)
        {
            if (i % 6 == 0)
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                FileIconsGrid.Children.Add(row);
            }

            var index = i;
            var selected = index == _selectedIconIndex;
            var button = new Button
            {
                Width = 44, Height = 44, Padding = new Thickness(4),
                Content = new Image { Source = UiHelpers.ToBitmap(icons[i]), Width = 32, Height = 32, Stretch = Stretch.Uniform },
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = UiHelpers.ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush"),
            };
            ToolTipService.SetToolTip(button, $"#{index}");
            AutomationHelper.Name(button, $"Icon {index}");
            button.Click += (_, _) =>
            {
                _selectedIconIndex = index;
                RenderFileIcons(icons);
                UpdateIconPreview();
                Validate();
            };
            row!.Children.Add(button);
        }
    }

    private void OnToggleMoreIcons(object sender, RoutedEventArgs e)
    {
        if (_loaded is null) return;
        _showAllIcons = !_showAllIcons;
        RenderIconSuggestions(_loaded);
    }

    private void OnSvgColorChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating || _loaded is null) return;
        RenderIconSuggestions(_loaded);
        UpdateIconPreview();
        Validate();
    }

    private void UpdateIconPickerVisibility(Pin pin)
    {
        var kind = SelectedIconKind();
        IconBox.Visibility = kind == PinIconKind.Default && !pin.IsGroup ? Visibility.Visible : Visibility.Collapsed;
        IconPickerPanel.Visibility = kind is PinIconKind.WindowsGlyph or PinIconKind.CustomSvg ? Visibility.Visible : Visibility.Collapsed;
        FileIconPanel.Visibility = kind == PinIconKind.FileIcon ? Visibility.Visible : Visibility.Collapsed;
        SvgColorsPanel.Visibility = kind == PinIconKind.CustomSvg ? Visibility.Visible : Visibility.Collapsed;
        if (IconPickerPanel.Visibility == Visibility.Visible) RenderIconSuggestions(pin);
        if (FileIconPanel.Visibility == Visibility.Visible) _ = LoadFileIconsAsync(IconFileBox.Text.Trim());
    }

    private void RenderIconSuggestions(Pin pin)
    {
        IconSuggestionsPanel.Children.Clear();
        var kind = SelectedIconKind();
        var catalog = kind == PinIconKind.WindowsGlyph ? IconCatalog.WindowsGlyphs : IconCatalog.CustomSvgs;
        var ordered = IconCatalog.Suggest(catalog, pin);
        var visible = _showAllIcons ? ordered : ordered.Take(5).ToList();
        var isGerman = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("de", StringComparison.OrdinalIgnoreCase);
        var pathColor = string.IsNullOrWhiteSpace(PathColorBox.Text) ? null : PathColorBox.Text.Trim();
        var bgColor = string.IsNullOrWhiteSpace(BgColorBox.Text) ? null : BgColorBox.Text.Trim();

        StackPanel? row = null;
        for (var i = 0; i < visible.Count; i++)
        {
            if (i % 5 == 0)
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                IconSuggestionsPanel.Children.Add(row);
            }

            var entry = visible[i];
            var selected = string.Equals(entry.Key, _selectedIconKey, StringComparison.OrdinalIgnoreCase);
            var cell = new Grid { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (kind == PinIconKind.WindowsGlyph)
                cell.Children.Add(UiHelpers.Glyph(entry.Data, 20));
            else
                cell.Children.Add(UiHelpers.RenderSvg(entry.Data, 28, pathColor, bgColor));

            var button = new Button
            {
                Width = 44, Height = 44, Padding = new Thickness(0), Content = cell,
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = UiHelpers.ThemeBrush(selected ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush"),
            };
            var label = isGerman ? entry.LabelDe : entry.LabelEn;
            ToolTipService.SetToolTip(button, label);
            AutomationHelper.Name(button, label);
            button.Click += (_, _) =>
            {
                _selectedIconKey = entry.Key;
                RenderIconSuggestions(pin);
                UpdateIconPreview();
                Validate();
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
                var value = hex;
                swatch.Click += (_, _) => box.Text = value;
                target.Children.Add(swatch);
            }
        }

        Fill(PathColorSwatches, PathColorBox, Loc.Get("entries.iconColorDefault"));
        Fill(BgColorSwatches, BgColorBox, Loc.Get("entries.iconColorTransparent"));
    }

    private void UpdateIconPreview()
    {
        if (BuildDraft() is not { } draft) return;
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        UiHelpers.BindPinIcon(IconPreview, _ui.Icons, draft, 32, scale);
    }

    private void OnNameKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Enter || !SaveButton.IsEnabled) return;
        e.Handled = true;
        OnSave(sender, new RoutedEventArgs());
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (BuildDraft() is not { } draft) return;
        await ApplyAsync(c => ConfigTree.Update(c, draft));
    }

    private void OnRevert(object sender, RoutedEventArgs e)
    {
        _updating = true;
        LoadEditor(Saved());
        _updating = false;
        Validate();
    }

    private async void OnBrowse(object sender, RoutedEventArgs e)
    {
        if (Saved() is not { } pin) return;
        var path = pin.Kind == ItemKind.Folder
            ? await Dialogs.PickFolderAsync(_owner)
            : await Dialogs.PickFileAsync(_owner, pin.Kind switch
            {
                ItemKind.Executable => [".exe"],
                ItemKind.Script => [".ps1"],
                ItemKind.Shortcut => [".lnk", ".url"],
                ItemKind.Rdp => [".rdp"],
                _ => ["*"],
            });
        if (path is not null) TargetBox.Text = path;
    }

    private async void OnReview(object sender, RoutedEventArgs e)
    {
        if (Saved() is not { } saved || BuildDraft() is not { } draft) return;
        if (!SamePin(saved, draft))
        {
            await Dialogs.InfoAsync(XamlRoot, Loc.Get("entries.reviewTitle"), Loc.Get("entries.reviewSaveFirst"));
            return;
        }

        // The decision is made on exactly what would run; nothing imported ever runs before this explicit step.
        var body = Loc.Format("entries.reviewBody", saved.Name) + "\r\n\r\n" + Preview(saved);
        if (!await Dialogs.ConfirmAsync(XamlRoot, Loc.Get("entries.reviewTitle"), body, Loc.Get("entries.reviewAllow"))) return;
        await ApplyAsync(c => Result<TaviConfig>.Ok(ConfigPortability.MarkReviewed(c, saved.Id)));
    }

    private async void OnClearPlacement(object sender, RoutedEventArgs e)
    {
        if (Saved() is { } pin) await ApplyAsync(c => ConfigTree.Update(c, pin with { Placement = null }));
    }

    private void OnCapture(object sender, RoutedEventArgs e)
    {
        if (Saved() is not { } pin) return;
        var flyout = new MenuFlyout();
        foreach (var window in _ui.Windows.Windows.Take(40))
        {
            var title = window.Title.Length > 70 ? window.Title[..70] + "\u2026" : window.Title;
            var item = new MenuFlyoutItem { Text = title };
            var hwnd = window.Hwnd;
            item.Click += async (_, _) => ErrorBar.Report(await _ui.Coordinator.CapturePlacementAsync(pin.Id, hwnd, CancellationToken.None));
            flyout.Items.Add(item);
        }

        if (flyout.Items.Count == 0) flyout.Items.Add(new MenuFlyoutItem { Text = Loc.Get("entries.noWindows"), IsEnabled = false });
        flyout.ShowAt(CaptureButton);
    }

    // ---- tree operations ----------------------------------------------------------------------------------------------

    private async Task ApplyAsync(Func<TaviConfig, Result<TaviConfig>> edit, Guid? select = null)
    {
        if (select is not null) _pendingSelect = select;
        ErrorBar.Report(await _ui.Coordinator.UpdateConfigAsync(edit, CancellationToken.None));
    }

    private void OnScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _ui is null || ScopeBox.SelectedItem is not ComboBoxItem item) return;
        _scope = (Guid?)item.Tag;
        _selectedId = null;
        _lastRoots = null;
        Refresh(_ui.Coordinator.State);
    }

    private void OnTreeSelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (_updating || _ui is null) return;
        _selectedId = SelectedPin()?.Id;
        _updating = true;
        LoadEditor(Saved());
        UpdateToolbar(_ui.Coordinator.State, _ui.Coordinator.State.CanSave);
        _updating = false;
        Validate();
    }

    /// <summary>Where a new entry goes: into the selected group, after the selected entry, or at the end of the scope.</summary>
    private (PinLocation Location, int Index) InsertionPoint()
    {
        var config = _ui.Coordinator.State.Config;
        var roots = ConfigTree.GetRoots(config, _scope) ?? [];
        if (_selectedId is { } id && PinTree.Find(roots, id) is { } selected)
        {
            if (selected.IsGroup) return (new PinLocation(_scope, id), int.MaxValue);
            if (PinTree.TryLocate(roots, id, out var parent, out var index)) return (new PinLocation(_scope, parent), index + 1);
        }

        return (new PinLocation(_scope), int.MaxValue);
    }

    private Task AddAsync(Pin pin)
    {
        var (location, index) = InsertionPoint();
        return ApplyAsync(c => ConfigTree.Add(c, location, index, pin), pin.Id);
    }

    private async void OnAddFile(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.PickFileAsync(_owner, "*") is { } path) await AddAsync(PinFactory.FromPath(path, isDirectory: false));
    }

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.PickFolderAsync(_owner) is { } path) await AddAsync(PinFactory.FromPath(path, isDirectory: true));
    }

    private async void OnAddUrl(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.AskTextAsync(XamlRoot, Loc.Get("entries.addUrl"), Loc.Get("entries.urlHeader"), "https://") is { } url) await AddAsync(PinFactory.FromUrl(url));
    }

    private async void OnAddGroup(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.AskTextAsync(XamlRoot, Loc.Get("entries.addGroup"), Loc.Get("entries.name")) is { } name) await AddAsync(PinFactory.NewGroup(name));
    }

    private async void OnUp(object sender, RoutedEventArgs e) => await ReorderAsync(-1);

    private async void OnDown(object sender, RoutedEventArgs e) => await ReorderAsync(1);

    private async Task ReorderAsync(int delta)
    {
        if (_selectedId is not { } id) return;
        var roots = ConfigTree.GetRoots(_ui.Coordinator.State.Config, _scope) ?? [];
        if (!PinTree.TryLocate(roots, id, out _, out var index)) return;
        await ApplyAsync(c => ConfigTree.Reorder(c, id, index + delta), id);
    }

    private async void OnDuplicate(object sender, RoutedEventArgs e)
    {
        if (_selectedId is not { } id) return;
        var roots = ConfigTree.GetRoots(_ui.Coordinator.State.Config, _scope) ?? [];
        if (!PinTree.TryLocate(roots, id, out var parent, out var index)) return;
        await ApplyAsync(c => ConfigTree.Copy(c, id, new PinLocation(_scope, parent), index + 1));
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Saved() is not { } pin) return;
        var count = PinTree.Count([pin]);
        var body = pin.IsGroup && count > 1 ? Loc.Format("menu.removeGroupConfirm", pin.Name, count - 1) : Loc.Format("menu.removeConfirm", pin.Name);
        if (!await Dialogs.ConfirmAsync(XamlRoot, Loc.Get("entries.remove"), body, Loc.Get("menu.removeYes"), destructive: true)) return;
        _selectedId = null;
        await ApplyAsync(c => ConfigTree.Remove(c, pin.Id));
    }

    private MenuFlyout TargetFlyout(bool move)
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            if (_selectedId is not { } id) return;
            foreach (var target in PinTargets.List(_ui.Coordinator.State.Config, Loc.Get("dock.global"), move ? id : null))
            {
                var item = new MenuFlyoutItem { Text = target.Label };
                var location = target.Location;
                item.Click += async (_, _) => await ApplyAsync(
                    c => move ? ConfigTree.Move(c, id, location, int.MaxValue) : ConfigTree.Copy(c, id, location, int.MaxValue),
                    move ? id : null);
                flyout.Items.Add(item);
            }
        };
        return flyout;
    }

    /// <summary>
    /// Internal drag (docs/04): the tree control has already shown the result; the authoritative change is applied through
    /// <see cref="ConfigTree.Move"/> (which refuses cycles and over-deep nesting) and the view is then rebuilt from state, so a
    /// refused or ambiguous drop can never leave the tree showing something that is not stored.
    /// </summary>
    /// <summary>The drag event may report the node or its content; both are matched by reference, never by cast.</summary>
    private TreeViewNode? FindNodeByItem(object item)
    {
        foreach (var node in _nodePins.Keys)
        {
            if (ReferenceEquals(node, item) || ReferenceEquals(node.Content, item)) return node;
        }

        return null;
    }

    private async void OnDragCompleted(TreeView sender, TreeViewDragItemsCompletedEventArgs args)
    {
        try
        {
            // After the drop the tree control has already placed the node; its structural position is the authoritative target.
            if (args.Items.Count != 1 || FindNodeByItem(args.Items[0]) is not { } node || !_nodePins.TryGetValue(node, out var moved)) return;

            // Only a group can receive children; anything else leaves the tree unchanged and the view is rebuilt from state.
            var parentNode = node.Parent;
            Guid? parentGroupId = null;
            if (parentNode is not null)
            {
                if (!_nodePins.TryGetValue(parentNode, out var parentPin) || !parentPin.IsGroup) return;
                parentGroupId = parentPin.Id;
            }

            var siblings = parentNode?.Children ?? Tree.RootNodes;
            var index = siblings.IndexOf(node);
            var location = new PinLocation(_scope, parentGroupId);
            if (index >= 0) await ApplyAsync(c => ConfigTree.Move(c, moved.Id, location, index), moved.Id);
        }
        finally
        {
            _lastRoots = null;
            Refresh(_ui.Coordinator.State);
        }
    }
}
