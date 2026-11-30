using Tavi.Core.Model;

namespace Tavi.Core.Geometry;

public sealed record MonitorInfoPx(string Device, MonitorGeometry Geometry, bool IsPrimary);

/// <summary>
/// Conversion between a window's screen rectangle and the stored, monitor-relative logical placement (docs/05).
/// Stored values are DIP relative to the work-area origin of the named monitor so they survive DPI changes and a
/// different monitor arrangement. Restoring clamps into a work area; a missing monitor falls back to the primary one.
/// </summary>
public static class PlacementMath
{
    public const int MinSizePx = 120;

    public static WindowPlacement Capture(RectPx screenRect, WindowShowState state, MonitorInfoPx monitor)
    {
        var scale = monitor.Geometry.Dpi / 96.0;
        var work = monitor.Geometry.WorkArea;
        int Dip(int px) => (int)Math.Round(px / scale);
        return new WindowPlacement(
            monitor.Device,
            Dip(screenRect.Left - work.Left),
            Dip(screenRect.Top - work.Top),
            Math.Clamp(Dip(screenRect.Width), 1, Limits.MaxPlacementDip),
            Math.Clamp(Dip(screenRect.Height), 1, Limits.MaxPlacementDip),
            state);
    }

    /// <summary>Picks the monitor the rectangle overlaps most; the primary monitor when none overlaps.</summary>
    public static MonitorInfoPx MonitorFor(RectPx rect, IReadOnlyList<MonitorInfoPx> monitors)
    {
        MonitorInfoPx? best = null;
        long bestArea = 0;
        foreach (var m in monitors)
        {
            var w = Math.Min(rect.Right, m.Geometry.Monitor.Right) - Math.Max(rect.Left, m.Geometry.Monitor.Left);
            var h = Math.Min(rect.Bottom, m.Geometry.Monitor.Bottom) - Math.Max(rect.Top, m.Geometry.Monitor.Top);
            if (w > 0 && h > 0 && (long)w * h > bestArea)
            {
                best = m;
                bestArea = (long)w * h;
            }
        }

        return best ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    /// <summary>Screen rectangle for the placement on the current monitors; null when there is no monitor at all.</summary>
    public static (RectPx Rect, bool MonitorMissing)? Resolve(WindowPlacement placement, IReadOnlyList<MonitorInfoPx> monitors)
    {
        if (monitors.Count == 0) return null;
        var named = placement.MonitorDevice is null
            ? null
            : monitors.FirstOrDefault(m => string.Equals(m.Device, placement.MonitorDevice, StringComparison.OrdinalIgnoreCase));
        var monitor = named ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        var scale = monitor.Geometry.Dpi / 96.0;
        var work = monitor.Geometry.WorkArea;

        var width = Math.Clamp((int)Math.Round(placement.Width * scale), Math.Min(MinSizePx, work.Width), work.Width);
        var height = Math.Clamp((int)Math.Round(placement.Height * scale), Math.Min(MinSizePx, work.Height), work.Height);
        var left = Math.Clamp(work.Left + (int)Math.Round(placement.X * scale), work.Left, work.Right - width);
        var top = Math.Clamp(work.Top + (int)Math.Round(placement.Y * scale), work.Top, work.Bottom - height);
        return (new RectPx(left, top, left + width, top + height), named is null);
    }
}
