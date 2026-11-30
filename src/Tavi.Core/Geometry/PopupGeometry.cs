using Tavi.Core.Model;

namespace Tavi.Core.Geometry;

/// <summary>Where a popup opens relative to the dock: inward, toward the middle of the screen (docs/04).</summary>
public enum PopupSide
{
    Above,
    Left,
    Right,
}

/// <summary>
/// Position of a popup (menu, group, notice) relative to its anchor. Callers pass the whole dock as anchor, so every popup
/// is centred on the dock and opens inward (above a bottom dock, to the right of a left dock, to the left of a right dock)
/// rather than beside the icon that opened it (docs/04). All values are physical pixels of one monitor.
/// </summary>
public static class PopupGeometry
{
    public static PopupSide SideOf(DockPlacement placement) => placement switch
    {
        DockPlacement.LeftCenter => PopupSide.Right,
        DockPlacement.RightCenter => PopupSide.Left,
        _ => PopupSide.Above,
    };

    /// <summary>Pixels available inward from the dock along the direction the popup opens.</summary>
    public static int Available(PopupSide side, RectPx anchor, RectPx workArea, int gapPx) => side switch
    {
        PopupSide.Left => Math.Max(0, anchor.Left - gapPx - workArea.Left),
        PopupSide.Right => Math.Max(0, workArea.Right - (anchor.Right + gapPx)),
        _ => MaxHeightAbove(anchor, workArea, gapPx),
    };
    /// <summary>
    /// Strip between the opening icon and the popup (including the horizontal offset between them). A hover popup stays
    /// open while the cursor is on the icon, on this strip or on the popup; the strip ends at the icon so neighbouring
    /// icons are not part of it.
    /// </summary>
    public static RectPx HoverBridge(RectPx source, RectPx popup)
    {
        var left = Math.Min(source.Left, popup.Left);
        var right = Math.Max(source.Right, popup.Right);
        if (popup.Bottom <= source.Top) return new RectPx(left, popup.Bottom, right, source.Top);
        if (popup.Top >= source.Bottom) return new RectPx(left, source.Bottom, right, popup.Top);
        var top = Math.Min(source.Top, popup.Top);
        var bottom = Math.Max(source.Bottom, popup.Bottom);
        if (popup.Right <= source.Left) return new RectPx(popup.Right, top, source.Left, bottom);
        if (popup.Left >= source.Right) return new RectPx(source.Right, top, popup.Left, bottom);
        return source;
    }

    /// <summary>Height that fits between the work-area top and the anchor, leaving the gap.</summary>
    public static int MaxHeightAbove(RectPx anchor, RectPx workArea, int gapPx) => Math.Max(0, anchor.Top - gapPx - workArea.Top);

    public static RectPx Compute(RectPx anchor, int width, int height, RectPx workArea, int gapPx, PopupSide side = PopupSide.Above)
    {
        width = Math.Min(width, Math.Max(1, workArea.Width));
        height = Math.Min(height, Math.Max(1, workArea.Height));
        if (side == PopupSide.Above)
        {
            var left = Math.Clamp(anchor.Left + ((anchor.Width - width) / 2), workArea.Left, workArea.Right - width);
            var top = anchor.Top - gapPx - height;
            // Not enough room above (dock near the top, or a very tall popup): open below the anchor instead of clipping.
            if (top < workArea.Top) top = Math.Min(anchor.Bottom + gapPx, workArea.Bottom - height);
            top = Math.Clamp(top, workArea.Top, workArea.Bottom - height);
            return new RectPx(left, top, left + width, top + height);
        }

        var room = Math.Max(1, Available(side, anchor, workArea, gapPx));
        width = Math.Min(width, room);
        var centerY = anchor.Top + (anchor.Height / 2);
        var sideTop = Math.Clamp(centerY - (height / 2), workArea.Top, Math.Max(workArea.Top, workArea.Bottom - height));
        var sideLeft = side == PopupSide.Left ? anchor.Left - gapPx - width : anchor.Right + gapPx;
        sideLeft = Math.Clamp(sideLeft, workArea.Left, Math.Max(workArea.Left, workArea.Right - width));
        return new RectPx(sideLeft, sideTop, sideLeft + width, sideTop + height);
    }
}
