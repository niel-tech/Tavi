using Tavi.Core;
using Tavi.Core.Geometry;
using Tavi.Core.Launch;
using Tavi.Core.Model;

namespace Tavi.Core.Tests;

public class PlacementMathTests
{
    private static MonitorInfoPx Mon(string device, int left, int top, int w, int h, uint dpi, int taskbarBottom = 48, bool primary = false) =>
        new(device, new MonitorGeometry(new RectPx(left, top, left + w, top + h), new RectPx(left, top, left + w, top + h - taskbarBottom), dpi), primary);

    [Theory]
    [InlineData(96u)]
    [InlineData(144u)]
    [InlineData(192u)]
    public void Capture_then_resolve_returns_the_same_rectangle_at_any_dpi_and_monitor_origin(uint dpi)
    {
        var monitor = Mon(@"\\.\DISPLAY2", -2560, 200, 2560, 1440, dpi);
        var rect = new RectPx(-2200, 300, -2200 + (int)(1000 * dpi / 96.0), 300 + (int)(600 * dpi / 96.0));

        var stored = PlacementMath.Capture(rect, WindowShowState.Normal, monitor);
        var resolved = PlacementMath.Resolve(stored, [Mon(@"\\.\DISPLAY1", 0, 0, 1920, 1080, 96, primary: true), monitor])!.Value;

        Assert.False(resolved.MonitorMissing);
        Assert.Equal(rect, resolved.Rect);
        Assert.Equal(1000, stored.Width);
    }

    [Fact]
    public void Missing_monitor_falls_back_to_primary_and_clamps_into_its_work_area()
    {
        var placement = new WindowPlacement(@"\\.\DISPLAY9", 5000, 4000, 3000, 2000, WindowShowState.Normal);
        var primary = Mon(@"\\.\DISPLAY1", 0, 0, 1920, 1080, 96, primary: true);

        var (rect, missing) = PlacementMath.Resolve(placement, [primary])!.Value;

        Assert.True(missing);
        Assert.True(rect.Left >= primary.Geometry.WorkArea.Left && rect.Right <= primary.Geometry.WorkArea.Right);
        Assert.True(rect.Top >= primary.Geometry.WorkArea.Top && rect.Bottom <= primary.Geometry.WorkArea.Bottom);
    }

    [Fact]
    public void Negative_coordinates_and_taskbar_on_the_work_area_are_respected()
    {
        var left = Mon(@"\\.\DISPLAY2", -1920, 0, 1920, 1080, 96);
        var placement = new WindowPlacement(@"\\.\DISPLAY2", -50, 5000, 800, 600, WindowShowState.Normal);

        var (rect, _) = PlacementMath.Resolve(placement, [Mon("p", 0, 0, 1920, 1080, 96, primary: true), left])!.Value;

        Assert.Equal(-1920, rect.Left);
        Assert.Equal(left.Geometry.WorkArea.Bottom, rect.Bottom);
    }

    [Fact]
    public void Monitor_for_picks_the_largest_overlap_and_otherwise_the_primary()
    {
        var a = Mon("a", 0, 0, 1000, 1000, 96, primary: true);
        var b = Mon("b", 1000, 0, 1000, 1000, 96);

        Assert.Equal("b", PlacementMath.MonitorFor(new RectPx(900, 0, 1800, 500), [a, b]).Device);
        Assert.Equal("a", PlacementMath.MonitorFor(new RectPx(9000, 9000, 9100, 9100), [b, a]).Device);
    }

    [Fact]
    public void Resolve_without_monitors_returns_null()
    {
        Assert.Null(PlacementMath.Resolve(new WindowPlacement(null, 0, 0, 10, 10, WindowShowState.Normal), []));
    }
}

public class LaunchErrorTests
{
    [Theory]
    [InlineData(2, LaunchOutcome.Failed, LaunchErrorCode.PathNotFound)]
    [InlineData(5, LaunchOutcome.Denied, LaunchErrorCode.AccessDenied)]
    [InlineData(740, LaunchOutcome.Denied, LaunchErrorCode.ElevationRequired)]
    [InlineData(1219, LaunchOutcome.Denied, LaunchErrorCode.CredentialConflict)]
    [InlineData(1223, LaunchOutcome.Cancelled, LaunchErrorCode.Cancelled)]
    [InlineData(1326, LaunchOutcome.Denied, LaunchErrorCode.InvalidCredentials)]
    [InlineData(1385, LaunchOutcome.Denied, LaunchErrorCode.PolicyDenied)]
    [InlineData(1243, LaunchOutcome.Unsupported, LaunchErrorCode.SecondaryLogonUnavailable)]
    [InlineData(4551, LaunchOutcome.Denied, LaunchErrorCode.PolicyDenied)]
    [InlineData(99999, LaunchOutcome.Failed, LaunchErrorCode.Unknown)]
    public void Win32_errors_map_to_typed_outcomes_and_keep_the_native_number(int error, LaunchOutcome outcome, LaunchErrorCode code)
    {
        var result = LaunchErrors.FromWin32(error);

        Assert.Equal((outcome, code, error), (result.Outcome, result.Error, result.NativeError!.Value));
        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData(unchecked((int)0x80070057), 87, LaunchErrorCode.InvalidPlan)]
    [InlineData(unchecked((int)0x800704C7), 1223, LaunchErrorCode.Cancelled)]
    public void Win32_hresults_are_reduced_to_the_win32_code(int hresult, int expected, LaunchErrorCode code)
    {
        var result = LaunchErrors.FromWin32(hresult);
        Assert.Equal((code, expected), (result.Error, result.NativeError!.Value));
    }
}
