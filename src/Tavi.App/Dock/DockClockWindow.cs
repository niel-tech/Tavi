using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavi.App.Infrastructure;
using Tavi.Core.Geometry;
using Tavi.Windows;
using Windows.Foundation;

namespace Tavi.App;

/// <summary>
/// One line of system time and date, centered above the dock. The whole pill is half transparent: WinUI cannot fade only
/// the background, so the window alpha covers the text as well. Clicks pass through.
/// </summary>
internal sealed class DockClockWindow : Window
{
    public const byte Opacity = 128;
    private const int HorizontalPaddingDip = 12;

    private readonly Grid _root;
    private readonly TextBlock _label;
    private string _text = "";
    private RectPx _bounds;
    private bool _visible;

    public DockClockWindow()
    {
        _label = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(HorizontalPaddingDip, 0, HorizontalPaddingDip, 0),
        };
        _root = new Grid
        {
            Background = UiHelpers.ThemeBrush("SolidBackgroundFillColorBaseBrush"),
            Children = { _label },
        };
        Content = _root;
        UiHelpers.MakeSurface(this, noActivate: true, nativeRoundCorners: true);
        var hwnd = UiHelpers.HandleOf(this);
        WindowShaping.MakeClickThrough(hwnd);
        WindowShaping.SetOpacity(hwnd, Opacity);
    }

    public bool IsShown => _visible;

    public int MeasureWidthPx(string text, double scale)
    {
        _label.Text = text;
        _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var textDip = _label.DesiredSize.Width > 0 ? _label.DesiredSize.Width : text.Length * 7.5;
        return (int)Math.Ceiling((textDip + 4) * scale);
    }

    public void ShowAt(string text, RectPx bounds, ElementTheme theme)
    {
        _root.RequestedTheme = theme;
        if (_text != text)
        {
            _text = text;
            _label.Text = text;
        }

        if (_visible && _bounds == bounds) return;
        _bounds = bounds;
        var hwnd = UiHelpers.HandleOf(this);
        if (!_visible)
        {
            AppWindow.Show(false);
            _visible = true;
        }

        WindowShaping.PlaceTopmost(hwnd, bounds, activate: false);
        WindowShaping.SetOpacity(hwnd, Opacity);
    }

    public void Hide()
    {
        if (!_visible) return;
        _visible = false;
        _bounds = default;
        WindowShaping.Hide(UiHelpers.HandleOf(this));
    }
}
