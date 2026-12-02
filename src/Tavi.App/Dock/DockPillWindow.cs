using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Tavi.App.Infrastructure;
using Tavi.Core.Geometry;
using Tavi.Windows;
using Windows.Foundation;

namespace Tavi.App;

/// <summary>
/// Small non-activating topmost pill with native Windows 11 DWM rounded corners. Reused for the hovered icon title bar,
/// which is click-through, and for the active workspace badge, which the user can drag and mirror (see <c>movable</c>).
/// </summary>
internal sealed class DockPillWindow : Window
{
    private const int HorizontalPaddingDip = 14;
    private const int MinWidthDip = 64;
    private const double DragStartThresholdDip = 6.0;

    /// <summary>Grid that shows the move cursor; <c>ProtectedCursor</c> is only reachable from a subclass.</summary>
    private sealed class MoveGrid : Grid
    {
        public MoveGrid() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);
    }

    private readonly Grid _root;
    private readonly TextBlock _label;
    private string _text = "";
    // The position the layout computed. A dragged window is never recorded anywhere: it simply stays where it was
    // dropped until this origin changes, the pill is hidden, or the user clicks it.
    private RectPx _bounds;
    private bool _visible;
    private bool _displaced;
    private bool _pressed;
    private bool _dragging;
    private (int X, int Y) _pressCursor;
    private RectPx _pressBounds;

    /// <summary>Raised on a double click; the owner decides what changes (the badge changes sides).</summary>
    public event Action? FlipRequested;

    public DockPillWindow(bool movable = false)
    {
        _label = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(HorizontalPaddingDip, 0, HorizontalPaddingDip, 0),
        };
        _root = movable ? new MoveGrid() : new Grid();
        _root.Background = UiHelpers.ThemeBrush("SolidBackgroundFillColorBaseBrush");
        _root.Children.Add(_label);
        Content = _root;
        UiHelpers.MakeSurface(this, noActivate: true, nativeRoundCorners: true);
        if (!movable)
        {
            WindowShaping.MakeClickThrough(UiHelpers.HandleOf(this));
            return;
        }

        _root.PointerPressed += OnPointerPressed;
        _root.PointerMoved += OnPointerMoved;
        _root.PointerReleased += (_, e) => EndGesture(e.Pointer);
        _root.PointerCaptureLost += (_, _) => EndGesture(null);
        _root.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            FlipRequested?.Invoke();
        };
    }

    private double Scale => _root.XamlRoot?.RasterizationScale ?? 1.0;

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(_root).Properties.IsLeftButtonPressed || WindowShaping.CursorPosition() is not { } cursor) return;
        _pressed = true;
        _dragging = false;
        _pressCursor = cursor;
        _pressBounds = WindowShaping.GetWindowRect(UiHelpers.HandleOf(this));
        _root.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_pressed || WindowShaping.CursorPosition() is not { } cursor) return;
        var dx = cursor.X - _pressCursor.X;
        var dy = cursor.Y - _pressCursor.Y;
        // A click that wobbles by a pixel or two must stay a click, so nothing moves before the threshold.
        if (!_dragging && Math.Max(Math.Abs(dx), Math.Abs(dy)) < Math.Ceiling(DragStartThresholdDip * Scale)) return;
        _dragging = true;
        _displaced = true;

        var width = _pressBounds.Width;
        var height = _pressBounds.Height;
        var left = _pressBounds.Left + dx;
        var top = _pressBounds.Top + dy;
        // Keep the whole pill on the monitor under the pointer so it can not be dropped out of reach.
        if (WindowShaping.MonitorAt(cursor.X, cursor.Y) is { } monitor)
        {
            var area = monitor.Monitor;
            left = Math.Clamp(left, area.Left, Math.Max(area.Left, area.Right - width));
            top = Math.Clamp(top, area.Top, Math.Max(area.Top, area.Bottom - height));
        }

        WindowShaping.PlaceTopmost(UiHelpers.HandleOf(this), new RectPx(left, top, left + width, top + height), activate: false);
    }

    /// <summary>
    /// Ends a press. A drag leaves the pill where it is; a plain click returns it to the computed origin, even when an
    /// earlier drag had moved it elsewhere.
    /// </summary>
    private void EndGesture(Pointer? pointer)
    {
        if (!_pressed) return;
        var wasDrag = _dragging;
        _pressed = false;
        _dragging = false;
        if (pointer is not null) _root.ReleasePointerCapture(pointer);
        if (!wasDrag) ReturnToOrigin();
    }

    private void ReturnToOrigin()
    {
        if (!_visible || !_displaced) return;
        _displaced = false;
        WindowShaping.PlaceTopmost(UiHelpers.HandleOf(this), _bounds, activate: false);
    }

    public int MeasureWidthPx(string text, double scale)
    {
        _label.Text = text;
        _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Before the first layout pass DesiredSize can be 0; fall back to a conservative character estimate.
        var textDip = _label.DesiredSize.Width > 0 ? _label.DesiredSize.Width : text.Length * 7.5;
        var totalDip = Math.Max(MinWidthDip, Math.Ceiling(textDip) + (2 * HorizontalPaddingDip) + 4);
        return (int)Math.Ceiling(totalDip * scale);
    }

    /// <param name="force">Places the pill at <paramref name="bounds"/> even when that origin is unchanged, which brings a dragged pill back.</param>
    public void ShowAt(string text, RectPx bounds, ElementTheme theme, bool force = false)
    {
        _root.RequestedTheme = theme;
        if (_text != text)
        {
            _text = text;
            _label.Text = text;
        }

        if (_visible && _bounds == bounds && !force) return;
        var moved = _bounds != bounds;
        _bounds = bounds;
        if (_pressed && _visible)
        {
            // The user is holding the pill; do not pull it away from the pointer. A later click returns it to the new origin.
            _displaced |= moved;
            return;
        }

        _displaced = false;
        var hwnd = UiHelpers.HandleOf(this);
        if (!_visible)
        {
            AppWindow.Show(false);
            _visible = true;
        }

        WindowShaping.PlaceTopmost(hwnd, bounds, activate: false);
    }

    public void Hide()
    {
        if (!_visible) return;
        _visible = false;
        _bounds = default;
        _displaced = false;
        _pressed = false;
        _dragging = false;
        WindowShaping.Hide(UiHelpers.HandleOf(this));
    }
}
