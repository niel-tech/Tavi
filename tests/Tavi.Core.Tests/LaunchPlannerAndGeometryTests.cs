using Tavi.Core.Geometry;
using Tavi.Core.Launch;
using Tavi.Core.Model;

namespace Tavi.Core.Tests;

public class LaunchPlannerAndGeometryTests
{
    private static readonly LaunchPlannerContext Ctx = new(@"C:\Users\Test", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");

    private static Pin Leaf(ItemKind kind, string target, LaunchMode mode = LaunchMode.Normal) =>
        new() { Id = Guid.NewGuid(), Kind = kind, Name = "n", Target = target, LaunchMode = mode };

    [Theory]
    [InlineData(LaunchMode.Normal, LaunchRoute.Process, false)]
    [InlineData(LaunchMode.Elevated, LaunchRoute.ShellRunAs, false)]
    [InlineData(LaunchMode.OtherUser, LaunchRoute.LogonWithProfile, true)]
    [InlineData(LaunchMode.OtherUserElevated, LaunchRoute.LogonElevated, true)]
    [InlineData(LaunchMode.NetworkOnly, LaunchRoute.LogonNetworkOnly, true)]
    public void Executable_routes_follow_the_matrix(LaunchMode mode, LaunchRoute route, bool credentials)
    {
        var plan = LaunchPlanner.Build(Leaf(ItemKind.Executable, @"C:\T\a.exe"), mode, Ctx).Value!;
        Assert.Equal(route, plan.Route);
        Assert.Equal(credentials, plan.NeedsCredentials);
    }

    [Theory]
    [InlineData(ItemKind.Folder, @"C:\x")]
    [InlineData(ItemKind.File, @"C:\x.txt")]
    [InlineData(ItemKind.Url, "https://example.org")]
    [InlineData(ItemKind.Rdp, @"C:\x.rdp")]
    public void Associations_open_through_the_shell_and_refuse_other_identities(ItemKind kind, string target)
    {
        Assert.Equal(LaunchRoute.ShellOpen, LaunchPlanner.Build(Leaf(kind, target), null, Ctx).Value!.Route);
        foreach (var mode in new[] { LaunchMode.Elevated, LaunchMode.OtherUser, LaunchMode.OtherUserElevated, LaunchMode.NetworkOnly })
            Assert.Equal(PlanErrors.UnsupportedMode, LaunchPlanner.Build(Leaf(kind, target), mode, Ctx).Error!.Code);
    }

    [Fact]
    public void Shortcuts_open_normally_and_are_resolved_for_other_modes()
    {
        Assert.Equal(LaunchRoute.ShellOpen, LaunchPlanner.Build(Leaf(ItemKind.Shortcut, @"C:\a.lnk"), null, Ctx).Value!.Route);
        Assert.Equal(LaunchRoute.ResolveShortcut, LaunchPlanner.Build(Leaf(ItemKind.Shortcut, @"C:\a.lnk"), LaunchMode.Elevated, Ctx).Value!.Route);
    }

    [Fact]
    public void Scripts_use_the_trusted_host_without_bypassing_execution_policy()
    {
        var pin = Leaf(ItemKind.Script, @"C:\s\run.ps1") with { Arguments = ["one", "two words"] };
        var plan = LaunchPlanner.Build(pin, null, Ctx).Value!;
        Assert.Equal(Ctx.PowerShellHostPath, plan.FileName);
        Assert.Equal(["-NoLogo", "-NoProfile", "-File", @"C:\s\run.ps1", "one", "two words"], plan.Arguments);
        Assert.DoesNotContain(plan.Arguments, a => a.Contains("ExecutionPolicy", StringComparison.OrdinalIgnoreCase) || a.Equals("-Command", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Groups_and_unreviewed_entries_are_never_launched()
    {
        Assert.Equal(PlanErrors.Group, LaunchPlanner.Build(TestData.Group("g"), null, Ctx).Error!.Code);
        var pending = Leaf(ItemKind.Executable, @"C:\a.exe") with { ReviewState = ReviewState.NeedsReview };
        Assert.Equal(PlanErrors.NotReviewed, LaunchPlanner.Build(pending, null, Ctx).Error!.Code);
    }

    [Fact]
    public void Invalid_targets_are_refused_by_the_planner()
    {
        Assert.Equal(PlanErrors.InvalidTarget, LaunchPlanner.Build(Leaf(ItemKind.Executable, @"..\a.exe"), null, Ctx).Error!.Code);
        Assert.Equal(PlanErrors.InvalidTarget, LaunchPlanner.Build(Leaf(ItemKind.Url, "javascript:alert(1)"), null, Ctx).Error!.Code);
    }

    [Theory]
    [InlineData(@"C:\T\a.exe", LaunchMode.Normal, @"C:\T")]
    [InlineData(@"\\srv\share\d\a.exe", LaunchMode.Normal, @"C:\Users\Test")]
    [InlineData(@"\\srv\share\d\a.exe", LaunchMode.Elevated, @"C:\Users\Test")]
    [InlineData(@"\\srv\share\d\a.exe", LaunchMode.OtherUser, @"\\srv\share\d")]
    [InlineData(@"\\srv\share\d\a.exe", LaunchMode.OtherUserElevated, @"\\srv\share\d")]
    [InlineData(@"\\srv\share\d\a.exe", LaunchMode.NetworkOnly, @"\\srv\share\d")]
    public void Working_directory_is_chosen_explicitly_per_mode(string target, LaunchMode mode, string expected) =>
        Assert.Equal(expected, LaunchPlanner.Build(Leaf(ItemKind.Executable, target), mode, Ctx).Value!.WorkingDirectory);

    [Fact]
    public void Configured_working_directory_wins() =>
        Assert.Equal(@"D:\Work", LaunchPlanner.Build(Leaf(ItemKind.Executable, @"C:\T\a.exe") with { WorkingDirectory = @"D:\Work" }, null, Ctx).Value!.WorkingDirectory);

    [Fact]
    public void Command_line_is_quoted_with_arguments_kept_apart()
    {
        var plan = LaunchPlanner.Build(Leaf(ItemKind.Executable, @"C:\Program Files\A\a.exe") with { Arguments = ["x y", ""] }, null, Ctx).Value!;
        Assert.Equal("\"C:\\Program Files\\A\\a.exe\" \"x y\" \"\"", plan.CommandLine);
    }

    // ---- geometry -------------------------------------------------------------------------------------------------

    private static MonitorGeometry Monitor(int left, int top, int w, int h, uint dpi, int taskbarBottomPx = 0) =>
        new(new RectPx(left, top, left + w, top + h), new RectPx(left, top, left + w, top + h - taskbarBottomPx), dpi);

    private static readonly TaskbarInfo BottomBar = new(false, TaskbarEdge.Bottom, default);

    [Theory]
    [InlineData(0, 0, 1920, 1080, 96u, 48)]
    [InlineData(-2560, 0, 2560, 1440, 120u, 60)]
    [InlineData(1920, -300, 3840, 2160, 192u, 96)]
    [InlineData(3440, 200, 1366, 768, 144u, 72)]
    public void Capsule_is_centered_on_its_own_monitor_with_the_bottom_gap(int left, int top, int w, int h, uint dpi, int taskbar)
    {
        var settings = new DockSettings();
        var m = Monitor(left, top, w, h, dpi, taskbar);
        var layout = DockGeometry.Compute(m, BottomBar, settings, new DockContent(7, 1));
        var scale = dpi / 96.0;
        Assert.InRange(Math.Abs(((layout.Bounds.Left + layout.Bounds.Right) / 2) - (left + (w / 2))), 0, 1);
        Assert.Equal(m.WorkArea.Bottom - (int)Math.Ceiling(10 * scale), layout.Bounds.Bottom);
        Assert.True(layout.Bounds.Width < m.Monitor.Width / 2);
        Assert.Equal((int)Math.Ceiling(DockGeometry.HeightDip(settings) * scale), layout.Bounds.Height);
    }

    [Fact]
    public void Width_follows_content_and_never_exceeds_the_maximum()
    {
        var settings = new DockSettings();
        var m = Monitor(0, 0, 1920, 1080, 96, 48);
        var few = DockGeometry.Compute(m, BottomBar, settings, new DockContent(3, 0));
        var many = DockGeometry.Compute(m, BottomBar, settings, new DockContent(10, 1));
        Assert.True(many.Bounds.Width > few.Bounds.Width);
        Assert.False(many.Overflow);

        var huge = DockGeometry.Compute(m, BottomBar, settings, new DockContent(200, 2));
        Assert.True(huge.Overflow);
        Assert.Equal(960, huge.Bounds.Width);
        Assert.True(huge.Bounds.Width < m.Monitor.Width);
    }

    [Fact]
    public void Narrow_monitors_keep_a_margin_on_both_sides()
    {
        var m = Monitor(0, 0, 800, 600, 96, 48);
        var layout = DockGeometry.Compute(m, BottomBar, new DockSettings(), new DockContent(100, 0));
        Assert.Equal(800 - 32, layout.Bounds.Width);
        Assert.Equal(16, layout.Bounds.Left);
    }

    [Fact]
    public void Taskbar_hidden_mode_is_applied_only_where_its_capability_is_available()
    {
        var settings = new DockSettings { Mode = DockMode.TaskbarHidden };

        var supported = DockGeometry.ResolveMode(settings, DockCapabilities.Evaluate(22000, taskbarFound: true));
        Assert.Equal(DockMode.TaskbarHidden, supported.Mode);
        Assert.Null(supported.FallbackReason);

        var olderBuild = DockGeometry.ResolveMode(settings, DockCapabilities.Evaluate(19045, taskbarFound: true));
        Assert.Equal(DockMode.Supplementary, olderBuild.Mode);
        Assert.Contains("build 22000", olderBuild.FallbackReason!);

        var noTaskbar = DockGeometry.ResolveMode(settings, DockCapabilities.Evaluate(22000, taskbarFound: false));
        Assert.Equal(DockMode.Supplementary, noTaskbar.Mode);
        Assert.NotNull(noTaskbar.FallbackReason);

        // Supplementary never depends on the taskbar capability.
        var supplementary = DockGeometry.ResolveMode(new DockSettings(), DockCapabilities.Evaluate(19045, taskbarFound: false));
        Assert.Equal((DockMode.Supplementary, (string?)null), (supplementary.Mode, supplementary.FallbackReason));
    }

    [Fact]
    public void Selecting_taskbar_hidden_mode_docks_the_dock_at_the_bottom()
    {
        var side = new DockSettings { Placement = DockPlacement.LeftCenter };
        var entered = side.WithMode(DockMode.TaskbarHidden);
        Assert.Equal(DockMode.TaskbarHidden, entered.Mode);
        Assert.Equal(DockPlacement.BottomCenter, entered.Placement);

        // Leaving the mode keeps the placement the user has chosen; the dock does not jump back.
        var left = (entered with { Placement = DockPlacement.RightCenter }).WithMode(DockMode.Supplementary);
        Assert.Equal(DockPlacement.RightCenter, left.Placement);

        // Re-selecting the mode is not a change of mode, so the placement chosen inside the mode stays.
        var inside = (entered with { Placement = DockPlacement.RightCenter }).WithMode(DockMode.TaskbarHidden);
        Assert.Equal(DockPlacement.RightCenter, inside.Placement);
    }

    [Theory]
    [InlineData(22000, true, true)]
    [InlineData(26100, true, true)]
    [InlineData(19045, true, false)]
    [InlineData(22000, false, false)]
    public void Taskbar_hidden_capability_requires_windows_11_and_a_taskbar(int build, bool taskbarFound, bool usable)
    {
        Assert.Equal(usable, DockCapabilities.Evaluate(build, taskbarFound).TaskbarHidden.IsUsable);
    }

    [Fact]
    public void TaskbarHidden_bar_hidden_by_tavi_sits_on_the_monitor_bottom_and_ignores_its_stale_rectangle()
    {
        var settings = new DockSettings { Mode = DockMode.TaskbarHidden };
        var m = Monitor(0, 0, 1920, 1080, 96, 48);
        // A hidden window keeps its last rectangle; its 48 px must not lift the dock.
        var hidden = new TaskbarInfo(true, TaskbarEdge.Bottom, default, RevealedInsetPx: 48, Visible: false);
        var layout = DockGeometry.Compute(m, hidden, settings, new DockContent(5, 0));
        Assert.Equal(1080 - 10, layout.Bounds.Bottom);
    }

    [Fact]
    public void TaskbarHidden_bar_shown_by_the_toggle_keeps_the_dock_above_the_work_area()
    {
        var settings = new DockSettings { Mode = DockMode.TaskbarHidden };
        var m = Monitor(0, 0, 1920, 1080, 96, 48);
        var shown = new TaskbarInfo(false, TaskbarEdge.Bottom, default, 0, Visible: true);
        var layout = DockGeometry.Compute(m, shown, settings, new DockContent(5, 0));
        Assert.Equal((1080 - 48) - 10, layout.Bounds.Bottom);
    }

    // The taskbar is hidden only in the taskbar-hidden mode, while the dock is visible and the user has not revealed it;
    // a hidden dock hands the taskbar back so the user is never left without Start and the tray.
    [Theory]
    [InlineData(DockMode.TaskbarHidden, false, true, true)]
    [InlineData(DockMode.TaskbarHidden, true, true, false)]
    [InlineData(DockMode.TaskbarHidden, false, false, false)]
    [InlineData(DockMode.Supplementary, false, true, false)]
    public void Taskbar_is_hidden_only_in_taskbar_hidden_mode_while_the_dock_is_visible_and_not_revealed(DockMode mode, bool shownByUser, bool dockVisible, bool expected)
    {
        Assert.Equal(expected, DockGeometry.TaskbarHiddenWanted(mode, shownByUser, dockVisible));
    }

    [Fact]
    public void Hover_banner_sits_centered_above_the_dock_with_gap_and_clamps_to_the_monitor()
    {
        var dock = new RectPx(760, 1010, 1160, 1070);
        var monitor = new RectPx(0, 0, 1920, 1080);
        var bounds = DockGeometry.HoverBannerBounds(dock, monitor, 200, 30, 1.0);
        Assert.Equal(960 - 100, bounds.Left);
        Assert.Equal(1010 - 8, bounds.Bottom);
        Assert.Equal(30, bounds.Height);

        var huge = DockGeometry.HoverBannerBounds(dock, monitor, 5000, 30, 1.0);
        Assert.Equal(16, huge.Left);
        Assert.Equal(1920 - 16, huge.Right);
    }

    [Fact]
    public void Clock_sits_centered_above_the_dock()
    {
        var dock = new RectPx(760, 1010, 1160, 1070);
        var monitor = new RectPx(0, 0, 1920, 1080);
        var bounds = DockGeometry.ClockBounds(dock, monitor, 120, 30, 1.0);
        Assert.Equal(960 - 60, bounds.Left);
        Assert.Equal(960 + 60, bounds.Right);
        Assert.Equal(1010 - 8, bounds.Bottom);
        Assert.Equal(30, bounds.Height);
    }

    [Fact]
    public void Workspace_badge_sits_at_the_left_work_area_edge_centered_on_the_dock_and_hides_when_no_room()
    {
        var dock = new RectPx(760, 1010, 1160, 1070);
        var work = new RectPx(0, 0, 1920, 1080);
        var badge = DockGeometry.WorkspaceBadgeBounds(dock, work, 140, 30, 1.0);
        Assert.NotNull(badge);
        Assert.Equal(16, badge.Value.Left);
        Assert.Equal(156, badge.Value.Right);
        Assert.Equal(1010 + 15, badge.Value.Top);

        var tightDock = new RectPx(40, 1010, 1880, 1070);
        Assert.Null(DockGeometry.WorkspaceBadgeBounds(tightDock, work, 140, 30, 1.0));
    }

    [Fact]
    public void A_revealed_auto_hidden_taskbar_lifts_the_dock_by_its_height_and_keeps_the_gap()
    {
        var settings = new DockSettings { Mode = DockMode.Supplementary, BottomGapDip = 10 };
        var monitor = new MonitorGeometry(new RectPx(0, 0, 1920, 1080), new RectPx(0, 0, 1920, 1080), 96);
        var hidden = new TaskbarInfo(true, TaskbarEdge.Bottom, new RectPx(0, 1032, 1920, 1080), 2);
        var revealed = hidden with { RevealedInsetPx = 48 };

        var atRest = DockGeometry.Compute(monitor, hidden, settings, new DockContent(5, 0));
        var lifted = DockGeometry.Compute(monitor, revealed, settings, new DockContent(5, 0));

        Assert.Equal(1080 - 2 - 10, atRest.Bounds.Bottom);
        Assert.Equal(1080 - 48 - 10, lifted.Bounds.Bottom);
        Assert.Equal(46, atRest.Bounds.Bottom - lifted.Bounds.Bottom);
    }

    [Fact]
    public void A_right_dock_is_vertical_centered_and_keeps_the_gap_from_that_edge()
    {
        var settings = new DockSettings { Placement = DockPlacement.RightCenter, BottomGapDip = 10 };
        var m = Monitor(0, 0, 1920, 1080, 96, 48);
        var layout = DockGeometry.Compute(m, BottomBar, settings, new DockContent(5, 0));

        Assert.Equal(60, layout.Bounds.Width);
        // Each vertical cell keeps the running-dot clearance, so the row is longer than the horizontal content width.
        Assert.Equal(260 + (5 * DockGeometry.RunningClearanceDip), layout.Bounds.Height);
        Assert.Equal(1920 - 10 - 60, layout.Bounds.Left);
        Assert.Equal((1080 - layout.Bounds.Height) / 2, layout.Bounds.Top);
    }

    [Fact]
    public void A_left_dock_sits_beside_the_work_area_edge_and_a_right_taskbar_stays_clear()
    {
        var left = DockGeometry.Compute(Monitor(0, 0, 1920, 1080, 96, 48), BottomBar, new DockSettings { Placement = DockPlacement.LeftCenter }, new DockContent(5, 0));
        Assert.Equal(10, left.Bounds.Left);
        Assert.Equal((1080 - left.Bounds.Height) / 2, left.Bounds.Top);

        var work = new RectPx(0, 0, 1620, 1080);
        var monitor = new MonitorGeometry(new RectPx(0, 0, 1920, 1080), work, 96);
        var rightBar = new TaskbarInfo(false, TaskbarEdge.Right, new RectPx(1620, 0, 1920, 1080));
        var dock = DockGeometry.Compute(monitor, rightBar, new DockSettings { Placement = DockPlacement.RightCenter, BottomGapDip = 10 }, new DockContent(5, 0));
        Assert.Equal(1620 - 10, dock.Bounds.Right);
    }

    [Fact]
    public void Hover_banner_opens_inward_from_a_side_dock()
    {
        var dock = new RectPx(1860, 410, 1920, 670);
        var monitor = new RectPx(0, 0, 1920, 1080);
        var banner = DockGeometry.HoverBannerBounds(dock, monitor, 200, 30, 1.0, DockPlacement.RightCenter);
        Assert.Equal(1860 - 8 - 200, banner.Left);
        Assert.Equal(410 + ((260 - 30) / 2), banner.Top);

        var leftDock = new RectPx(10, 410, 70, 670);
        var beside = DockGeometry.HoverBannerBounds(leftDock, monitor, 200, 30, 1.0, DockPlacement.LeftCenter);
        Assert.Equal(70 + 8, beside.Left);
    }

    [Fact]
    public void Workspace_badge_sits_in_the_bottom_corner_of_a_side_dock()
    {
        var work = new RectPx(0, 0, 1920, 1080);
        var left = DockGeometry.WorkspaceBadgeBounds(new RectPx(10, 410, 70, 670), work, 140, 30, 1.0, DockPlacement.LeftCenter);
        Assert.NotNull(left);
        Assert.Equal(16, left.Value.Left);
        Assert.Equal(1080 - 16 - 30, left.Value.Top);

        var right = DockGeometry.WorkspaceBadgeBounds(new RectPx(1850, 410, 1910, 670), work, 140, 30, 1.0, DockPlacement.RightCenter);
        Assert.NotNull(right);
        Assert.Equal(1920 - 16 - 140, right.Value.Left);
        Assert.Equal(1080 - 16 - 30, right.Value.Top);
    }

    [Fact]
    public void A_mirrored_workspace_badge_sits_at_the_right_work_area_edge_beside_a_bottom_dock()
    {
        var dock = new RectPx(760, 1010, 1160, 1070);
        var work = new RectPx(0, 0, 1920, 1080);
        var badge = DockGeometry.WorkspaceBadgeBounds(dock, work, 140, 30, 1.0, DockPlacement.BottomCenter, mirrored: true);
        Assert.NotNull(badge);
        Assert.Equal(1920 - 16 - 140, badge.Value.Left);
        Assert.Equal(1920 - 16, badge.Value.Right);
        Assert.Equal(1010 + 15, badge.Value.Top);

        // Room is measured from the dock to the chosen edge: a dock that reaches the right edge leaves none there,
        // while the left side of the same dock still has room.
        var wide = new RectPx(300, 1010, 1900, 1070);
        Assert.Null(DockGeometry.WorkspaceBadgeBounds(wide, work, 140, 30, 1.0, DockPlacement.BottomCenter, mirrored: true));
        Assert.NotNull(DockGeometry.WorkspaceBadgeBounds(wide, work, 140, 30, 1.0));
    }

    [Fact]
    public void A_mirrored_workspace_badge_takes_the_opposite_bottom_corner_of_a_side_dock()
    {
        var work = new RectPx(0, 0, 1920, 1080);
        var left = DockGeometry.WorkspaceBadgeBounds(new RectPx(10, 410, 70, 670), work, 140, 30, 1.0, DockPlacement.LeftCenter, mirrored: true);
        Assert.NotNull(left);
        Assert.Equal(1920 - 16 - 140, left.Value.Left);
        Assert.Equal(1080 - 16 - 30, left.Value.Top);

        var right = DockGeometry.WorkspaceBadgeBounds(new RectPx(1850, 410, 1910, 670), work, 140, 30, 1.0, DockPlacement.RightCenter, mirrored: true);
        Assert.NotNull(right);
        Assert.Equal(16, right.Value.Left);
        Assert.Equal(1080 - 16 - 30, right.Value.Top);
    }

    [Fact]
    public void A_left_taskbar_is_never_covered()
    {
        var work = new RectPx(300, 0, 1920, 1080); // taskbar occupies the left 300 px
        var m = new MonitorGeometry(new RectPx(0, 0, 1920, 1080), work, 96);
        var layout = DockGeometry.Compute(m, new TaskbarInfo(false, TaskbarEdge.Left, new RectPx(0, 0, 300, 1080)), new DockSettings(), new DockContent(60, 0));
        Assert.True(layout.Bounds.Left >= 300);
        Assert.True(layout.Bounds.Right <= 1920);
    }
}
