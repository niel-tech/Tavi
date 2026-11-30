using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavi.App.Infrastructure;
using Tavi.Core.Geometry;
using Tavi.Core.Model;
using Tavi.Windows;
using Windows.Graphics;

namespace Tavi.App;

/// <summary>One row of a menu or one tile of a group popup.</summary>
internal sealed record PopupEntry(
    string Text,
    Func<Task>? Invoke = null,
    string? Glyph = null,
    bool IsEnabled = true,
    string? Hint = null,
    bool IsChecked = false,
    bool IsSeparator = false,
    Pin? Pin = null,
    string? ImagePath = null,
    nint WindowHandle = 0,
    Action<RectPx>? Context = null,
    bool KeepsPopup = false,
    Func<Task<bool>>? Close = null);

/// <summary>What a group popup needs from its owner. Launching, editing and context menus stay in the dock window.</summary>
internal sealed record GroupActions(Func<Pin, Task> Launch, Action<Pin> Edit, Action<Pin> Add, Action<Pin, RectPx> Context);

/// <summary>
/// The single reusable popup surface for the workspace selector, group contents, context menus and short status messages
/// (docs/04). It is a bounded, borderless, topmost window anchored above the clicked dock icon. Menus and groups take
/// focus (keyboard navigation) and close on deactivation, Escape or a desktop change; messages never take focus.
/// </summary>
internal sealed partial class PopupWindow : Window
{
    private const int GapDip = 8, CornerDip = 12, MenuWidthDip = 320, RowDip = 40, TileWidthDip = 100, TileHeightDip = 104, CellGapDip = 12;
    private const int MaxMenuHeightDip = 560, MaxGroupRows = 4, SearchThreshold = 12;
    private const int ThumbTileWidthDip = 196, ThumbTileHeightDip = 148, ThumbPreviewWidthDip = 180, ThumbPreviewHeightDip = 104;

    private readonly UiContext _ui;
    private readonly DispatcherQueueTimer _messageTimer;
    private readonly DispatcherQueueTimer _hoverTimer;
    private readonly List<Pin> _stack = [];
    private readonly List<nint> _thumbnails = [];
    private readonly List<(FrameworkElement Slot, nint SourceHwnd)> _thumbSlots = [];
    // _anchor positions the popup (the whole dock, so it is centred above the dock); _source is the icon that opened it and
    // only bounds the hover area.
    private RectPx _anchor;
    private RectPx _source;
    private GroupActions? _actions;
    private IReadOnlyList<PopupEntry> _entries = [];
    private Action? _messageClick;
    private enum WindowPopupMode { None, Running, Thumbnails }

    private bool _isOpen;
    private bool _sticky;
    // True while the popup was shown without taking focus (hover popups, notices) and nobody has activated it since.
    private bool _passive;
    private WindowPopupMode _windowMode;

    // Enlarged preview of the window under the pointer in a window selection. The delay keeps a pointer sweeping across
    // the tiles from flashing a preview per tile.
    private readonly DispatcherQueueTimer _previewTimer;
    private WindowPreviewWindow? _preview;
    private nint _previewTarget;

    public PopupWindow(UiContext ui)
    {
        _ui = ui;
        InitializeComponent();
        UiHelpers.MakeSurface(this, noActivate: false);
        _messageTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _messageTimer.IsRepeating = false;
        _messageTimer.Interval = TimeSpan.FromSeconds(6);
        _messageTimer.Tick += (_, _) => Hide();
        _hoverTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _hoverTimer.IsRepeating = false;
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(300);
        _hoverTimer.Tick += (_, _) => CloseUnlessHovered();
        Activated += OnActivated;
        _previewTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _previewTimer.IsRepeating = false;
        _previewTimer.Interval = TimeSpan.FromMilliseconds(250);
        _previewTimer.Tick += (_, _) => ShowPreviewNow();
        Closed += (_, _) =>
        {
            ClearThumbnails();
            _preview?.Close();
        };
        Root.Tapped += (_, _) => { var click = _messageClick; if (click is not null) { Hide(); click(); } };
    }

    public bool IsOpen => _isOpen;

    /// <summary>Raised when a menu, group, window list or notice opens or closes, so the clock above the dock can yield.</summary>
    public event EventHandler? OpenStateChanged;

    /// <summary>
    /// Open but never focused: a hover popup or notice. A hover over another icon may replace it, whereas a popup the user
    /// has clicked or a menu is not taken away by a mere hover.
    /// </summary>
    public bool IsPassive => _isOpen && _passive;

    public void ShowMenu(RectPx anchor, string title, IReadOnlyList<PopupEntry> entries)
    {
        Reset(anchor);
        Heading.Text = title;
        Header.Visibility = string.IsNullOrEmpty(title) ? Visibility.Collapsed : Visibility.Visible;
        _entries = entries;
        FillRows(entries);
        var rows = entries.Sum(e => e.IsSeparator ? 9 : RowDip);
        var header = string.IsNullOrEmpty(title) ? 0 : 34;
        Present(MenuWidthDip, Math.Min(MaxMenuHeightDip, header + rows + 24), activate: true);
        FocusFirst(Rows);
    }

    /// <summary>
    /// A hover (<paramref name="sticky"/> false) shows the group without taking focus and closes when the pointer leaves
    /// icon and popup; any click or focus inside, or a click on the icon, makes it behave like the clicked popup.
    /// </summary>
    public void ShowGroup(RectPx anchor, Pin group, GroupActions actions, bool sticky = true)
    {
        Reset(anchor);
        _sticky = sticky;
        _actions = actions;
        _stack.Add(group);
        RenderGroup(activate: sticky);
        if (sticky) FocusFirst(Tiles);
    }

    /// <summary>
    /// Icon grid of the open programs, centered above the dock. Hover keeps it open without focus; a click makes it sticky
    /// until it deactivates. The window is sized so every icon fits, widening until the space above the dock runs out.
    /// </summary>
    public void ShowRunning(RectPx anchor, string title, IReadOnlyList<PopupEntry> entries, bool sticky)
    {
        Reset(anchor);
        _sticky = sticky;
        _windowMode = WindowPopupMode.Running;
        Heading.Text = title;
        Header.Visibility = Visibility.Visible;
        Tiles.Visibility = Visibility.Visible;
        _entries = entries;
        FillWindowTiles(entries);
        PresentRunning(entries.Count, activate: sticky);
        if (sticky) FocusFirst(Tiles);
    }

    /// <summary>
    /// Live DWM thumbnail chooser for a pinned application with open windows. Clicking a thumbnail toggles
    /// (activates or minimizes) that specific window; hovering keeps the chooser open without stealing focus.
    /// </summary>
    public void ShowWindowThumbnails(RectPx anchor, string title, IReadOnlyList<PopupEntry> entries, bool sticky)
    {
        Reset(anchor);
        _sticky = sticky;
        _windowMode = WindowPopupMode.Thumbnails;
        Heading.Text = title;
        Header.Visibility = Visibility.Visible;
        Tiles.Visibility = Visibility.Visible;
        _entries = entries;
        FillThumbnailTiles(entries);
        PresentThumbnails(entries.Count, activate: sticky);
        if (sticky) FocusFirst(Tiles);
    }

    private void PresentRunning(int count, bool activate)
    {
        var center = _anchor.Left + (_anchor.Width / 2);
        var monitor = WindowShaping.MonitorAt(center, _anchor.Top + (_anchor.Height / 2));
        double maxDip = 640;
        if (monitor is not null)
        {
            var scale = monitor.Dpi / 96.0;
            var side = PopupGeometry.SideOf(_ui.Coordinator.State.Config.Dock.Placement);
            var maxPx = side == PopupSide.Above
                ? PopupGeometry.MaxHeightAbove(_anchor, monitor.WorkArea, (int)Math.Ceiling(GapDip * scale))
                : Math.Max(0, monitor.WorkArea.Height - (int)Math.Ceiling(GapDip * 2 * scale));
            maxDip = Math.Max(TileHeightDip + 80, maxPx / scale);
        }

        var (width, height) = RunningSize(Math.Max(count, 1), maxDip);
        Present(width, height, activate);
    }

    private void PresentThumbnails(int count, bool activate)
    {
        var cols = Math.Max(1, Math.Min(count, 4));
        var rows = Math.Max(1, (int)Math.Ceiling(count / (double)cols));
        var width = (cols * (ThumbTileWidthDip + CellGapDip)) + 44;
        var height = 40 + (rows * (ThumbTileHeightDip + CellGapDip)) + 16;
        Present(width, height, activate);
        // Bind live DWM thumbnails once layout has positioned the preview borders inside the popup client area.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, BindThumbnails);
    }

    private void RefreshWindowEntries(IReadOnlyList<PopupEntry> remaining)
    {
        if (remaining.Count == 0)
        {
            Hide();
            return;
        }

        _entries = remaining;
        var activate = !_passive;
        if (_windowMode == WindowPopupMode.Thumbnails)
        {
            ClearThumbnails();
            FillThumbnailTiles(remaining);
            PresentThumbnails(remaining.Count, activate);
        }
        else if (_windowMode == WindowPopupMode.Running)
        {
            Heading.Text = Loc.Format("dock.openWindows", remaining.Count);
            FillWindowTiles(remaining);
            PresentRunning(remaining.Count, activate);
        }
    }

    public void CancelHoverClose() => _hoverTimer.Stop();

    public void ArmHoverClose()
    {
        if (!_sticky && _isOpen) _hoverTimer.Start();
    }

    /// <summary>
    /// Showing the popup can make the dock button report that the pointer left. The cursor is checked again so the
    /// popup stays while the pointer is on the button, on the way up, or on the popup itself.
    /// </summary>
    private void CloseUnlessHovered()
    {
        if (_sticky) return;
        var popup = WindowShaping.GetWindowRect(UiHelpers.HandleOf(this));
        if (WindowShaping.ContainsCursor(popup) || WindowShaping.ContainsCursor(_source) || WindowShaping.ContainsCursor(PopupGeometry.HoverBridge(_source, popup)))
        {
            _hoverTimer.Start();
            return;
        }

        Hide();
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e) => _hoverTimer.Stop();

    private void OnPointerLeft(object sender, PointerRoutedEventArgs e) => ArmHoverClose();

    /// <summary>Short notice above the dock. Never activates, so it cannot steal focus from the application the user is working in.</summary>
    public void ShowMessage(RectPx anchor, string text, Action? onClick = null)
    {
        Reset(anchor);
        Heading.Text = text;
        Heading.TextWrapping = TextWrapping.Wrap;
        Heading.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        Header.Visibility = Visibility.Visible;
        _messageClick = onClick;
        var lines = Math.Max(1, (int)Math.Ceiling(text.Length / 44.0));
        Present(MenuWidthDip, 24 + (lines * 22), activate: false);
        _messageTimer.Start();
    }

    public void Hide()
    {
        CancelPreview();
        _messageTimer.Stop();
        _hoverTimer.Stop();
        _sticky = false;
        _windowMode = WindowPopupMode.None;
        ClearThumbnails();
        if (!_isOpen) return;
        _isOpen = false;
        WindowShaping.Hide(UiHelpers.HandleOf(this));
        OpenStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Hovering a window tile previews that window; leaving the tile (or any change of the popup) ends the preview.</summary>
    private void HookPreview(GridViewItem tile, nint windowHandle)
    {
        if (windowHandle == 0) return;
        tile.PointerEntered += (_, _) => RequestPreview(windowHandle);
        // Only the tile that owns the current preview may end it: the next tile's enter can arrive before this exit.
        tile.PointerExited += (_, _) =>
        {
            if (_previewTarget == windowHandle) CancelPreview();
        };
    }

    private void RequestPreview(nint windowHandle)
    {
        _previewTarget = windowHandle;
        _previewTimer.Stop();
        if (_preview?.IsVisible == true) ShowPreviewNow();
        else _previewTimer.Start();
    }

    private void ShowPreviewNow()
    {
        if (!_isOpen || _previewTarget == 0) return;
        var monitor = WindowShaping.MonitorAt(_anchor.Left + (_anchor.Width / 2), _anchor.Top + (_anchor.Height / 2));
        if (monitor is null) return;
        _preview ??= new WindowPreviewWindow();
        _preview.Show(_previewTarget, monitor, UiHelpers.HandleOf(this), UiHelpers.ThemeOf(_ui.Coordinator.State.Config.Dock.Theme));
    }

    private void CancelPreview()
    {
        _previewTarget = 0;
        _previewTimer.Stop();
        _preview?.Hide();
    }

    private void Reset(RectPx anchor)
    {
        CancelPreview();
        _messageTimer.Stop();
        _hoverTimer.Stop();
        _sticky = false;
        _windowMode = WindowPopupMode.None;
        ClearThumbnails();
        Root.RequestedTheme = UiHelpers.ThemeOf(_ui.Coordinator.State.Config.Dock.Theme);
        // Every popup, whatever opened it, is centred on the dock and opens inward. Without a visible dock the opener's bounds are the only reference.
        _source = anchor;
        var dock = _ui.Services.Dock.Status;
        _anchor = dock.Visible && dock.Bounds.Width > 0 ? dock.Bounds : anchor;
        _stack.Clear();
        _actions = null;
        _messageClick = null;
        Heading.TextWrapping = TextWrapping.NoWrap;
        Heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        BackButton.Visibility = Visibility.Collapsed;
        Search.Visibility = Visibility.Collapsed;
        Search.Text = "";
        Footer.Visibility = Visibility.Collapsed;
        Footer.Children.Clear();
        Rows.Visibility = Tiles.Visibility = Visibility.Collapsed;
        Rows.Items.Clear();
        Tiles.Items.Clear();
        Search.PlaceholderText = Loc.Get("popup.search");
        AutomationHelper.Name(Search, Loc.Get("popup.search"));
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            Hide();
            return;
        }

        // The user clicked into a hover popup. A group then stays until Escape or a click elsewhere, because the search box
        // and the footer buttons need focus and must not vanish when the pointer wanders off.
        _passive = false;
        if (_actions is not null)
        {
            _sticky = true;
            _hoverTimer.Stop();
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Escape) return;
        e.Handled = true;
        Hide();
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_stack.Count > 1) _stack.RemoveAt(_stack.Count - 1);
        RenderGroup(activate: true);
        FocusFirst(Tiles);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => FillTiles(Filter());

    private async void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (EntryOf(e.ClickedItem) is not { } entry || !entry.IsEnabled) return;
        if (entry.Pin is { IsGroup: true } group)
        {
            _stack.Add(group);
            RenderGroup(activate: true);
            FocusFirst(Tiles);
            return;
        }

        // Close first for actions that launch or activate another window so focus lands there, not on this popup.
        // Submenu entries keep the popup open; hiding first would queue a Deactivated event that closes the submenu right after it opens.
        if (!entry.KeepsPopup) Hide();
        if (entry.Pin is { } pin && _actions is not null) await _actions.Launch(pin);
        else if (entry.Invoke is not null) await entry.Invoke();
    }

    /// <summary>
    /// ItemClick reports either the row or its content, depending on the control. The entry is stored on both, and a
    /// parent walk covers a click that lands on a child of the row.
    /// </summary>
    private static PopupEntry? EntryOf(object? clicked)
    {
        if (clicked is not DependencyObject node) return null;
        for (DependencyObject? current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is FrameworkElement { Tag: PopupEntry entry }) return entry;
        return null;
    }

    private void FillRows(IReadOnlyList<PopupEntry> entries)
    {
        Rows.Visibility = Visibility.Visible;
        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                Rows.Items.Add(new ListViewItem
                {
                    IsHitTestVisible = false, IsTabStop = false, MinHeight = 9, Padding = new Thickness(0),
                    Content = new Border { Height = 1, Background = UiHelpers.ThemeBrush("DividerStrokeColorDefaultBrush"), Margin = new Thickness(8, 0, 8, 0) },
                });
                continue;
            }

            var grid = new Grid { ColumnSpacing = 10, Tag = entry };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var glyph = entry.IsChecked ? "\uE73E" : entry.Glyph;
            if (glyph is not null)
            {
                var icon = UiHelpers.Glyph(glyph, 14);
                Grid.SetColumn(icon, 0);
                grid.Children.Add(icon);
            }

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = entry.Text, TextTrimming = TextTrimming.CharacterEllipsis });
            if (entry.Hint is { Length: > 0 } hint)
                text.Children.Add(new TextBlock { Text = hint, FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var item = new ListViewItem { Content = grid, Tag = entry, IsEnabled = entry.IsEnabled, MinHeight = entry.Hint is null ? RowDip : RowDip + 8 };
            AutomationHelper.Name(item, entry.Hint is null ? entry.Text : entry.Text + ", " + entry.Hint);
            Rows.Items.Add(item);
        }
    }

    private void RenderGroup(bool activate)
    {
        var group = _stack[^1];
        Tiles.Visibility = Visibility.Visible;
        Rows.Visibility = Visibility.Collapsed;
        Header.Visibility = Visibility.Visible;
        BackButton.Visibility = _stack.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        AutomationHelper.Name(BackButton, Loc.Get("popup.back"));
        Heading.Text = string.Join("  \u203A  ", _stack.Select(p => p.Name));

        var children = group.Children ?? [];
        _entries = children.Select(c => new PopupEntry(c.Name, Pin: c)).ToList();
        Search.Visibility = children.Count > SearchThreshold ? Visibility.Visible : Visibility.Collapsed;
        Search.Text = "";
        FillTiles(_entries);

        Footer.Children.Clear();
        Footer.Visibility = Visibility.Visible;
        Footer.Children.Add(FooterButton("\uE710", Loc.Get("popup.add"), () => { Hide(); _actions!.Add(group); }));
        Footer.Children.Add(FooterButton("\uE70F", Loc.Get("popup.editGroup"), () => { Hide(); _actions!.Edit(group); }));

        // GridView adds its own item margins and a scrollbar: each cell is measured with CellGapDip, otherwise the last column wraps out of view.
        var cols = Math.Clamp(children.Count, 3, 5);
        var rows = Math.Clamp((int)Math.Ceiling(children.Count / (double)cols), 1, MaxGroupRows);
        var height = 34 + (Search.Visibility == Visibility.Visible ? 42 : 0) + (rows * (TileHeightDip + CellGapDip)) + 52 + 24;
        Present((cols * (TileWidthDip + CellGapDip)) + 48, height, activate);
    }

    private Button FooterButton(string glyph, string text, Action click)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(UiHelpers.Glyph(glyph, 13));
        content.Children.Add(new TextBlock { Text = text });
        var button = new Button { Content = content, Padding = new Thickness(10, 5, 12, 5) };
        button.Click += (_, _) => click();
        return button;
    }

    private IReadOnlyList<PopupEntry> Filter()
    {
        var query = Search.Text.Trim();
        return query.Length == 0 ? _entries : _entries.Where(e => e.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    private void FillTiles(IReadOnlyList<PopupEntry> entries)
    {
        Tiles.Items.Clear();
        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        foreach (var entry in entries)
        {
            var pin = entry.Pin!;
            var host = new Grid { Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Center };
            var panel = new StackPanel { Width = TileWidthDip - 12, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(host);
            panel.Children.Add(new TextBlock
            {
                Text = pin.Name, FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center,
            });
            var tile = new GridViewItem
            {
                Content = panel, Tag = entry, Width = TileWidthDip, Height = TileHeightDip, Padding = new Thickness(4),
                // A group opens on click; the mode menu (docs/04) is reachable by right click, long press or the menu key.
                ContextFlyout = null,
            };
            tile.RightTapped += (_, e) =>
            {
                e.Handled = true;
                var rect = UiHelpers.ScreenRect(tile, this);
                Hide();
                _actions?.Context(pin, rect);
            };
            AutomationHelper.Name(tile, pin.IsGroup ? pin.Name + ", " + Loc.Get("popup.group") : pin.Name);
            Tiles.Items.Add(tile);
            UiHelpers.BindPinIcon(host, _ui.Icons, pin, 36, scale);
        }
    }

    private Button MakeCloseButton(PopupEntry entry, Func<Task<bool>> onClose)
    {
        var button = new Button
        {
            Width = 22, Height = 22, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = UiHelpers.Glyph("\uE711", 10),
        };
        var label = Loc.Get("popup.closeWindow");
        ToolTipService.SetToolTip(button, label);
        AutomationHelper.Name(button, label);
        button.Click += async (_, _) =>
        {
            CancelPreview();
            _hoverTimer.Stop();
            if (!await onClose()) return;
            // Keep the selection open so additional windows can be closed without re-hovering; close only after the last one.
            var remaining = _entries.Where(e => !ReferenceEquals(e, entry)).ToList();
            RefreshWindowEntries(remaining);
        };
        return button;
    }

    private void FillWindowTiles(IReadOnlyList<PopupEntry> entries)
    {
        Tiles.Items.Clear();
        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        foreach (var entry in entries)
        {
            var host = new Grid { Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Center };
            var panel = new StackPanel { Width = TileWidthDip - 12, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(host);
            panel.Children.Add(new TextBlock
            {
                Text = entry.Text, FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center,
            });
            var content = new Grid { Width = TileWidthDip - 8, Height = TileHeightDip - 8 };
            content.Children.Add(panel);
            if (entry.Close is { } onClose)
            {
                var close = MakeCloseButton(entry, onClose);
                close.HorizontalAlignment = HorizontalAlignment.Right;
                close.VerticalAlignment = VerticalAlignment.Top;
                content.Children.Add(close);
            }

            var tile = new GridViewItem
            {
                Content = content, Tag = entry, Width = TileWidthDip, Height = TileHeightDip, Padding = new Thickness(4),
                ContextFlyout = null,
            };
            if (entry.Context is { } onContext)
            {
                tile.RightTapped += (_, e) =>
                {
                    e.Handled = true;
                    var rect = UiHelpers.ScreenRect(tile, this);
                    Hide();
                    onContext(rect);
                };
            }

            AutomationHelper.Name(tile, entry.Text);
            HookPreview(tile, entry.WindowHandle);
            Tiles.Items.Add(tile);
            UiHelpers.BindIcon(host, _ui.Icons, entry.ImagePath, entry.WindowHandle, "\uE737", 36, scale);
        }
    }

    private void FillThumbnailTiles(IReadOnlyList<PopupEntry> entries)
    {
        Tiles.Items.Clear();
        _thumbSlots.Clear();
        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        foreach (var entry in entries)
        {
            var iconHost = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            var header = new Grid { Width = ThumbPreviewWidthDip, ColumnSpacing = 6 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(iconHost, 0);
            header.Children.Add(iconHost);
            var title = new TextBlock
            {
                Text = entry.Text, FontSize = 12, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = entry.IsChecked ? 1.0 : 0.65,
            };
            Grid.SetColumn(title, 1);
            header.Children.Add(title);
            if (entry.Close is { } onClose)
            {
                var close = MakeCloseButton(entry, onClose);
                close.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(close, 2);
                header.Children.Add(close);
            }

            var fallbackHost = new Grid { Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var preview = new Border
            {
                Width = ThumbPreviewWidthDip, Height = ThumbPreviewHeightDip, CornerRadius = new CornerRadius(6),
                Background = UiHelpers.ThemeBrush("SubtleFillColorSecondaryBrush"),
                BorderBrush = UiHelpers.ThemeBrush("ControlStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                Child = fallbackHost,
            };

            var panel = new StackPanel { Width = ThumbPreviewWidthDip, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(header);
            panel.Children.Add(preview);

            var tile = new GridViewItem
            {
                Content = panel, Tag = entry, Width = ThumbTileWidthDip, Height = ThumbTileHeightDip, Padding = new Thickness(4),
                ContextFlyout = null,
            };
            AutomationHelper.Name(tile, entry.Text);
            HookPreview(tile, entry.WindowHandle);
            Tiles.Items.Add(tile);
            UiHelpers.BindIcon(iconHost, _ui.Icons, entry.ImagePath, entry.WindowHandle, "\uE737", 16, scale);
            UiHelpers.BindIcon(fallbackHost, _ui.Icons, entry.ImagePath, entry.WindowHandle, "\uE737", 36, scale);
            if (entry.WindowHandle != 0) _thumbSlots.Add((preview, entry.WindowHandle));
        }
    }

    private void BindThumbnails()
    {
        if (!_isOpen || _thumbSlots.Count == 0 || Root.XamlRoot is null) return;
        var destHwnd = UiHelpers.HandleOf(this);
        var scale = Root.XamlRoot.RasterizationScale;
        foreach (var (slot, sourceHwnd) in _thumbSlots)
        {
            if (slot.ActualWidth <= 0 || slot.ActualHeight <= 0) continue;
            var origin = slot.TransformToVisual(Root).TransformPoint(new global::Windows.Foundation.Point(0, 0));
            // Inset by 2 DIP so the border stroke stays visible around the DWM thumbnail.
            var inset = (int)Math.Ceiling(2 * scale);
            var rect = new RectPx(
                (int)Math.Round(origin.X * scale) + inset,
                (int)Math.Round(origin.Y * scale) + inset,
                (int)Math.Round((origin.X + slot.ActualWidth) * scale) - inset,
                (int)Math.Round((origin.Y + slot.ActualHeight) * scale) - inset);
            var handle = WindowShaping.RegisterThumbnail(destHwnd, sourceHwnd);
            if (handle == 0) continue;
            if (WindowShaping.UpdateThumbnail(handle, rect)) _thumbnails.Add(handle);
            else WindowShaping.UnregisterThumbnail(handle);
        }
    }

    private void ClearThumbnails()
    {
        foreach (var handle in _thumbnails) WindowShaping.UnregisterThumbnail(handle);
        _thumbnails.Clear();
        _thumbSlots.Clear();
    }

    /// <summary>Columns grow so the rows stay inside the space above the dock. Every window keeps a cell.</summary>
    private static (int Width, int Height) RunningSize(int count, double maxHeightDip)
    {
        const int header = 40;
        var cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(count)));
        var rows = (int)Math.Ceiling(count / (double)cols);
        var maxBody = Math.Max(TileHeightDip + CellGapDip, maxHeightDip - header);
        while (cols < count && rows * (TileHeightDip + CellGapDip) > maxBody)
        {
            cols++;
            rows = (int)Math.Ceiling(count / (double)cols);
        }

        return ((cols * (TileWidthDip + CellGapDip)) + 48, header + (rows * (TileHeightDip + CellGapDip)) + 16);
    }

    private void Present(int widthDip, int heightDip, bool activate)
    {
        var center = _anchor.Left + (_anchor.Width / 2);
        var monitor = WindowShaping.MonitorAt(center, _anchor.Top + (_anchor.Height / 2));
        if (monitor is null) return;
        var scale = monitor.Dpi / 96.0;
        int Px(double dip) => (int)Math.Ceiling(dip * scale);

        var side = PopupGeometry.SideOf(_ui.Coordinator.State.Config.Dock.Placement);
        var room = PopupGeometry.Available(side, _anchor, monitor.WorkArea, Px(GapDip));
        var width = Px(widthDip);
        var height = Px(heightDip);
        if (side == PopupSide.Above) height = Math.Min(height, Math.Max(room, Px(200)));
        else width = Math.Min(width, Math.Max(room, Px(160)));
        var bounds = PopupGeometry.Compute(_anchor, width, height, monitor.WorkArea, Px(GapDip), side);

        var hwnd = UiHelpers.HandleOf(this);
        AppWindow.MoveAndResize(new RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
        WindowShaping.SetRoundedRegion(hwnd, bounds.Width, bounds.Height, Px(CornerDip));
        var opened = !_isOpen;
        _isOpen = true;
        _passive = !activate;
        if (opened) OpenStateChanged?.Invoke(this, EventArgs.Empty);
        AppWindow.Show(activate);
        WindowShaping.PlaceTopmost(hwnd, bounds, activate);
        if (activate) Activate();
    }

    private void FocusFirst(Control list)
    {
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (list is ListViewBase { Items.Count: > 0 } lv)
            {
                var first = lv.Items.OfType<Control>().FirstOrDefault(c => c.IsEnabled && c.IsTabStop);
                first?.Focus(FocusState.Keyboard);
            }
        });
    }
}
