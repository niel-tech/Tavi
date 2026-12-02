using Tavi.Core.Model;

namespace Tavi.Core.Geometry;

public readonly record struct RectPx(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public enum TaskbarEdge
{
    Left,
    Top,
    Right,
    Bottom,
    Unknown,
}

/// <param name="AutoHide">ABM_GETSTATE auto-hide flag. Tavi changes it only in the taskbar-hidden mode (docs/04 mode C).</param>
/// <param name="RevealedInsetPx">How many pixels of an auto-hidden taskbar currently lie on the monitor. Zero when the bar is not auto-hidden.</param>
/// <param name="Visible">Whether the taskbar window is shown. A hidden window keeps its last rectangle, so its inset is not used.</param>
public sealed record TaskbarInfo(bool AutoHide, TaskbarEdge Edge, RectPx Bounds, int RevealedInsetPx = 0, bool Visible = true);

/// <summary>Physical-pixel monitor rectangle and work area plus the effective DPI of that monitor.</summary>
public sealed record MonitorGeometry(RectPx Monitor, RectPx WorkArea, uint Dpi);

public sealed record DockContent(int ItemCount, int SeparatorCount);

public sealed record DockLayout(
    RectPx Bounds,
    bool Overflow,
    int CornerRadiusPx,
    double Scale);

/// <summary>
/// Pure geometry of the floating capsule (docs/04). All inputs are physical pixels from the monitor under the dock;
/// nothing assumes the monitor starts at (0,0) or that the taskbar is at the bottom or 48 px high.
/// </summary>
public static class DockGeometry
{
    public const int CornerRadiusDip = 20;
    public const int InternalPaddingDip = 8;
    public const int ItemGapDip = 6;
    public const int SeparatorWidthDip = 1;
    public const int OuterMarginDip = 16;
    public const int MaxWidthDip = 960;
    public const int HoverBannerGapDip = 8;
    public const int PillHeightDip = 30;
    /// <summary>Single-line system clock shown above a bottom dock while the taskbar is hidden. Same height as the hover pill.</summary>
    public const int ClockHeightDip = PillHeightDip;

    /// <summary>
    /// Whether Tavi controls the taskbar at all (docs/04 mode C): only in the taskbar-hidden mode while the dock is shown.
    /// A hidden dock hands the taskbar back, so the user is never left without Start and the tray.
    /// </summary>
    public static bool TaskbarManaged(DockMode mode, bool dockVisible) => mode == DockMode.TaskbarHidden && dockVisible;

    /// <summary>
    /// The mode that is actually applied. The taskbar-hidden mode needs its capability; without it the dock stays
    /// supplementary and nothing is changed on the taskbar. The reason is shown in Settings and Diagnostics.
    /// </summary>
    public static (DockMode Mode, string? FallbackReason) ResolveMode(DockSettings settings, DockCapabilities capabilities)
    {
        if (settings.Mode == DockMode.TaskbarHidden && !capabilities.TaskbarHidden.IsUsable)
            return (DockMode.Supplementary, capabilities.TaskbarHidden.Reason ?? "The taskbar-hidden mode is not supported here.");
        return (settings.Mode, null);
    }

    /// <summary>
    /// Whether the taskbar should be hidden now. Auto-hide is then on and the bar is hidden with an edge guard; the user's
    /// toggle shows it again with auto-hide off, so it stays visible instead of sliding away.
    /// </summary>
    public static bool TaskbarHiddenWanted(DockMode mode, bool shownByUser, bool dockVisible) =>
        TaskbarManaged(mode, dockVisible) && !shownByUser;

    public static int CellDip(DockSettings s) => s.IconSizeDip + 12;
    public static int HeightDip(DockSettings s) => CellDip(s) + (2 * InternalPaddingDip);
    /// <summary>Extra length of a cell past <see cref="CellDip"/> so the running dot clears the icon. A vertical dock stacks that full cell.</summary>
    public const int RunningClearanceDip = 6;

    /// <summary>Left and right placements stack the cells downward. The bottom placement stays a horizontal row.</summary>
    public static bool IsVertical(DockPlacement placement) => placement is DockPlacement.LeftCenter or DockPlacement.RightCenter;

    /// <summary>Natural content width in DIP: padding, one cell per item, gaps and one slim separator per group boundary.</summary>
    public static int ContentWidthDip(DockContent content, DockSettings s) => ContentSpanDip(content, s, vertical: false);

    /// <summary>
    /// Length of the capsule along its icon row. A vertical dock uses the full cell (icon plus the running-dot clearance);
    /// counting only <see cref="CellDip"/> would clip the first and last items, which are the taskbar toggle and Settings.
    /// </summary>
    public static int ContentSpanDip(DockContent content, DockSettings s, bool vertical)
    {
        var cell = CellDip(s) + (vertical ? RunningClearanceDip : 0);
        var items = Math.Max(content.ItemCount, 1);
        return (2 * InternalPaddingDip) + (items * cell) + ((items - 1) * ItemGapDip)
               + (content.SeparatorCount * (SeparatorWidthDip + ItemGapDip));
    }

    /// <summary>Pixels of <paramref name="window"/> that lie inside <paramref name="monitor"/> along the taskbar edge.</summary>
    public static int OverlapThickness(TaskbarEdge edge, RectPx window, RectPx monitor)
    {
        var left = Math.Max(window.Left, monitor.Left);
        var top = Math.Max(window.Top, monitor.Top);
        var right = Math.Min(window.Right, monitor.Right);
        var bottom = Math.Min(window.Bottom, monitor.Bottom);
        if (right <= left || bottom <= top) return 0;
        return edge is TaskbarEdge.Left or TaskbarEdge.Right ? right - left : bottom - top;
    }

    /// <summary><paramref name="settings"/>.Mode must already be the mode from <see cref="ResolveMode"/>.</summary>
    public static DockLayout Compute(MonitorGeometry monitor, TaskbarInfo taskbar, DockSettings settings, DockContent content)
    {
        var scale = monitor.Dpi / 96.0;
        int Px(double dip) => (int)Math.Ceiling(dip * scale);

        var work = monitor.WorkArea;
        var maxWidthPx = Math.Max(Px(CellDip(settings) + (2 * InternalPaddingDip)),
            Math.Min(work.Width - Px(2 * OuterMarginDip), Px(MaxWidthDip)));
        var desired = Px(ContentWidthDip(content, settings));
        var width = Math.Min(desired, maxWidthPx);
        var height = Px(HeightDip(settings));
        var gap = Px(settings.BottomGapDip);
        if (IsVertical(settings.Placement))
            return PlaceOnSide(monitor, taskbar, settings, content, scale, gap, Px);

        // An auto-hidden bar keeps the work area full-screen and slides over it when revealed. The inset is only the
        // part currently on the monitor, so a hidden bar (a sliver) barely moves the dock and a revealed bar lifts it
        // by its own height. The configured gap is applied after that and is never replaced by the inset.
        // A bar that is hidden by Tavi keeps its last rectangle, so its inset must not lift the dock.
        var barHidden = !taskbar.Visible;
        var inset = taskbar.AutoHide && !barHidden ? Math.Max(0, taskbar.RevealedInsetPx) : 0;
        var leftLimit = work.Left;
        var rightLimit = work.Right;
        if (taskbar.Edge == TaskbarEdge.Left) leftLimit = Math.Max(leftLimit, monitor.Monitor.Left + inset);
        if (taskbar.Edge == TaskbarEdge.Right) rightLimit = Math.Min(rightLimit, monitor.Monitor.Right - inset);

        // Centered on the monitor itself, then clamped so a side taskbar is never covered.
        var left = monitor.Monitor.Left + ((monitor.Monitor.Width - width) / 2);
        left = Math.Clamp(left, leftLimit, Math.Max(leftLimit, rightLimit - width));

        // Supplementary: above the visible taskbar (work-area bottom). Taskbar-hidden: the monitor edge while Tavi has the
        // bar hidden, so the native reveal strip stays free below the gap; with the bar shown (auto-hide off) it is above it.
        var bottomEdge = settings.Mode == DockMode.TaskbarHidden && barHidden
            ? monitor.Monitor.Bottom
            : work.Bottom;
        if (taskbar.Edge == TaskbarEdge.Bottom)
            bottomEdge = Math.Min(bottomEdge, monitor.Monitor.Bottom - inset);
        var top = bottomEdge - gap - height;

        return new DockLayout(new RectPx(left, top, left + width, top + height), desired > width, Px(CornerRadiusDip), scale);
    }

    /// <summary>
    /// Vertical capsule on the left or right edge. The long axis is the same content length as the horizontal dock,
    /// centered on the monitor and clamped into the work area. The configured gap is the distance to that edge.
    /// </summary>
    private static DockLayout PlaceOnSide(
        MonitorGeometry monitor, TaskbarInfo taskbar, DockSettings settings, DockContent content,
        double scale, int gap, Func<double, int> px)
    {
        var work = monitor.WorkArea;
        var thickness = px(HeightDip(settings));
        var desired = px(ContentSpanDip(content, settings, vertical: true));
        var barHidden = !taskbar.Visible;
        var inset = taskbar.AutoHide && !barHidden ? Math.Max(0, taskbar.RevealedInsetPx) : 0;

        var topLimit = work.Top;
        var bottomLimit = work.Bottom;
        if (taskbar.Edge == TaskbarEdge.Top) topLimit = Math.Max(topLimit, monitor.Monitor.Top + inset);
        if (taskbar.Edge == TaskbarEdge.Bottom) bottomLimit = Math.Min(bottomLimit, monitor.Monitor.Bottom - inset);

        var span = Math.Max(thickness, bottomLimit - topLimit);
        var maxLong = Math.Max(thickness, Math.Min(Math.Max(thickness, span - px(2 * OuterMarginDip)), px(MaxWidthDip)));
        var length = Math.Min(desired, maxLong);

        var top = monitor.Monitor.Top + ((monitor.Monitor.Height - length) / 2);
        top = Math.Clamp(top, topLimit, Math.Max(topLimit, bottomLimit - length));

        // Same edge rule as the bottom dock: supplementary uses the work area (outside a visible taskbar); a taskbar Tavi
        // has hidden uses the monitor edge, then a revealed auto-hidden bar on that edge pushes the dock in.
        var onMonitorEdge = settings.Mode == DockMode.TaskbarHidden && barHidden;
        int left;
        if (settings.Placement == DockPlacement.LeftCenter)
        {
            var edge = onMonitorEdge ? monitor.Monitor.Left : work.Left;
            if (taskbar.Edge == TaskbarEdge.Left) edge = Math.Max(edge, monitor.Monitor.Left + inset);
            left = edge + gap;
        }
        else
        {
            var edge = onMonitorEdge ? monitor.Monitor.Right : work.Right;
            if (taskbar.Edge == TaskbarEdge.Right) edge = Math.Min(edge, monitor.Monitor.Right - inset);
            left = edge - gap - thickness;
        }

        return new DockLayout(new RectPx(left, top, left + thickness, top + length), desired > length, px(CornerRadiusDip), scale);
    }

    /// <summary>
    /// System clock centered above a bottom dock, with the same gap as the hover title, clamped into the monitor.
    /// </summary>
    public static RectPx ClockBounds(RectPx dock, RectPx monitor, int widthPx, int heightPx, double scale)
    {
        var margin = (int)Math.Ceiling(OuterMarginDip * scale);
        var gap = (int)Math.Ceiling(HoverBannerGapDip * scale);
        var maxWidth = Math.Max(1, monitor.Width - (2 * margin));
        var width = Math.Clamp(widthPx, 1, maxWidth);
        var center = dock.Left + (dock.Width / 2);
        var left = Math.Clamp(center - (width / 2), monitor.Left + margin, Math.Max(monitor.Left + margin, monitor.Right - margin - width));
        var bottom = Math.Max(monitor.Top + heightPx, dock.Top - gap);
        return new RectPx(left, bottom - heightPx, left + width, bottom);
    }

    /// <summary>
    /// Title bar inward from the dock: above a bottom dock, to the right of a left dock, to the left of a right dock.
    /// Centered on the dock and clamped to the monitor so long titles never spill off screen.
    /// </summary>
    public static RectPx HoverBannerBounds(RectPx dockBounds, RectPx monitor, int desiredWidthPx, int heightPx, double scale, DockPlacement placement = DockPlacement.BottomCenter)
    {
        var margin = (int)Math.Ceiling(OuterMarginDip * scale);
        var gap = (int)Math.Ceiling(HoverBannerGapDip * scale);
        if (placement == DockPlacement.BottomCenter)
        {
            var maxWidth = Math.Max(1, monitor.Width - (2 * margin));
            var width = Math.Clamp(desiredWidthPx, 1, maxWidth);
            var center = dockBounds.Left + (dockBounds.Width / 2);
            var left = Math.Clamp(center - (width / 2), monitor.Left + margin, Math.Max(monitor.Left + margin, monitor.Right - margin - width));
            var bottom = Math.Max(monitor.Top + heightPx, dockBounds.Top - gap);
            return new RectPx(left, bottom - heightPx, left + width, bottom);
        }

        var height = Math.Clamp(heightPx, 1, Math.Max(1, monitor.Height - (2 * margin)));
        var centerY = dockBounds.Top + (dockBounds.Height / 2);
        var top = Math.Clamp(centerY - (height / 2), monitor.Top + margin, Math.Max(monitor.Top + margin, monitor.Bottom - margin - height));
        if (placement == DockPlacement.LeftCenter)
        {
            var room = Math.Max(1, monitor.Right - margin - (dockBounds.Right + gap));
            var width = Math.Clamp(desiredWidthPx, 1, room);
            var left = dockBounds.Right + gap;
            return new RectPx(left, top, left + width, top + height);
        }

        var roomLeft = Math.Max(1, dockBounds.Left - gap - (monitor.Left + margin));
        var sideWidth = Math.Clamp(desiredWidthPx, 1, roomLeft);
        var sideLeft = dockBounds.Left - gap - sideWidth;
        return new RectPx(sideLeft, top, sideLeft + sideWidth, top + height);
    }

    /// <summary>
    /// Active workspace badge. A bottom dock keeps it at the left edge of the work area, vertically centered on the dock.
    /// A left dock puts it in the bottom-left corner and a right dock in the bottom-right corner. If the capsule already
    /// fills that corner, the badge moves up just clear of it. Returns null when a bottom dock leaves no room beside it.
    /// <paramref name="mirrored"/> puts the badge on the opposite side in every placement: the right edge beside a bottom
    /// dock, the bottom-right corner beside a left dock and the bottom-left corner beside a right dock. The side is a
    /// session choice of the user, so it is an argument here and not part of the dock settings.
    /// </summary>
    public static RectPx? WorkspaceBadgeBounds(RectPx dockBounds, RectPx workArea, int desiredWidthPx, int heightPx, double scale, DockPlacement placement = DockPlacement.BottomCenter, bool mirrored = false)
    {
        var margin = (int)Math.Ceiling(OuterMarginDip * scale);
        var gap = (int)Math.Ceiling(HoverBannerGapDip * scale);
        if (placement is DockPlacement.LeftCenter or DockPlacement.RightCenter)
        {
            var atLeft = (placement == DockPlacement.LeftCenter) != mirrored;
            var maxWidth = Math.Max(1, workArea.Width - (2 * margin));
            var width = Math.Clamp(desiredWidthPx, 1, maxWidth);
            var left = atLeft
                ? workArea.Left + margin
                : Math.Max(workArea.Left + margin, workArea.Right - margin - width);
            var top = workArea.Bottom - margin - heightPx;
            if (top < workArea.Top) return null;
            var badge = new RectPx(left, top, left + width, top + heightPx);
            if (!Intersects(badge, dockBounds)) return badge;

            var lifted = dockBounds.Top - gap - heightPx;
            if (lifted >= workArea.Top) return new RectPx(left, lifted, left + width, lifted + heightPx);
            left = atLeft
                ? Math.Min(workArea.Right - margin - width, dockBounds.Right + gap)
                : Math.Max(workArea.Left + margin, dockBounds.Left - gap - width);
            return new RectPx(left, top, left + width, top + heightPx);
        }

        // Beside a bottom dock the badge uses the room between the dock and the chosen edge of the work area.
        var available = mirrored
            ? workArea.Right - margin - (dockBounds.Right + gap)
            : dockBounds.Left - gap - (workArea.Left + margin);
        if (available < (int)Math.Ceiling(48 * scale)) return null;
        var badgeWidth = Math.Clamp(desiredWidthPx, 1, available);
        var centered = dockBounds.Top + ((dockBounds.Height - heightPx) / 2);
        var badgeLeft = mirrored ? workArea.Right - margin - badgeWidth : workArea.Left + margin;
        return new RectPx(badgeLeft, centered, badgeLeft + badgeWidth, centered + heightPx);
    }

    private static bool Intersects(RectPx a, RectPx b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;
}
