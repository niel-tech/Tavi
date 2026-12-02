using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tavi.App.Infrastructure;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Tavi.Core;
using Tavi.Core.Geometry;
using Tavi.Core.Model;
using Tavi.Core.Tree;
using Tavi.Core.Validation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Tavi.App;

/// <summary>
/// The floating dock surface (docs/04). It renders <see cref="DockProjector"/> output and forwards intent to the
/// coordinator; it owns no configuration and decides nothing about desktops. Placement belongs to <see cref="IDockHost"/>.
/// The window never takes focus (see <see cref="UiHelpers.MakeSurface"/>), so keyboard access goes through the popup menu
/// opened by <see cref="ShowKeyboardMenu"/>.
/// </summary>
internal sealed partial class DockWindow : Window
{
    private readonly UiContext _ui;
    private readonly DispatcherQueueTimer _refresh;
    private readonly DockPillWindow _hoverBanner = new();
    private readonly DockPillWindow _workspaceBadge = new(movable: true);
    // Session-only: the side the user gave the badge by double clicking it. Never written to the settings or an export.
    private bool _badgeMirrored;
    private readonly DockClockWindow _clock = new();
    private readonly DispatcherQueueTimer _clockTimer;
    private readonly DockArrowWindow _moveLeft;
    private readonly DockArrowWindow _moveRight;
    private readonly DockArrowWindow _moveBottom;
    private readonly DispatcherQueueTimer _hideArrows;
    private string? _hoveredTip;
    private DockModel _model = new([], new DockContent(1, 0));
    private string _signature = "";
    private string? _lastNotice;
    private Guid? _lastDesktop;
    private bool _lastStartupRunning;

    // Immediate press-and-drag reorder state (strictly within the item's separator-bounded section).
    private const double DragStartThresholdDip = 6.0;
    private Button? _holdButton;
    private DockItem? _holdItem;
    private Pointer? _holdPointer;
    private double _holdStart;
    private bool _dragging;
    private bool _suppressNextClick;
    private List<Button> _dragButtons = [];
    private int _dragSourceIndex;
    private int _dragTargetIndex;
    private double _dragStepDip;
    private double _dragMinDelta;
    private double _dragMaxDelta;

    public DockWindow(UiContext ui)
    {
        _ui = ui;
        InitializeComponent();
        UiHelpers.MakeSurface(this, noActivate: true, nativeRoundCorners: true);

        // State, window and host changes arrive on arbitrary threads and in bursts; one short debounce keeps rendering cheap.
        _refresh = _ui.Dispatcher.CreateTimer();
        _refresh.Interval = TimeSpan.FromMilliseconds(60);
        _refresh.IsRepeating = false;
        _refresh.Tick += (_, _) => Render();

        // Attached to Root rather than individual Buttons or Strip: ButtonBase releases pointer capture during PointerReleased,
        // and Root fills the dock with a hit-testable background so Root.CapturePointer succeeds once the Button releases it.
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnReorderPointerPressed), true);
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnReorderPointerMoved), true);
        Root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnReorderPointerReleased), true);
        Root.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnReorderPointerCaptureLost), true);
        _hideArrows = _ui.Dispatcher.CreateTimer();
        _hideArrows.Interval = TimeSpan.FromMilliseconds(250);
        _hideArrows.IsRepeating = false;
        _hideArrows.Tick += (_, _) => { if (!PointerOnArrow()) HideEdgeArrows(); };

        _moveLeft = new DockArrowWindow("\uE76B", Loc.Get("dock.moveLeft"), () => _ = MoveDockAsync(DockPlacement.LeftCenter));
        _moveRight = new DockArrowWindow("\uE76C", Loc.Get("dock.moveRight"), () => _ = MoveDockAsync(DockPlacement.RightCenter));
        _moveBottom = new DockArrowWindow("\uE70D", Loc.Get("dock.moveBottom"), () => _ = MoveDockAsync(DockPlacement.BottomCenter));
        foreach (var arrow in new[] { _moveLeft, _moveRight, _moveBottom })
        {
            arrow.PointerEnteredArrow += () => _hideArrows.Stop();
            arrow.PointerLeftArrow += () => _hideArrows.Start();
        }

        Root.PointerMoved += (_, e) => UpdateEdgeArrows(e.GetCurrentPoint(Root).Position);
        Root.PointerExited += (_, _) => _hideArrows.Start();

        _workspaceBadge.FlipRequested += () =>
        {
            _badgeMirrored = !_badgeMirrored;
            UpdateWorkspaceBadge(_ui.Coordinator.State, _ui.Services.Dock.Status, force: true);
        };

        _clockTimer = _ui.Dispatcher.CreateTimer();
        _clockTimer.Interval = TimeSpan.FromSeconds(1);
        _clockTimer.IsRepeating = true;
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        _ui.Popup.OpenStateChanged += (_, _) => UpdateClock();

        _ui.Coordinator.StateChanged += (_, _) => Schedule();
        _ui.Windows.Changed += (_, _) => Schedule();
        _ui.Services.Dock.StatusChanged += (_, _) => Schedule();
        Loc.LanguageChanged += (_, _) => { _signature = ""; Schedule(); };
        Root.Loaded += (_, _) => Schedule();
        Closed += (_, _) =>
        {
            _hoverBanner.Close();
            _workspaceBadge.Close();
            _moveLeft.Close();
            _moveRight.Close();
            _moveBottom.Close();
            _clock.Close();
            _ui.Services.Dock.Detach();
        };

        Render();
        _ui.Services.Dock.Attach(UiHelpers.HandleOf(this));
        AppWindow.Show(false);
    }

    public void Schedule() => _ui.Dispatcher.TryEnqueue(() =>
    {
        if (!_refresh.IsRunning) _refresh.Start();
    });

    public RectPx ScreenBounds => Tavi.Windows.WindowShaping.GetWindowRect(UiHelpers.HandleOf(this));

    // ---- rendering ----------------------------------------------------------------------------------------------------

    /// <summary>Windows logo as four squares; drawn as a path so no icon font has to be assumed.</summary>
    private const string WindowsLogoPath = "M0,0H11V11H0Z M13,0H24V11H13Z M0,13H11V24H0Z M13,13H24V24H13Z";

    private void Render()
    {
        var state = _ui.Coordinator.State;
        var settings = state.Config.Dock;
        var status = _ui.Services.Dock.Status;
        var mode = status.Bounds.Width > 0 ? status.EffectiveMode : settings.Mode;

        // A different desktop means the popups' anchors and contents are stale; close rather than show another desktop's items.
        if (_lastDesktop != state.CurrentDesktopId)
        {
            if (_lastDesktop is not null) _ui.Popup.Hide();
            _lastDesktop = state.CurrentDesktopId;
        }

        Root.RequestedTheme = UiHelpers.ThemeOf(settings.Theme);
        var model = DockProjector.Project(state, _ui.Windows.Windows, mode, Loc.Get("dock.global"), Loc.Get("dock.settings"), Loc.Get("dock.taskbar"));
        _model = model;
        _ui.Services.Dock.Update(settings, model.Content);

        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        ApplyOrientation(settings.Placement);
        var signature = string.Join('|', model.Items.Select(i => $"{i.Kind}:{i.Section}:{i.Key}:{i.Label}:{i.IsRunning}:{i.Windows?.Count}:{string.Join(',', i.Windows ?? [])}:{i.Pin?.ReviewState}:{i.Pin?.Target}:{i.Pin?.IconPath}:{i.Pin?.Icon?.Kind}:{i.Pin?.Icon?.Key}:{i.Pin?.Icon?.Index}:{i.Pin?.Icon?.PathColor}:{i.Pin?.Icon?.BackgroundColor}:{i.Icon?.Kind}:{i.Icon?.Key}:{i.Icon?.Index}:{i.Icon?.PathColor}:{i.Icon?.BackgroundColor}"))
                        + $"#{settings.IconSizeDip}#{settings.Placement}#{state.Startup?.IsRunning}#{scale:F2}";
        if (signature != _signature && !_dragging)
        {
            CancelHoldDrag();
            HideHoverBanner();
            _signature = signature;
            Strip.Children.Clear();
            foreach (var item in model.Items) Strip.Children.Add(item.Kind == DockItemKind.Separator ? MakeSeparator(settings) : MakeCell(item, state));
        }
        else if (!_dragging && Strip.Children.Count == model.Items.Count)
        {
            // Keep Tag references fresh even when the dock's visual signature is unchanged (e.g. a group's children changed).
            for (var i = 0; i < model.Items.Count; i++)
            {
                if (Strip.Children[i] is Button cell) cell.Tag = model.Items[i];
            }
        }

        UpdateWorkspaceBadge(state, status);
        if (!status.Visible) HideHoverBanner();
        UpdateClock();
        Announce(state);
    }

    private void UpdateWorkspaceBadge(AppState state, DockStatus status, bool force = false)
    {
        if (!status.Visible || status.Bounds.Width <= 0)
        {
            _workspaceBadge.Hide();
            return;
        }

        var center = status.Bounds.Left + (status.Bounds.Width / 2);
        var monitor = Tavi.Windows.WindowShaping.MonitorAt(center, status.Bounds.Top + (status.Bounds.Height / 2));
        if (monitor is null)
        {
            _workspaceBadge.Hide();
            return;
        }

        var scale = monitor.Dpi / 96.0;
        var name = state.ActiveWorkspace?.Name ?? Loc.Get("dock.global");
        var widthPx = _workspaceBadge.MeasureWidthPx(name, scale);
        var heightPx = (int)Math.Ceiling(DockGeometry.PillHeightDip * scale);
        var placement = _ui.Coordinator.State.Config.Dock.Placement;
        var bounds = DockGeometry.WorkspaceBadgeBounds(status.Bounds, monitor.WorkArea, widthPx, heightPx, scale, placement, _badgeMirrored);
        // A chosen side without room (a wide dock leaves none beside it) must not make the badge vanish, because a hidden
        // badge can not be double clicked back; it stays on the original side until the other one has room.
        if (bounds is null && _badgeMirrored)
            bounds = DockGeometry.WorkspaceBadgeBounds(status.Bounds, monitor.WorkArea, widthPx, heightPx, scale, placement);
        if (bounds is null)
        {
            _workspaceBadge.Hide();
            return;
        }

        _workspaceBadge.ShowAt(name, bounds.Value, UiHelpers.ThemeOf(state.Config.Dock.Theme), force);
    }

    private void ShowHoverBanner(string tip)
    {
        if (_dragging || _ui.Popup.IsOpen || string.IsNullOrWhiteSpace(tip)) return;
        var status = _ui.Services.Dock.Status;
        if (!status.Visible || status.Bounds.Width <= 0) return;

        var center = status.Bounds.Left + (status.Bounds.Width / 2);
        var monitor = Tavi.Windows.WindowShaping.MonitorAt(center, status.Bounds.Top + (status.Bounds.Height / 2));
        if (monitor is null) return;

        var scale = monitor.Dpi / 96.0;
        var widthPx = _hoverBanner.MeasureWidthPx(tip, scale);
        var heightPx = (int)Math.Ceiling(DockGeometry.PillHeightDip * scale);
        var bounds = DockGeometry.HoverBannerBounds(status.Bounds, monitor.Monitor, widthPx, heightPx, scale, _ui.Coordinator.State.Config.Dock.Placement);
        _hoveredTip = tip;
        _hoverBanner.ShowAt(tip, bounds, UiHelpers.ThemeOf(_ui.Coordinator.State.Config.Dock.Theme));
        UpdateClock();
    }

    private void HideHoverBanner(string? matchingTip = null)
    {
        if (matchingTip is not null && !string.Equals(_hoveredTip, matchingTip, StringComparison.Ordinal)) return;
        _hoveredTip = null;
        _hoverBanner.Hide();
        UpdateClock();
    }

    /// <summary>
    /// The taskbar clock, shown only while the dock is at the bottom in the taskbar-hidden mode and the bar itself is hidden.
    /// Any popup, notice or hover title occupies the space above the dock, so the clock yields for as long as one is open.
    /// </summary>
    private void UpdateClock()
    {
        var settings = _ui.Coordinator.State.Config.Dock;
        var status = _ui.Services.Dock.Status;
        var show = status.Visible
            && status.Bounds.Width > 0
            && settings.Placement == DockPlacement.BottomCenter
            && settings.Mode == DockMode.TaskbarHidden
            && status.EffectiveMode == DockMode.TaskbarHidden
            && status.Taskbar is { Visible: false }
            && !_ui.Popup.IsOpen
            && _hoveredTip is null;
        if (!show)
        {
            _clock.Hide();
            return;
        }

        var center = status.Bounds.Left + (status.Bounds.Width / 2);
        var monitor = Tavi.Windows.WindowShaping.MonitorAt(center, status.Bounds.Top + (status.Bounds.Height / 2));
        if (monitor is null)
        {
            _clock.Hide();
            return;
        }

        var now = DateTime.Now;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var text = now.ToString("t", culture) + "  " + now.ToString("d", culture);
        var scale = monitor.Dpi / 96.0;
        var width = _clock.MeasureWidthPx(text, scale);
        var height = (int)Math.Ceiling(DockGeometry.ClockHeightDip * scale);
        _clock.ShowAt(text, DockGeometry.ClockBounds(status.Bounds, monitor.Monitor, width, height, scale), UiHelpers.ThemeOf(settings.Theme));
    }

    /// <summary>The window's own system menu, not a Tavi menu. The clock stays hidden while the menu is up.</summary>
    private void ShowSystemMenuFor(TrackedWindow window)
    {
        _clock.Hide();
        var result = _ui.Windows.ShowSystemMenu(window.Hwnd, UiHelpers.HandleOf(this));
        UpdateClock();
        if (result.Success) return;
        var text = result.Error?.Code switch
        {
            "systemMenuDenied" => Loc.Get("window.systemMenuDenied"),
            "noSystemMenu" => Loc.Get("window.noSystemMenu"),
            _ => result.Error?.Message ?? Loc.Get("error.generic"),
        };
        ShowNotice(text);
    }

    /// <summary>Shows state changes the user did not cause themselves (a desktop vanished, startup finished) as a short, non-focus-stealing notice.</summary>
    private void Announce(AppState state)
    {
        if (state.Notice != _lastNotice)
        {
            _lastNotice = state.Notice;
            if (state.Notice is { Length: > 0 } notice && Strip.Children.Count > 0)
                ShowNotice(notice);
        }

        var running = state.Startup?.IsRunning == true;
        if (_lastStartupRunning && !running && state.Startup is { } startup && Strip.Children.Count > 0)
        {
            var problems = startup.Results.Count(r => !r.Skipped && r.Result.Outcome is not (LaunchOutcome.Started or LaunchOutcome.Activated));
            if (problems > 0)
                ShowNotice(Loc.Format("startup.finishedWithProblems", startup.Results.Count - problems, startup.Results.Count, problems), () => _ui.ShowSettings(SettingsSection.Workspaces, null, null));
        }

        _lastStartupRunning = running;
    }

    /// <summary>Notices have no opening icon; like every popup they are centered above the whole dock (<see cref="PopupWindow"/>).</summary>
    private void ShowNotice(string text, Action? onClick = null) => _ui.Popup.ShowMessage(ScreenBounds, text, onClick);

    private void ApplyOrientation(DockPlacement placement)
    {
        var vertical = DockGeometry.IsVertical(placement);
        Strip.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        Strip.Padding = vertical ? new Thickness(4, 8, 4, 8) : new Thickness(8, 4, 8, 4);
        Scroller.HorizontalScrollMode = vertical ? ScrollMode.Disabled : ScrollMode.Auto;
        Scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Scroller.VerticalScrollMode = vertical ? ScrollMode.Auto : ScrollMode.Disabled;
        Scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
    }

    private static UIElement MakeSeparator(DockSettings settings)
    {
        var vertical = DockGeometry.IsVertical(settings.Placement);
        return new Rectangle
        {
            Width = vertical ? settings.IconSizeDip * 0.8 : DockGeometry.SeparatorWidthDip,
            Height = vertical ? DockGeometry.SeparatorWidthDip : settings.IconSizeDip * 0.8,
            Fill = UiHelpers.ThemeBrush("DividerStrokeColorDefaultBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private Button MakeCell(DockItem item, AppState state)
    {
        var settings = state.Config.Dock;
        var cell = DockGeometry.CellDip(settings);
        var button = new Button
        {
            Width = cell, Height = cell + DockGeometry.RunningClearanceDip, Padding = new Thickness(0), CornerRadius = new CornerRadius(10),
            Background = UiHelpers.ThemeBrush("SubtleFillColorTransparentBrush"), BorderThickness = new Thickness(0), Tag = item,
        };
        // Subtle hover and press feedback without the default button chrome.
        button.Resources["ButtonBackground"] = UiHelpers.ThemeBrush("SubtleFillColorTransparentBrush");
        button.Resources["ButtonBackgroundPointerOver"] = UiHelpers.ThemeBrush("SubtleFillColorSecondaryBrush");
        button.Resources["ButtonBackgroundPressed"] = UiHelpers.ThemeBrush("SubtleFillColorTertiaryBrush");
        button.Resources["ButtonBorderBrush"] = UiHelpers.ThemeBrush("SubtleFillColorTransparentBrush");
        button.Resources["ButtonBorderBrushPointerOver"] = UiHelpers.ThemeBrush("SubtleFillColorTransparentBrush");
        button.Resources["ButtonBorderBrushPressed"] = UiHelpers.ThemeBrush("SubtleFillColorTransparentBrush");

        var grid = new Grid();
        // Upward shift inside the taller cell gives ~9 DIP clearance above the 4x4 dot without growing the dock.
        var host = new Grid { Width = settings.IconSizeDip, Height = settings.IconSizeDip, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
        grid.Children.Add(host);
        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;

        switch (item.Kind)
        {
            case DockItemKind.TaskbarToggle:
                host.Children.Add(UiHelpers.RenderSvg(WindowsLogoPath, (int)Math.Round(settings.IconSizeDip * 0.72), null, null));
                break;
            case DockItemKind.Settings:
                host.Children.Add(UiHelpers.Glyph("\uE713", settings.IconSizeDip * 0.6));
                break;
            case DockItemKind.WorkspaceShortcut:
                UiHelpers.BindWorkspaceIcon(host, _ui.Icons, item.Icon, item.WorkspaceId == DockProjector.GlobalShortcutId ? "\uE774" : "\uE7F4", settings.IconSizeDip, scale);
                if (state.Startup?.IsRunning == true && item.IsRunning)
                    grid.Children.Add(new ProgressRing { IsActive = true, Width = settings.IconSizeDip, Height = settings.IconSizeDip, IsIndeterminate = true });
                break;
            case DockItemKind.Running:
                host.Children.Add(OpenWindowsBadge(item.Windows?.Count ?? 0, settings.IconSizeDip));
                break;
            case DockItemKind.Pin:
                // Custom icon wins when set; folders always keep their shell folder icon rather than explorer.exe's window icon.
                var pin = item.Pin!;
                var hwnd = pin.Kind != ItemKind.Folder && item.Windows is { Count: > 0 } handles ? handles[0] : 0;
                UiHelpers.BindPinIcon(host, _ui.Icons, pin, settings.IconSizeDip, scale, hwnd);
                break;
            default:
                UiHelpers.BindPinIcon(host, _ui.Icons, item.Pin!, settings.IconSizeDip, scale);
                break;
        }

        if (item.IsRunning)
        {
            grid.Children.Add(new Ellipse
            {
                Width = 4, Height = 4, Fill = UiHelpers.ThemeBrush("AccentFillColorDefaultBrush"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1),
                IsHitTestVisible = false,
            });
        }

        var tip = item.Kind == DockItemKind.Running ? Loc.Format("dock.openWindows", item.Windows?.Count ?? 0) : item.Label;
        if (item.Pin is { ReviewState: ReviewState.NeedsReview })
        {
            tip += " \u2014 " + Loc.Get("dock.needsReview");
            var warn = UiHelpers.Glyph("\uE7BA", 12);
            warn.HorizontalAlignment = HorizontalAlignment.Right;
            warn.VerticalAlignment = VerticalAlignment.Top;
            warn.Margin = new Thickness(0, 3, 3, 0);
            warn.Foreground = UiHelpers.ThemeBrush("SystemFillColorCautionBrush");
            warn.IsHitTestVisible = false;
            grid.Children.Add(warn);
        }

        button.Content = grid;
        AutomationHelper.Name(button, tip);
        button.Click += OnCellClick;
        button.ContextRequested += OnCellContext;
        if (item.Kind == DockItemKind.Running)
        {
            button.PointerEntered += (sender, _) =>
            {
                HideHoverBanner();
                _ui.Popup.CancelHoverClose();
                ShowRunningPopup((DockItem)((Button)sender).Tag, UiHelpers.ScreenRect((FrameworkElement)sender, this), sticky: false);
            };
            button.PointerExited += (_, _) => _ui.Popup.ArmHoverClose();
        }
        else if (item.Kind == DockItemKind.Pin && item.Windows is { Count: > 0 })
        {
            // Any open window of a pinned app shows a live DWM thumbnail preview on hover to toggle or close each instance.
            button.PointerEntered += (sender, _) =>
            {
                HideHoverBanner();
                if (_dragging || (_ui.Popup.IsOpen && !_ui.Popup.IsPassive)) return;
                _ui.Popup.CancelHoverClose();
                ShowWindowSwitcherPopup((DockItem)((Button)sender).Tag, UiHelpers.ScreenRect((FrameworkElement)sender, this), sticky: false);
            };
            button.PointerExited += (_, _) => _ui.Popup.ArmHoverClose();
        }
        else if (item.Kind == DockItemKind.Group)
        {
            button.PointerEntered += (sender, _) =>
            {
                HideHoverBanner();
                // A group the user opened by click, or a menu, stays; only a hover popup (or nothing) gives way to this hover.
                if (_dragging || (_ui.Popup.IsOpen && !_ui.Popup.IsPassive)) return;
                _ui.Popup.CancelHoverClose();
                ShowGroupPopup(((DockItem)((Button)sender).Tag).Pin!, UiHelpers.ScreenRect((FrameworkElement)sender, this), sticky: false);
            };
            button.PointerExited += (_, _) => _ui.Popup.ArmHoverClose();
        }
        else
        {
            button.PointerEntered += (_, _) => ShowHoverBanner(tip);
            button.PointerExited += (_, _) => HideHoverBanner(tip);
        }

        if (item.Kind == DockItemKind.Group)
        {
            var group = item.Pin!;
            // External drops (files, links) on a group add directly into it.
            button.AllowDrop = true;
            button.DragOver += (_, e) => AcceptDrop(e);
            button.Drop += async (_, e) => { e.Handled = true; await HandleDropAsync(e, group.Id); };
        }

        return button;
    }

    private Button? FindReorderButton(object? source)
    {
        for (var current = source as DependencyObject; current is not null && !ReferenceEquals(current, Strip); current = VisualTreeHelper.GetParent(current))
        {
            if (current is Button button && ReferenceEquals(VisualTreeHelper.GetParent(button), Strip)) return button;
        }

        return null;
    }

    private void OnReorderPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_ui.Coordinator.State.CanSave) return;
        if (FindReorderButton(e.OriginalSource) is not { Tag: DockItem { Section: not DockSection.None } item } button) return;
        var point = e.GetCurrentPoint(Strip);
        if (!point.Properties.IsLeftButtonPressed) return;
        CancelHoldDrag();
        _holdButton = button;
        _holdItem = item;
        _holdPointer = e.Pointer;
        _holdStart = AlongStrip(point.Position);
    }

    private void BeginSectionDrag()
    {
        if (_holdButton is null || _holdItem is null || _holdPointer is null) return;
        var section = _holdItem.Section;
        var siblings = Strip.Children.OfType<Button>().Where(b => b.Tag is DockItem d && d.Section == section).ToList();
        var sourceIndex = siblings.IndexOf(_holdButton);
        if (sourceIndex < 0 || siblings.Count < 2)
        {
            CancelHoldDrag();
            return;
        }

        // Set _dragging before transferring capture so the Button's bubbled PointerCaptureLost does not cancel the drag.
        // ButtonBase already holds capture from PointerPressed; release it explicitly so Root.CapturePointer can take over.
        _dragging = true;
        _holdButton.ReleasePointerCapture(_holdPointer);
        Root.CapturePointer(_holdPointer);

        _suppressNextClick = true;
        HideHoverBanner();
        _ui.Popup.Hide();
        _dragButtons = siblings;
        _dragSourceIndex = sourceIndex;
        _dragTargetIndex = sourceIndex;
        _dragStepDip = DockGeometry.CellDip(_ui.Coordinator.State.Config.Dock) + DockGeometry.ItemGapDip;
        _dragMinDelta = -sourceIndex * _dragStepDip;
        _dragMaxDelta = (siblings.Count - 1 - sourceIndex) * _dragStepDip;

        _holdButton.Opacity = 0.85;
        _holdButton.BorderThickness = new Thickness(2);
        _holdButton.BorderBrush = UiHelpers.ThemeBrush("AccentFillColorDefaultBrush");
        Canvas.SetZIndex(_holdButton, 10);
    }

    private void OnReorderPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_holdButton is null) return;
        var point = e.GetCurrentPoint(Strip);
        var delta = AlongStrip(point.Position) - _holdStart;
        if (!_dragging)
        {
            if (!point.Properties.IsLeftButtonPressed)
            {
                CancelHoldDrag();
                return;
            }

            if (Math.Abs(delta) < DragStartThresholdDip) return;
            BeginSectionDrag();
            if (!_dragging || _holdButton is null) return;
        }
        else if (!point.Properties.IsLeftButtonPressed)
        {
            _ = FinishSectionDragAsync();
            return;
        }

        var clamped = Math.Clamp(delta, _dragMinDelta, _dragMaxDelta);
        _holdButton.RenderTransform = Shift(clamped);

        var shift = (int)Math.Round(clamped / _dragStepDip);
        var target = Math.Clamp(_dragSourceIndex + shift, 0, _dragButtons.Count - 1);
        if (target == _dragTargetIndex) return;
        _dragTargetIndex = target;

        for (var i = 0; i < _dragButtons.Count; i++)
        {
            if (i == _dragSourceIndex) continue;
            var offset = 0.0;
            if (_dragSourceIndex < _dragTargetIndex && i > _dragSourceIndex && i <= _dragTargetIndex) offset = -_dragStepDip;
            else if (_dragSourceIndex > _dragTargetIndex && i >= _dragTargetIndex && i < _dragSourceIndex) offset = _dragStepDip;
            _dragButtons[i].RenderTransform = offset == 0 ? null : Shift(offset);
        }
    }

    private async void OnReorderPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            CancelHoldDrag();
            return;
        }

        await FinishSectionDragAsync();
    }

    private async Task FinishSectionDragAsync()
    {
        var item = _holdItem;
        var sourceIndex = _dragSourceIndex;
        var targetIndex = _dragTargetIndex;
        var targetItem = targetIndex >= 0 && targetIndex < _dragButtons.Count ? _dragButtons[targetIndex].Tag as DockItem : null;
        EndHoldDragVisuals();

        if (item is not null && targetItem is not null && sourceIndex != targetIndex)
            await CommitSectionReorderAsync(item, targetIndex, targetItem);
        else
            Render();
    }

    private void OnReorderPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging)
        {
            // Ignore the Button's PointerCaptureLost when Root takes over capture in BeginSectionDrag.
            if (!ReferenceEquals(e.OriginalSource, Root)) return;
            EndHoldDragVisuals();
            Render();
        }
        else if (_holdButton is not null && ReferenceEquals(e.OriginalSource, _holdButton))
        {
            CancelHoldDrag();
        }
    }

    private void CancelHoldDrag() => EndHoldDragVisuals();

    private void EndHoldDragVisuals()
    {
        var pointer = _holdPointer;
        var holdButton = _holdButton;
        var buttons = _dragButtons;
        _dragging = false;
        _holdButton = null;
        _holdItem = null;
        _holdPointer = null;
        _dragButtons = [];

        foreach (var b in buttons)
        {
            b.RenderTransform = null;
            b.Opacity = 1.0;
            b.BorderThickness = new Thickness(0);
            b.BorderBrush = null;
            Canvas.SetZIndex(b, 0);
        }

        if (holdButton is not null)
        {
            holdButton.RenderTransform = null;
            holdButton.Opacity = 1.0;
            holdButton.BorderThickness = new Thickness(0);
            holdButton.BorderBrush = null;
            Canvas.SetZIndex(holdButton, 0);
        }

        if (pointer is not null) Root.ReleasePointerCapture(pointer);
    }

    private async Task CommitSectionReorderAsync(DockItem source, int targetSectionIndex, DockItem target)
    {
        var result = await _ui.Coordinator.UpdateConfigAsync(config =>
        {
            if (source.Section == DockSection.WorkspaceShortcuts && source.WorkspaceId is { } sourceWsId && target.WorkspaceId is { } targetWsId)
            {
                var ids = config.Dock.WorkspaceShortcuts.Contains(DockProjector.GlobalShortcutId)
                    ? config.Dock.WorkspaceShortcuts.ToList()
                    : [DockProjector.GlobalShortcutId, .. config.Dock.WorkspaceShortcuts];
                var from = ids.IndexOf(sourceWsId);
                var to = ids.IndexOf(targetWsId);
                if (from < 0 || to < 0 || from == to) return Result<TaviConfig>.Ok(config);
                ids.RemoveAt(from);
                ids.Insert(to, sourceWsId);
                return Result<TaviConfig>.Ok(config with { Dock = config.Dock with { WorkspaceShortcuts = ids } });
            }

            if (source.Pin is not { } sourcePin) return Result<TaviConfig>.Ok(config);
            return ConfigTree.Reorder(config, sourcePin.Id, targetSectionIndex);
        }, CancellationToken.None);

        if (!result.Success) ShowNotice(result.Error?.Message ?? Loc.Get("error.generic"));
    }

    private async Task SwitchGlobalAsync(RectPx anchor)
    {
        var result = await _ui.Coordinator.SwitchToGlobalAsync(CancellationToken.None);
        if (result.Success) return;
        var text = result.Error?.Code == "noGlobalDesktop" ? Loc.Get("menu.noGlobalDesktop") : result.Error?.Message ?? Loc.Get("error.generic");
        ShowNotice(text);
    }

    private Task SwitchShortcutAsync(DockItem item, RectPx anchor) =>
        item.WorkspaceId == DockProjector.GlobalShortcutId ? SwitchGlobalAsync(anchor) : SwitchWorkspaceAsync(item.WorkspaceId!.Value, anchor);

    private async Task SwitchWorkspaceAsync(Guid workspaceId, RectPx anchor)
    {
        var result = await _ui.Coordinator.SwitchToWorkspaceAsync(workspaceId, CancellationToken.None);
        if (result.Success) return;
        var text = result.Error?.Code switch
        {
            "unbound" => Loc.Get("menu.unbound"),
            "staleDesktop" => Loc.Get("menu.orphaned"),
            "unsupported" => Loc.Get("menu.noDesktops"),
            _ => result.Error?.Message ?? Loc.Get("error.generic"),
        };
        ShowNotice(text);
    }

    // ---- interaction --------------------------------------------------------------------------------------------------

    private bool StripIsVertical => DockGeometry.IsVertical(_ui.Coordinator.State.Config.Dock.Placement);

    private double AlongStrip(global::Windows.Foundation.Point position) => StripIsVertical ? position.Y : position.X;

    private TranslateTransform Shift(double delta) => StripIsVertical ? new TranslateTransform { Y = delta } : new TranslateTransform { X = delta };

    /// <summary>
    /// The left and right edges offer to dock on that side. The arrow is a separate window just outside the capsule,
    /// so it does not cover an icon. A side dock's bottom edge offers the way back down. The arrow for the side the
    /// dock already occupies stays hidden.
    /// </summary>
    private void UpdateEdgeArrows(global::Windows.Foundation.Point position)
    {
        if (_dragging || !_ui.Coordinator.State.CanSave || Root.ActualWidth <= 0 || Root.ActualHeight <= 0)
        {
            HideEdgeArrows();
            return;
        }

        // On a vertical dock the side arrows answer only the middle of that edge; otherwise every icon along it would raise one.
        const double zone = 18;
        var placement = _ui.Coordinator.State.Config.Dock.Placement;
        var vertical = DockGeometry.IsVertical(placement);
        var inSideBand = !vertical || Math.Abs(position.Y - (Root.ActualHeight / 2)) <= 28;
        var showLeft = position.X <= zone && inSideBand && placement != DockPlacement.LeftCenter;
        var showRight = position.X >= Root.ActualWidth - zone && inSideBand && placement != DockPlacement.RightCenter;
        var inBottomBand = Math.Abs(position.X - (Root.ActualWidth / 2)) <= 28;
        var showBottom = vertical && position.Y >= Root.ActualHeight - zone && inBottomBand;
        if (!showLeft && !showRight && !showBottom)
        {
            HideEdgeArrows();
            return;
        }

        _hideArrows.Stop();
        var dock = ScreenBounds;
        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        var size = (int)Math.Ceiling(DockArrowWindow.SizeDip * scale);
        var gap = (int)Math.Ceiling(DockArrowWindow.GapDip * scale);
        var theme = UiHelpers.ThemeOf(_ui.Coordinator.State.Config.Dock.Theme);
        PlaceArrow(_moveLeft, showLeft, new RectPx(dock.Left - gap - size, dock.Top + ((dock.Height - size) / 2), dock.Left - gap, dock.Top + ((dock.Height - size) / 2) + size), theme);
        PlaceArrow(_moveRight, showRight, new RectPx(dock.Right + gap, dock.Top + ((dock.Height - size) / 2), dock.Right + gap + size, dock.Top + ((dock.Height - size) / 2) + size), theme);
        PlaceArrow(_moveBottom, showBottom, new RectPx(dock.Left + ((dock.Width - size) / 2), dock.Bottom + gap, dock.Left + ((dock.Width - size) / 2) + size, dock.Bottom + gap + size), theme);
    }

    private static void PlaceArrow(DockArrowWindow arrow, bool show, RectPx bounds, ElementTheme theme)
    {
        if (show) arrow.ShowAt(bounds, theme);
        else arrow.Hide();
    }

    private bool PointerOnArrow()
    {
        var keep = (int)Math.Ceiling((DockArrowWindow.GapDip + 8) * (Root.XamlRoot?.RasterizationScale ?? 1.0));
        return Near(_moveLeft, keep) || Near(_moveRight, keep) || Near(_moveBottom, keep);

        static bool Near(DockArrowWindow arrow, int pad) =>
            arrow.IsShown && Tavi.Windows.WindowShaping.ContainsCursor(new RectPx(arrow.Place.Left - pad, arrow.Place.Top - pad, arrow.Place.Right + pad, arrow.Place.Bottom + pad));
    }

    private void HideEdgeArrows()
    {
        _hideArrows.Stop();
        _moveLeft.Hide();
        _moveRight.Hide();
        _moveBottom.Hide();
    }

    private async Task MoveDockAsync(DockPlacement placement)
    {
        HideEdgeArrows();
        _ui.Popup.Hide();
        var result = await _ui.Coordinator.UpdateConfigAsync(
            c => Result<TaviConfig>.Ok(c with { Dock = c.Dock with { Placement = placement } }),
            CancellationToken.None);
        if (!result.Success) ShowNotice(result.Error?.Message ?? Loc.Get("error.generic"));
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(Root).Properties.MouseWheelDelta;
        if (DockGeometry.IsVertical(_ui.Coordinator.State.Config.Dock.Placement))
            Scroller.ChangeView(null, Scroller.VerticalOffset - delta, null, true);
        else
            Scroller.ChangeView(Scroller.HorizontalOffset - delta, null, null, true);
        e.Handled = true;
    }

    private async void OnCellClick(object sender, RoutedEventArgs e)
    {
        if (_suppressNextClick)
        {
            _suppressNextClick = false;
            return;
        }

        HideHoverBanner();
        var button = (Button)sender;
        var item = (DockItem)button.Tag;
        var anchor = UiHelpers.ScreenRect(button, this);
        switch (item.Kind)
        {
            case DockItemKind.TaskbarToggle:
                _ui.Services.Dock.ToggleTaskbar();
                break;
            case DockItemKind.WorkspaceShortcut:
                await SwitchShortcutAsync(item, anchor);
                break;
            case DockItemKind.Settings:
                _ui.ShowSettings(SettingsSection.Workspaces, null, null);
                break;
            case DockItemKind.Group:
                ShowGroupPopup(item.Pin!, anchor, sticky: true);
                break;
            case DockItemKind.Pin:
                if (item.Windows is { Count: > 1 })
                    ShowWindowSwitcherPopup(item, anchor, sticky: true);
                else if (item.Windows is { Count: 1 })
                    await ToggleWindowAsync(item.Windows[0]);
                else
                    await LaunchAsync(item.Pin!, null, anchor);
                break;
            case DockItemKind.Running:
                ShowRunningPopup(item, anchor, sticky: true);
                break;
        }
    }

    private void OnCellContext(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        HideHoverBanner();
        var button = (Button)sender;
        var item = (DockItem)button.Tag;
        var anchor = UiHelpers.ScreenRect(button, this);
        switch (item.Kind)
        {
            case DockItemKind.Pin or DockItemKind.Group:
                ShowPinMenu(item.Pin!, anchor);
                break;
            case DockItemKind.Running:
                ShowRunningPopup(item, anchor, sticky: true);
                break;
            case DockItemKind.WorkspaceShortcut:
                if (item.WorkspaceId == DockProjector.GlobalShortcutId) ShowWorkspaceMenu(anchor);
                else ShowShortcutMenu(item, anchor);
                break;
            default:
                _ui.ShowSettings(SettingsSection.Workspaces, null, null);
                break;
        }
    }

    /// <summary>A click reuses an open window of the program; only the explicit "new instance" menu entry passes <paramref name="newInstance"/>.</summary>
    private async Task LaunchAsync(Pin pin, LaunchMode? mode, RectPx anchor, bool newInstance = false)
    {
        var result = await _ui.Coordinator.LaunchPinAsync(pin, mode, newInstance, CancellationToken.None);
        if (result.Outcome is LaunchOutcome.Started or LaunchOutcome.Activated or LaunchOutcome.Cancelled) return;
        // Failures and unverified results are always told to the user (docs/05): a missing window is never reported as success.
        var text = Loc.Format("launch.prefix", pin.Name, Loc.Describe(result));
        Action? follow = result.Error == LaunchErrorCode.NotReviewed ? () => _ui.ShowSettings(SettingsSection.Entries, pin.Id, null) : null;
        ShowNotice(text, follow);
    }

    private void ShowWorkspaceMenu(RectPx anchor)
    {
        var state = _ui.Coordinator.State;
        var entries = new List<PopupEntry>();
        var canSwitch = state.Desktops is not null && state.Capabilities.Switch.IsUsable;

        entries.Add(new PopupEntry(Loc.Get("dock.global"), () => SwitchGlobalAsync(anchor), Glyph: "\uE774", IsChecked: state.ActiveWorkspaceId is null,
            Hint: state.ActiveWorkspaceId is null ? null : Loc.Get("menu.globalHint")));

        foreach (var ws in state.Config.Workspaces)
        {
            var orphaned = state.OrphanedWorkspaceIds.Contains(ws.Id);
            string? hint = ws.NativeDesktopId is null ? Loc.Get("menu.unbound") : orphaned ? Loc.Get("menu.orphaned") : null;
            if (!canSwitch && state.Desktops is null) hint = Loc.Get("menu.noDesktops");
            var workspaceId = ws.Id;
            entries.Add(new PopupEntry(ws.Name, () => SwitchWorkspaceAsync(workspaceId, anchor),
                Glyph: "\uE7F4", Hint: hint, IsChecked: state.ActiveWorkspaceId == ws.Id));
        }

        entries.Add(new PopupEntry("", IsSeparator: true));

        if (state.ActiveWorkspace is { } active)
        {
            if (state.Startup?.IsRunning == true)
            {
                entries.Add(new PopupEntry(Loc.Get("menu.cancelStartup"), () => { _ui.Coordinator.CancelStartup(); return Task.CompletedTask; }, Glyph: "\uE711"));
            }
            else
            {
                var hasAuto = PinTree.Flatten(active.Pins).Any(p => p.AutoStart);
                entries.Add(new PopupEntry(Loc.Get("menu.startWorkspace"), () => StartWorkspaceAsync(active.Id, anchor), Glyph: "\uE768",
                    IsEnabled: hasAuto, Hint: hasAuto ? null : Loc.Get("menu.noAutoStart")));
            }
        }
        else if (state.Desktops is not null && state.CurrentDesktopId is { } desktop && state.CanSave)
        {
            // The current desktop has no workspace yet: offer to adopt it; no desktop is created or switched.
            var info = state.Desktops.Desktops.FirstOrDefault(d => d.Id == desktop);
            var name = string.IsNullOrWhiteSpace(info?.Name) ? Loc.Format("menu.desktopName", (info?.Index ?? 0) + 1) : info!.Name!;
            entries.Add(new PopupEntry(Loc.Format("menu.adoptDesktop", name), () => AdoptDesktopAsync(name, desktop, anchor), Glyph: "\uE710"));
        }

        entries.Add(new PopupEntry(Loc.Get("menu.settings"), () => { _ui.ShowSettings(SettingsSection.Workspaces, null, null); return Task.CompletedTask; }, Glyph: "\uE713"));
        _ui.Popup.ShowMenu(anchor, Loc.Get("menu.workspaces"), entries);
    }

    private void ShowShortcutMenu(DockItem item, RectPx anchor)
    {
        var id = item.WorkspaceId!.Value;
        _ui.Popup.ShowMenu(anchor, item.Label,
        [
            new PopupEntry(Loc.Get("menu.removeDockShortcut"), () => RunAsync(() => _ui.Coordinator.UpdateConfigAsync(c => Result<TaviConfig>.Ok(c with
            {
                Dock = c.Dock with { WorkspaceShortcuts = c.Dock.WorkspaceShortcuts.Where(x => x != id).ToList() },
            }), CancellationToken.None), anchor), Glyph: "\uE74D"),
        ]);
    }

    private async Task RunAsync(Func<Task<Result>> action, RectPx anchor)
    {
        var result = await action();
        if (!result.Success) ShowNotice(result.Error?.Message ?? Loc.Get("error.generic"));
    }

    private async Task StartWorkspaceAsync(Guid workspaceId, RectPx anchor)
    {
        var result = await _ui.Coordinator.StartWorkspaceAsync(workspaceId, null, CancellationToken.None);
        if (!result.Success) ShowNotice(result.Error?.Message ?? Loc.Get("error.generic"));
    }

    private async Task AdoptDesktopAsync(string name, Guid desktopId, RectPx anchor)
    {
        var created = await _ui.Coordinator.CreateWorkspaceAsync(name, CancellationToken.None);
        if (!created.Success)
        {
            ShowNotice(created.Error?.Message ?? Loc.Get("error.generic"));
            return;
        }

        await RunAsync(() => _ui.Coordinator.BindWorkspaceAsync(created.Value, desktopId, CancellationToken.None), anchor);
    }

    private void ShowPinMenu(Pin pin, RectPx anchor)
    {
        var entries = new List<PopupEntry>();
        if (!pin.IsGroup)
        {
            PopupEntry Mode(string key, string glyph, LaunchMode mode, bool newInstance = false) => new(
                Loc.Get(key), () => LaunchAsync(pin, mode, anchor, newInstance), Glyph: glyph,
                IsEnabled: KindModes.IsAllowed(pin.Kind, mode), Hint: KindModes.IsAllowed(pin.Kind, mode) ? null : Loc.Get("menu.modeNotForKind"));
            entries.Add(Mode("menu.open", "\uE768", LaunchMode.Normal));
            entries.Add(Mode("menu.newInstance", "\uE710", LaunchMode.Normal, newInstance: true));
            entries.Add(Mode("menu.runAsAdmin", "\uE7EF", LaunchMode.Elevated));
            var otherUser = KindModes.IsAllowed(pin.Kind, LaunchMode.OtherUser);
            entries.Add(new PopupEntry(Loc.Get("menu.runAsOther"), () => { ShowOtherUserMenu(pin, anchor); return Task.CompletedTask; },
                Glyph: "\uE748", IsEnabled: otherUser, Hint: otherUser ? null : Loc.Get("menu.modeNotForKind"), KeepsPopup: true));
            entries.Add(Mode("menu.networkOnly", "\uE774", LaunchMode.NetworkOnly));
            entries.Add(new PopupEntry("", IsSeparator: true));
        }

        entries.Add(new PopupEntry(Loc.Get("menu.edit"), () => { _ui.ShowSettings(SettingsSection.Entries, pin.Id, null); return Task.CompletedTask; }, Glyph: "\uE70F"));
        var canSave = _ui.Coordinator.State.CanSave;
        entries.Add(new PopupEntry(Loc.Get("menu.moveTo"), () => { ShowTargetMenu(pin, anchor, move: true); return Task.CompletedTask; }, Glyph: "\uE8DE", IsEnabled: canSave, KeepsPopup: true));
        entries.Add(new PopupEntry(Loc.Get("menu.copyTo"), () => { ShowTargetMenu(pin, anchor, move: false); return Task.CompletedTask; }, Glyph: "\uF413", IsEnabled: canSave, KeepsPopup: true));
        entries.Add(new PopupEntry(Loc.Get("menu.remove"), () => { ShowRemoveConfirmation(pin, anchor); return Task.CompletedTask; }, Glyph: "\uE74D", IsEnabled: _ui.Coordinator.State.CanSave, KeepsPopup: true));
        _ui.Popup.ShowMenu(anchor, pin.Name, entries);
    }

    /// <summary>
    /// "Run as another user" is two choices. The administrator one is the same account plus that account's UAC consent,
    /// which a program that requires elevation needs; the plain choice stays available beside it.
    /// </summary>
    private void ShowOtherUserMenu(Pin pin, RectPx anchor)
    {
        _ui.Popup.ShowMenu(anchor, Loc.Get("menu.runAsOther"),
        [
            new PopupEntry(Loc.Get("menu.runAsOtherPlain"), () => LaunchAsync(pin, LaunchMode.OtherUser, anchor), Glyph: "\uE748"),
            new PopupEntry(Loc.Get("menu.runAsOtherAdmin"), () => LaunchAsync(pin, LaunchMode.OtherUserElevated, anchor), Glyph: "\uE7EF"),
        ]);
    }

    private void ShowTargetMenu(Pin pin, RectPx anchor, bool move)
    {
        var entries = PinTargets.List(_ui.Coordinator.State.Config, Loc.Get("dock.global"), move ? pin.Id : null)
            .Select(target => new PopupEntry(target.Label, () => RunAsync(() => _ui.Coordinator.UpdateConfigAsync(
                c => move ? ConfigTree.Move(c, pin.Id, target.Location, int.MaxValue) : ConfigTree.Copy(c, pin.Id, target.Location, int.MaxValue),
                CancellationToken.None), anchor), Glyph: "\uE8F1"))
            .ToList();
        _ui.Popup.ShowMenu(anchor, Loc.Get(move ? "menu.moveTo" : "menu.copyTo"), entries);
    }

    /// <summary>Removing an entry only edits Tavi's list. It needs one explicit confirmation because a group takes its children along.</summary>
    private void ShowRemoveConfirmation(Pin pin, RectPx anchor)
    {
        var count = PinTree.Count([pin]);
        var title = pin.IsGroup && count > 1 ? Loc.Format("menu.removeGroupConfirm", pin.Name, count - 1) : Loc.Format("menu.removeConfirm", pin.Name);
        _ui.Popup.ShowMenu(anchor, title,
        [
            new PopupEntry(Loc.Get("menu.removeYes"), () => RunAsync(() => _ui.Coordinator.UpdateConfigAsync(c => ConfigTree.Remove(c, pin.Id), CancellationToken.None), anchor), Glyph: "\uE74D"),
            new PopupEntry(Loc.Get("menu.cancel"), Glyph: "\uE711", Invoke: () => Task.CompletedTask),
        ]);
    }

    private static UIElement OpenWindowsBadge(int count, int sizeDip)
    {
        var onAccent = UiHelpers.ThemeBrush("TextOnAccentFillColorPrimaryBrush");
        var badge = new Border
        {
            Width = sizeDip * 0.78, Height = sizeDip * 0.78, CornerRadius = new CornerRadius(sizeDip * 0.22),
            Background = UiHelpers.ThemeBrush("AccentFillColorDefaultBrush"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        badge.Child = new TextBlock
        {
            Text = count > 99 ? "99+" : count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = sizeDip * (count > 9 ? 0.28 : 0.38),
            Foreground = onAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        return badge;
    }

    /// <summary>Live thumbnail chooser for a pinned app with multiple windows; clicking a tile toggles (shows/minimizes) that window.</summary>
    private void ShowWindowSwitcherPopup(DockItem item, RectPx anchor, bool sticky)
    {
        var windows = _ui.Windows.Windows.Where(w => item.Windows?.Contains(w.Hwnd) == true).ToList();
        if (windows.Count == 0)
        {
            _ui.Popup.Hide();
            return;
        }

        var entries = windows.Select(w => new PopupEntry(
            string.IsNullOrWhiteSpace(w.Title) ? item.Label : w.Title,
            () => ToggleWindowAsync(w.Hwnd),
            IsChecked: !w.IsMinimized,
            ImagePath: w.ImagePath,
            WindowHandle: w.Hwnd,
            Close: () => CloseWindowAsync(w.Hwnd))).ToList();
        _ui.Popup.ShowWindowThumbnails(anchor, item.Label, entries, sticky);
    }

    private async Task ToggleWindowAsync(nint hwnd)
    {
        var result = await _ui.Windows.ToggleWindowAsync(hwnd, CancellationToken.None);
        if (!result.Success) ShowNotice(result.Error?.Message ?? Loc.Get("error.generic"));
    }

    private async Task<bool> CloseWindowAsync(nint hwnd)
    {
        var result = await _ui.Windows.CloseWindowAsync(hwnd, CancellationToken.None);
        if (result.Success) return true;
        var text = result.Error?.Code == "closeDenied" ? Loc.Get("window.closeDenied") : result.Error?.Message ?? Loc.Get("error.generic");
        ShowNotice(text);
        return false;
    }

    /// <summary>The open-programs menu, centered above the dock. A right-click on an entry opens that window's own system menu.</summary>
    private void ShowRunningPopup(DockItem item, RectPx anchor, bool sticky)
    {
        var windows = _ui.Windows.Windows.Where(w => item.Windows?.Contains(w.Hwnd) == true).ToList();
        if (windows.Count == 0)
        {
            _ui.Popup.Hide();
            return;
        }

        var entries = windows.Select(w => new PopupEntry(
            string.IsNullOrWhiteSpace(w.Title) ? Loc.Get("menu.windows") : w.Title,
            () => ActivateWindowAsync(w, anchor),
            ImagePath: w.ImagePath,
            WindowHandle: w.Hwnd,
            Context: _ => ShowSystemMenuFor(w),
            Close: () => CloseWindowAsync(w.Hwnd))).ToList();
        _ui.Popup.ShowRunning(anchor, Loc.Format("dock.openWindows", windows.Count), entries, sticky);
    }

    private async Task ActivateWindowAsync(TrackedWindow window, RectPx anchor)
    {
        var result = await _ui.Windows.ActivateAsync(window.Hwnd, CancellationToken.None);
        if (!result.Success) ShowNotice(result.Error?.Message ?? Loc.Get("error.generic"));
    }

    /// <summary>Keyboard entry point (hotkey, tray): every dock item as one list, because the dock itself never takes focus.</summary>
    public void ShowKeyboardMenu()
    {
        var anchor = ScreenBounds;
        var entries = new List<PopupEntry>();
        foreach (var item in _model.Items.Where(i => i.Kind != DockItemKind.Separator))
        {
            var current = item;
            entries.Add(item.Kind switch
            {
                DockItemKind.TaskbarToggle => new PopupEntry(item.Label, () => { _ui.Services.Dock.ToggleTaskbar(); return Task.CompletedTask; }),
                DockItemKind.WorkspaceShortcut => new PopupEntry(item.Label, () => SwitchShortcutAsync(current, anchor), Glyph: current.WorkspaceId == DockProjector.GlobalShortcutId ? "\uE774" : "\uE7F4", IsChecked: current.IsRunning),
                DockItemKind.Settings => new PopupEntry(item.Label, () => { _ui.ShowSettings(SettingsSection.Workspaces, null, null); return Task.CompletedTask; }, Glyph: "\uE713"),
                DockItemKind.Group => new PopupEntry(item.Label, () => { ShowGroupPopup(current.Pin!, anchor); return Task.CompletedTask; }, Glyph: "\uE8F1", KeepsPopup: true),
                DockItemKind.Running => new PopupEntry(Loc.Format("dock.openWindows", current.Windows?.Count ?? 0), () => { ShowRunningPopup(current, anchor, sticky: true); return Task.CompletedTask; }, Glyph: "\uE737", KeepsPopup: true),
                _ => new PopupEntry(item.Label, () => LaunchAsync(current.Pin!, null, anchor), Glyph: UiHelpers.GlyphFor(item.Pin!.Kind), IsChecked: false),
            });
        }

        _ui.Popup.ShowMenu(anchor, Loc.Get("menu.dock"), entries);
    }

    private void ShowGroupPopup(Pin group, RectPx anchor, bool sticky = true)
    {
        // Always resolve the group from current state so edits or removals inside the group are reflected immediately.
        var current = ConfigTree.Find(_ui.Coordinator.State.Config, group.Id)?.Pin ?? group;
        _ui.Popup.ShowGroup(anchor, current, new GroupActions(
            pin => LaunchAsync(pin, null, anchor),
            g => _ui.ShowSettings(SettingsSection.Entries, g.Id, null),
            g => _ui.ShowSettings(SettingsSection.Entries, null, g.Id),
            ShowPinMenu), sticky);
    }

    // ---- drag and drop ------------------------------------------------------------------------------------------------

    private void OnDragOver(object sender, DragEventArgs e) => AcceptDrop(e);

    private void AcceptDrop(DragEventArgs e)
    {
        var view = e.DataView;
        var accepts = _ui.Coordinator.State.CanSave && (view.Contains(StandardDataFormats.StorageItems) || view.Contains(StandardDataFormats.WebLink) || view.Contains(StandardDataFormats.Text));
        e.AcceptedOperation = accepts ? DataPackageOperation.Link : DataPackageOperation.None;
        if (accepts) e.DragUIOverride.Caption = _ui.Coordinator.State.ActiveWorkspace is { } ws ? Loc.Format("drop.addTo", ws.Name) : Loc.Get("drop.addGlobal");
    }

    private async void OnDrop(object sender, DragEventArgs e) => await HandleDropAsync(e, null);

    /// <summary>
    /// Creates pins from dropped files, folders or links. Nothing is opened or probed (a dropped share path must not block
    /// the UI), and the new entries are trusted because the user created them just now.
    /// </summary>
    private async Task HandleDropAsync(DragEventArgs e, Guid? groupId)
    {
        var deferral = e.GetDeferral();
        try
        {
            var pins = new List<Pin>();
            var view = e.DataView;
            if (view.Contains(StandardDataFormats.StorageItems))
            {
                foreach (var item in await view.GetStorageItemsAsync())
                {
                    if (!string.IsNullOrEmpty(item.Path)) pins.Add(PinFactory.FromPath(item.Path, item.IsOfType(StorageItemTypes.Folder)));
                }
            }
            else if (view.Contains(StandardDataFormats.WebLink))
            {
                var uri = await view.GetWebLinkAsync();
                if (PathClassifier.IsHttpUrl(uri.AbsoluteUri)) pins.Add(PinFactory.FromUrl(uri.AbsoluteUri));
            }
            else if (view.Contains(StandardDataFormats.Text))
            {
                var text = (await view.GetTextAsync()).Trim();
                if (PathClassifier.IsHttpUrl(text)) pins.Add(PinFactory.FromUrl(text));
            }

            if (pins.Count == 0) return;
            var state = _ui.Coordinator.State;
            var location = new PinLocation(state.ActiveWorkspaceId, groupId);
            var anchor = ScreenBounds;
            var result = await _ui.Coordinator.UpdateConfigAsync(config =>
            {
                var next = config;
                foreach (var pin in pins)
                {
                    // Index is clamped by the tree: append at the end of the target list.
                    var added = ConfigTree.Add(next, location, int.MaxValue, pin);
                    if (!added.Success) return added;
                    next = added.Value!;
                }

                return Result<TaviConfig>.Ok(next);
            }, CancellationToken.None);

            if (!result.Success) ShowNotice(result.Error?.Message ?? Loc.Get("error.generic"));
        }
        finally
        {
            deferral.Complete();
        }
    }
}
