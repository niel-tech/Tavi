using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tavi.App.Infrastructure;
using Tavi.Core.Geometry;
using Tavi.Windows;

namespace Tavi.App;

/// <summary>
/// Small round button that sits just outside the dock capsule. It never activates, so choosing a side does not take
/// focus from the application the user is working in.
/// </summary>
internal sealed class DockArrowWindow : Window
{
    public const int SizeDip = 28;
    public const int GapDip = 6;

    private readonly Grid _root;
    private RectPx _bounds;
    private bool _visible;

    public DockArrowWindow(string glyph, string name, Action click)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 12,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var button = new Button
        {
            Width = SizeDip, Height = SizeDip, MinWidth = 0, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(SizeDip / 2.0), BorderThickness = new Thickness(0),
            Background = UiHelpers.ThemeBrush("ControlFillColorDefaultBrush"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Content = icon,
        };
        AutomationHelper.Name(button, name);
        button.Click += (_, _) => click();
        _root = new Grid { Background = UiHelpers.ThemeBrush("SolidBackgroundFillColorBaseBrush"), Children = { button } };
        Content = _root;
        UiHelpers.MakeSurface(this, noActivate: true, nativeRoundCorners: true);
        _root.PointerEntered += (_, _) => PointerEnteredArrow?.Invoke();
        _root.PointerExited += (_, _) => PointerLeftArrow?.Invoke();
    }

    public bool IsShown => _visible;
    public RectPx Place => _bounds;
    public event Action? PointerEnteredArrow;
    public event Action? PointerLeftArrow;

    public void ShowAt(RectPx bounds, ElementTheme theme)
    {
        _root.RequestedTheme = theme;
        if (_visible && _bounds == bounds) return;
        _bounds = bounds;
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
        WindowShaping.Hide(UiHelpers.HandleOf(this));
    }
}
