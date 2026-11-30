using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavi.App.Infrastructure;
using Tavi.Core.Geometry;
using Tavi.Windows;
using Windows.Foundation;

namespace Tavi.App;

/// <summary>
/// Small non-activating, click-through topmost pill with native Windows 11 DWM rounded corners.
/// Reused for both the hovered icon title bar above the dock and the active workspace badge at the left edge.
/// </summary>
internal sealed class DockPillWindow : Window
{
    private const int HorizontalPaddingDip = 14;
    private const int MinWidthDip = 64;

    private readonly Grid _root;
    private readonly TextBlock _label;
    private string _text = "";
    private RectPx _bounds;
    private bool _visible;

    public DockPillWindow()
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
        _root = new Grid
        {
            Background = UiHelpers.ThemeBrush("SolidBackgroundFillColorBaseBrush"),
            Children = { _label },
        };
        Content = _root;
        UiHelpers.MakeSurface(this, noActivate: true, nativeRoundCorners: true);
        WindowShaping.MakeClickThrough(UiHelpers.HandleOf(this));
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
    }

    public void Hide()
    {
        if (!_visible) return;
        _visible = false;
        _bounds = default;
        WindowShaping.Hide(UiHelpers.HandleOf(this));
    }
}
