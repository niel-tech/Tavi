using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavi.App.Infrastructure;
using Tavi.Core.Geometry;
using Tavi.Windows;

namespace Tavi.App;

/// <summary>
/// Enlarged live preview of another application's window, centred on the monitor while the pointer rests on its tile in a
/// selection popup. It only mirrors the window through a DWM thumbnail: the source window is neither activated, restored
/// nor moved, and this overlay is click-through and never takes focus.
/// </summary>
internal sealed class WindowPreviewWindow : Window
{
    private const int PaddingDip = 8;

    private readonly Grid _root;
    private nint _thumbnail;
    private bool _visible;

    public WindowPreviewWindow()
    {
        _root = new Grid { Background = UiHelpers.ThemeBrush("SolidBackgroundFillColorBaseBrush") };
        Content = _root;
        UiHelpers.MakeSurface(this, noActivate: true, nativeRoundCorners: true);
        WindowShaping.MakeClickThrough(UiHelpers.HandleOf(this));
    }

    public bool IsVisible => _visible;

    /// <summary>Returns false (and shows nothing) when DWM refuses the thumbnail, e.g. for a window of a higher integrity level.</summary>
    public bool Show(nint sourceHwnd, MonitorGeometry monitor, nint belowHwnd, ElementTheme theme)
    {
        ReleaseThumbnail();
        var hwnd = UiHelpers.HandleOf(this);
        var thumbnail = WindowShaping.RegisterThumbnail(hwnd, sourceHwnd);
        if (WindowShaping.ThumbnailSourceSize(thumbnail) is not { } size)
        {
            WindowShaping.UnregisterThumbnail(thumbnail);
            Hide();
            return false;
        }

        var scale = monitor.Dpi / 96.0;
        var layout = PreviewGeometry.Compute(size.Width, size.Height, monitor.WorkArea, (int)Math.Ceiling(PaddingDip * scale));
        _root.RequestedTheme = theme;
        if (!_visible)
        {
            AppWindow.Show(false);
            _visible = true;
        }

        WindowShaping.PlaceBelow(hwnd, layout.Window, belowHwnd);
        if (!WindowShaping.UpdateThumbnail(thumbnail, layout.Content))
        {
            WindowShaping.UnregisterThumbnail(thumbnail);
            Hide();
            return false;
        }

        _thumbnail = thumbnail;
        return true;
    }

    public void Hide()
    {
        ReleaseThumbnail();
        if (!_visible) return;
        _visible = false;
        WindowShaping.Hide(UiHelpers.HandleOf(this));
    }

    private void ReleaseThumbnail()
    {
        WindowShaping.UnregisterThumbnail(_thumbnail);
        _thumbnail = 0;
    }
}
