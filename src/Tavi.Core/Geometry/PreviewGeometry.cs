namespace Tavi.Core.Geometry;

/// <summary>Placement of the enlarged window preview: <see cref="Window"/> is the overlay, <see cref="Content"/> the thumbnail inside it (client coordinates).</summary>
public sealed record PreviewLayout(RectPx Window, RectPx Content);

/// <summary>
/// Size and position of the enlarged window preview shown while hovering a window in a selection popup (docs/04). The
/// preview is centred in the work area and never exceeds <see cref="MaxFraction"/> of it. It is never magnified beyond the
/// window's own size, since a live DWM thumbnail scaled up would only be blurred. Physical pixels of one monitor.
/// </summary>
public static class PreviewGeometry
{
    public const double MaxFraction = 0.7;

    public static PreviewLayout Compute(int sourceWidth, int sourceHeight, RectPx workArea, int paddingPx)
    {
        var maxWidth = Math.Max(1, (int)(workArea.Width * MaxFraction) - (2 * paddingPx));
        var maxHeight = Math.Max(1, (int)(workArea.Height * MaxFraction) - (2 * paddingPx));
        sourceWidth = Math.Max(1, sourceWidth);
        sourceHeight = Math.Max(1, sourceHeight);

        var scale = Math.Min(1.0, Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight));
        var width = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        var height = Math.Max(1, (int)Math.Round(sourceHeight * scale));

        var windowWidth = width + (2 * paddingPx);
        var windowHeight = height + (2 * paddingPx);
        var left = workArea.Left + ((workArea.Width - windowWidth) / 2);
        var top = workArea.Top + ((workArea.Height - windowHeight) / 2);
        return new PreviewLayout(
            new RectPx(left, top, left + windowWidth, top + windowHeight),
            new RectPx(paddingPx, paddingPx, paddingPx + width, paddingPx + height));
    }
}
