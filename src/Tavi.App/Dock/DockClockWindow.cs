using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavi.App.Infrastructure;
using Tavi.Core.Geometry;
using Tavi.Windows;
using Windows.Foundation;

namespace Tavi.App;

/// <summary>
/// System time and date just above the dock, in the same non-activating click-through pill as the hover title.
/// It stands in for the taskbar clock while that bar is hidden and never takes a click.
/// </summary>
internal sealed class DockClockWindow : Window
{
    private const int HorizontalPaddingDip = 12;

    private readonly Grid _root;
    private readonly TextBlock _time;
    private readonly TextBlock _date;
    private string _timeText = "";
    private string _dateText = "";
    private RectPx _bounds;
    private bool _visible;

    public DockClockWindow()
    {
        _time = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        _date = new TextBlock { FontSize = 11, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -2, 0, 0) };
        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(HorizontalPaddingDip, 2, HorizontalPaddingDip, 2),
            Children = { _time, _date },
        };
        _root = new Grid
        {
            Background = UiHelpers.ThemeBrush("SolidBackgroundFillColorBaseBrush"),
            Children = { stack },
        };
        Content = _root;
        UiHelpers.MakeSurface(this, noActivate: true, nativeRoundCorners: true);
        WindowShaping.MakeClickThrough(UiHelpers.HandleOf(this));
    }

    public bool IsShown => _visible;

    public int MeasureWidthPx(string time, string date, double scale)
    {
        _time.Text = time;
        _date.Text = date;
        _time.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _date.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var textDip = Math.Max(_time.DesiredSize.Width, _date.DesiredSize.Width);
        if (textDip <= 0) textDip = Math.Max(time.Length, date.Length) * 8.0;
        return (int)Math.Ceiling((textDip + (2 * HorizontalPaddingDip) + 4) * scale);
    }

    public void ShowAt(string time, string date, RectPx bounds, ElementTheme theme)
    {
        _root.RequestedTheme = theme;
        if (_timeText != time) { _timeText = time; _time.Text = time; }
        if (_dateText != date) { _dateText = date; _date.Text = date; }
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
