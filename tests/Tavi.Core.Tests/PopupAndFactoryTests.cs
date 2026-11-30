using Tavi.Core.Geometry;
using Tavi.Core.Model;
using Tavi.Core.Validation;

namespace Tavi.Core.Tests;

public class PopupGeometryTests
{
    private static readonly RectPx Work = new(0, 0, 1920, 1032);

    [Fact]
    public void Popup_is_centered_above_the_anchor_with_the_gap()
    {
        var anchor = new RectPx(900, 960, 948, 1008);

        var popup = PopupGeometry.Compute(anchor, 400, 300, Work, 8);

        Assert.Equal(new RectPx(724, 652, 1124, 952), popup);
    }

    [Fact]
    public void Popup_is_clamped_horizontally_at_both_edges_and_on_secondary_monitor_origins()
    {
        var left = PopupGeometry.Compute(new RectPx(10, 960, 58, 1008), 400, 300, Work, 8);
        var right = PopupGeometry.Compute(new RectPx(1870, 960, 1918, 1008), 400, 300, Work, 8);
        var secondary = PopupGeometry.Compute(new RectPx(-1900, 960, -1852, 1008), 400, 300, new RectPx(-1920, 0, 0, 1032), 8);

        Assert.Equal(0, left.Left);
        Assert.Equal(1920, right.Right);
        Assert.Equal(-1920, secondary.Left);
    }

    [Fact]
    public void Popup_opens_below_when_there_is_no_room_above()
    {
        var anchor = new RectPx(900, 20, 948, 68);

        var popup = PopupGeometry.Compute(anchor, 400, 300, Work, 8);

        Assert.Equal(76, popup.Top);
    }

    [Fact]
    public void Popup_anchored_to_the_dock_is_centered_on_the_dock_not_on_the_opening_icon()
    {
        var dock = new RectPx(560, 940, 1360, 1010);

        var popup = PopupGeometry.Compute(dock, 400, 300, Work, 8);

        Assert.Equal(960, popup.Left + (popup.Width / 2));
        Assert.Equal(932, popup.Bottom);
    }

    [Fact]
    public void Hover_bridge_spans_icon_and_popup_without_reaching_neighbouring_icons()
    {
        var icon = new RectPx(1200, 950, 1248, 998);
        var popup = new RectPx(760, 640, 1160, 932);

        var bridge = PopupGeometry.HoverBridge(icon, popup);

        Assert.Equal(new RectPx(760, 932, 1248, 950), bridge);
        Assert.Equal(new RectPx(760, 998, 1248, 1010), PopupGeometry.HoverBridge(icon, new RectPx(760, 1010, 1160, 1300)));
    }

    [Fact]
    public void Oversized_popup_is_limited_to_the_work_area()
    {
        var popup = PopupGeometry.Compute(new RectPx(900, 960, 948, 1008), 5000, 5000, Work, 8);

        Assert.Equal(Work, popup);
        Assert.Equal(952, PopupGeometry.MaxHeightAbove(new RectPx(900, 960, 948, 1008), Work, 8));
    }

    [Fact]
    public void Popup_opens_inward_from_a_side_dock_and_stays_centered_on_it()
    {
        var rightDock = new RectPx(1860, 390, 1920, 690);
        var toTheLeft = PopupGeometry.Compute(rightDock, 400, 300, Work, 8, PopupSide.Left);
        Assert.Equal(1860 - 8 - 400, toTheLeft.Left);
        Assert.Equal(390 + 150 - 150, toTheLeft.Top);

        var leftDock = new RectPx(0, 390, 60, 690);
        var toTheRight = PopupGeometry.Compute(leftDock, 400, 300, Work, 8, PopupSide.Right);
        Assert.Equal(60 + 8, toTheRight.Left);
        Assert.Equal(390, toTheRight.Top);

        var icon = new RectPx(1860, 500, 1920, 548);
        var bridge = PopupGeometry.HoverBridge(icon, toTheLeft);
        Assert.Equal(toTheLeft.Right, bridge.Left);
        Assert.Equal(icon.Left, bridge.Right);
    }
}

public class PreviewGeometryTests
{
    private static readonly RectPx Work = new(0, 0, 1920, 1032);

    [Fact]
    public void Small_window_is_previewed_at_its_own_size_and_centered_in_the_work_area()
    {
        var layout = PreviewGeometry.Compute(800, 500, Work, 12);

        Assert.Equal(new RectPx(12, 12, 812, 512), layout.Content);
        Assert.Equal(824, layout.Window.Width);
        Assert.Equal(1920, layout.Window.Left + layout.Window.Right);
        Assert.Equal(1032, layout.Window.Top + layout.Window.Bottom);
    }

    [Fact]
    public void Large_window_is_reduced_to_the_maximum_fraction_and_keeps_its_aspect_ratio()
    {
        var layout = PreviewGeometry.Compute(3840, 2160, Work, 12);

        Assert.True(layout.Window.Width <= Work.Width * PreviewGeometry.MaxFraction + 1);
        Assert.True(layout.Window.Height <= Work.Height * PreviewGeometry.MaxFraction + 1);
        Assert.InRange((double)layout.Content.Width / layout.Content.Height, 16.0 / 9 - 0.01, 16.0 / 9 + 0.01);
    }

    [Fact]
    public void Preview_is_centered_on_a_work_area_that_does_not_start_at_the_origin()
    {
        var secondary = new RectPx(-1920, 0, 0, 1032);

        var layout = PreviewGeometry.Compute(1000, 600, secondary, 8);

        Assert.Equal(-1920, layout.Window.Left + layout.Window.Right);
    }
}

public class PinFactoryTests
{
    [Theory]
    [InlineData(@"C:\Tools\app.exe", false, ItemKind.Executable, "app")]
    [InlineData(@"\\srv\share\tool.exe", false, ItemKind.Executable, "tool")]
    [InlineData(@"C:\Users\x\Desktop\Link.lnk", false, ItemKind.Shortcut, "Link")]
    [InlineData(@"C:\s\run.ps1", false, ItemKind.Script, "run")]
    [InlineData(@"C:\s\box.rdp", false, ItemKind.Rdp, "box")]
    [InlineData(@"C:\docs\readme.txt", false, ItemKind.File, "readme")]
    [InlineData(@"C:\Projects\Alpha\", true, ItemKind.Folder, "Alpha")]
    [InlineData(@"\\srv\share", true, ItemKind.Folder, "share")]
    [InlineData(@"D:\", true, ItemKind.Folder, "D:")]
    public void Kind_and_name_follow_the_dropped_item(string path, bool directory, ItemKind kind, string name)
    {
        var pin = PinFactory.FromPath(path, directory);

        Assert.Equal((kind, name), (pin.Kind, pin.Name));
        Assert.True(ConfigValidator.ValidatePin(pin).IsValid, string.Join("; ", ConfigValidator.ValidatePin(pin).Issues.Select(i => i.Message)));
        Assert.Equal(ReviewState.Trusted, pin.ReviewState);
        Assert.False(pin.AutoStart);
    }

    [Fact]
    public void Unicode_names_and_spaces_are_kept()
    {
        var pin = PinFactory.FromPath(@"C:\Prüfung Ünïcode\Bericht 2026.pdf", false);

        Assert.Equal("Bericht 2026", pin.Name);
        Assert.Equal(@"C:\Prüfung Ünïcode\Bericht 2026.pdf", pin.Target);
    }

    [Fact]
    public void Url_pin_uses_the_host_as_name_and_group_starts_empty()
    {
        Assert.Equal("example.org", PinFactory.FromUrl("https://example.org/path?q=1").Name);
        Assert.Empty(PinFactory.NewGroup("g").Children!);
    }
}
