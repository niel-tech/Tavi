using Microsoft.Extensions.Time.Testing;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Tavi.Core;
using Tavi.Core.Model;

namespace Tavi.Application.Tests;

internal sealed class Harness : IDisposable
{
    public readonly FakeDesktops Desktops;
    public readonly FakeLauncher Launcher = new();
    public readonly FakeWindows Windows = new();
    public readonly MemoryStore Store = new();
    public readonly FakeTimeProvider Time = new();
    public readonly WorkspaceCoordinator Coordinator;

    public Harness(Func<FakeDesktops, TaviConfig>? config = null, int desktopCount = 2)
    {
        Desktops = new FakeDesktops(desktopCount);
        Store.Initial = config?.Invoke(Desktops) ?? new TaviConfig();
        Coordinator = new WorkspaceCoordinator(Store, Desktops, Launcher, Windows, Time);
    }

    public AppState State => Coordinator.State;

    public async Task InitAsync()
    {
        var init = Coordinator.InitializeAsync(CancellationToken.None);
        await PumpAsync(init);
    }

    /// <summary>Awaits a task while advancing the fake clock, so debounce and poll delays elapse deterministically.</summary>
    public async Task PumpAsync(Task task)
    {
        for (var i = 0; i < 3000 && !task.IsCompleted; i++)
        {
            Time.Advance(TimeSpan.FromMilliseconds(50));
            await Task.Delay(1);
        }

        await task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    public Task SettleAsync() => PumpAsync(Coordinator.RefreshAsync(CancellationToken.None));

    public async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 3000 && !condition(); i++)
        {
            Time.Advance(TimeSpan.FromMilliseconds(50));
            await Task.Delay(1);
        }

        Assert.True(condition(), "condition not reached");
    }

    public void Dispose() => Coordinator.Dispose();
}

public class CoordinatorTests
{
    [Fact]
    public async Task Initialize_marks_workspace_of_current_desktop_active_and_starts_window_tracking()
    {
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id), T.Ws("B", d.Desktops[1].Id)]));
        await h.InitAsync();

        Assert.Equal("A", h.State.ActiveWorkspace!.Name);
        Assert.True(h.Windows.Started);
        Assert.Empty(h.State.OrphanedWorkspaceIds);
    }

    [Fact]
    public async Task Workspace_bound_to_missing_desktop_is_orphaned_but_kept()
    {
        var ghost = Guid.NewGuid();
        using var h = new Harness(_ => T.Config([T.Ws("Ghost", ghost)]));
        await h.InitAsync();

        Assert.Single(h.State.OrphanedWorkspaceIds);
        Assert.Null(h.State.ActiveWorkspace);
        Assert.Single(h.State.Config.Workspaces);
    }

    [Fact]
    public async Task Unavailable_desktop_service_degrades_to_global_only()
    {
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id)], [T.Exe()]));
        h.Desktops.Unavailable = true;
        await h.InitAsync();

        Assert.Null(h.State.Desktops);
        Assert.Null(h.State.ActiveWorkspaceId);
        Assert.Single(h.State.Config.GlobalPins);
        Assert.NotNull(h.State.Notice);
    }

    [Fact]
    public async Task Bind_rejects_stale_guid_and_desktop_already_bound_elsewhere()
    {
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id), T.Ws("B")]));
        await h.InitAsync();
        var b = h.State.Config.Workspaces[1];

        var stale = await h.Coordinator.BindWorkspaceAsync(b.Id, Guid.NewGuid(), default);
        var taken = await h.Coordinator.BindWorkspaceAsync(b.Id, h.Desktops.Desktops[0].Id, default);
        var ok = await h.Coordinator.BindWorkspaceAsync(b.Id, h.Desktops.Desktops[1].Id, default);

        Assert.Equal("staleDesktop", stale.Error!.Code);
        Assert.Equal("alreadyBound", taken.Error!.Code);
        Assert.True(ok.Success);
        Assert.Equal(h.Desktops.Desktops[1].Id, h.State.Config.Workspaces[1].NativeDesktopId);
    }

    [Fact]
    public async Task Switch_reports_unbound_stale_and_unsupported_without_touching_windows()
    {
        var ghost = Guid.NewGuid();
        using var h = new Harness(_ => T.Config([T.Ws("Unbound"), T.Ws("Ghost", ghost)]));
        await h.InitAsync();
        var (unbound, stale) = (h.State.Config.Workspaces[0], h.State.Config.Workspaces[1]);

        Assert.Equal("unbound", (await h.Coordinator.SwitchToWorkspaceAsync(unbound.Id, default)).Error!.Code);
        Assert.Equal("staleDesktop", (await RunPumped(h, h.Coordinator.SwitchToWorkspaceAsync(stale.Id, default))).Error!.Code);
        Assert.Empty(h.Desktops.Switched);
    }

    [Fact]
    public async Task Switch_changes_desktop_and_returns_after_the_change_was_observed()
    {
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id), T.Ws("B", d.Desktops[1].Id)]));
        await h.InitAsync();

        var result = await RunPumped(h, h.Coordinator.SwitchToWorkspaceAsync(h.State.Config.Workspaces[1].Id, default));

        Assert.True(result.Success);
        Assert.Equal("B", h.State.ActiveWorkspace!.Name);
        Assert.Equal([h.Desktops.Desktops[1].Id], h.Desktops.Switched);
    }

    [Fact]
    public async Task Switch_is_refused_when_capability_is_not_available()
    {
        using var h = new Harness(d => T.Config([T.Ws("B", d.Desktops[1].Id)]));
        h.Desktops.Capabilities = VirtualDesktopCapabilities.None("Build not validated.");
        await h.InitAsync();

        var result = await h.Coordinator.SwitchToWorkspaceAsync(h.State.Config.Workspaces[0].Id, default);

        Assert.Equal("unsupported", result.Error!.Code);
        Assert.Empty(h.Desktops.Switched);
    }

    [Fact]
    public async Task Event_storm_is_coalesced_into_few_snapshot_reads()
    {
        using var h = new Harness();
        await h.InitAsync();
        var baseline = h.Desktops.SnapshotCalls;
        var gate = new TaskCompletionSource();
        h.Desktops.SnapshotGate = () => gate.Task;

        h.Desktops.Raise();
        await h.WaitUntilAsync(() => h.Desktops.SnapshotCalls > baseline);
        for (var i = 0; i < 200; i++) h.Desktops.Raise();
        h.Desktops.SnapshotGate = null;
        gate.SetResult();
        await h.SettleAsync();

        Assert.InRange(h.Desktops.SnapshotCalls - baseline, 2, 4);
    }

    [Fact]
    public async Task External_switch_cancels_running_startup_and_launches_no_further_entries()
    {
        Pin first = T.Exe("one", autoStart: true), second = T.Exe("two", autoStart: true);
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id, false, first, second)]));
        await h.InitAsync();
        var release = new TaskCompletionSource();
        h.Launcher.Handler = async (_, _) =>
        {
            await release.Task;
            return new LaunchResult(LaunchOutcome.Started, ProcessId: 1);
        };

        var start = h.Coordinator.StartWorkspaceAsync(h.State.Config.Workspaces[0].Id, null, default);
        await h.WaitUntilAsync(() => h.Launcher.Requests.Count == 1);
        h.Desktops.Current = h.Desktops.Desktops[1].Id; // the user switches in Task View
        h.Desktops.Raise();
        await h.SettleAsync();
        release.SetResult();
        var results = (await h.PumpAndGet(start)).Value!;

        Assert.Single(h.Launcher.Requests);
        Assert.False(results[0].Skipped);
        Assert.True(results[1].Skipped);
        Assert.Equal(LaunchOutcome.Cancelled, results[1].Result.Outcome);
    }

    [Fact]
    public async Task Startup_launches_only_AutoStart_leaves_including_group_children_in_order()
    {
        Pin a = T.Exe("a", autoStart: true), b = T.Exe("b"), c = T.Exe("c", autoStart: true);
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id, false, a, b, T.Group("g", c))]));
        await h.InitAsync();

        var result = await h.PumpAndGet(h.Coordinator.StartWorkspaceAsync(h.State.Config.Workspaces[0].Id, null, default));

        Assert.Equal(["a", "c"], h.Launcher.Requests.Select(r => r.Pin.Name));
        Assert.All(result.Value!, r => Assert.True(r.Result.IsSuccess));
        Assert.False(h.State.Startup!.IsRunning);
    }

    [Fact]
    public async Task Startup_switches_to_the_bound_desktop_first_and_failures_do_not_stop_the_sequence()
    {
        Pin a = T.Exe("a", autoStart: true), b = T.Exe("b", autoStart: true);
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id), T.Ws("B", d.Desktops[1].Id, false, a, b)]));
        await h.InitAsync();
        h.Launcher.Handler = (r, _) => Task.FromResult(r.Pin.Name == "a"
            ? new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.PathNotFound, Message: "missing")
            : new LaunchResult(LaunchOutcome.Started, ProcessId: 5));

        var result = await h.PumpAndGet(h.Coordinator.StartWorkspaceAsync(h.State.Config.Workspaces[1].Id, null, default));

        Assert.Equal([h.Desktops.Desktops[1].Id], h.Desktops.Switched);
        Assert.Equal(2, h.Launcher.Requests.Count);
        Assert.False(result.Value![0].Result.IsSuccess);
        Assert.True(result.Value![1].Result.IsSuccess);
    }

    [Fact]
    public async Task AutoStart_on_first_activation_runs_once_per_session()
    {
        Pin a = T.Exe("a", autoStart: true);
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id), T.Ws("B", d.Desktops[1].Id, true, a)]));
        await h.InitAsync();

        for (var i = 0; i < 2; i++)
        {
            h.Desktops.Current = h.Desktops.Desktops[1].Id; h.Desktops.Raise(); await h.SettleAsync();
            await h.WaitUntilAsync(() => h.Launcher.Requests.Count == 1 && h.State.Startup is { IsRunning: false });
            h.Desktops.Current = h.Desktops.Desktops[0].Id; h.Desktops.Raise(); await h.SettleAsync();
        }

        Assert.Single(h.Launcher.Requests);
    }

    [Fact]
    public async Task Removing_a_native_desktop_requires_confirmation_keeps_the_workspace_and_unbinds_it()
    {
        using var h = new Harness(d => T.Config([T.Ws("B", d.Desktops[1].Id)]));
        await h.InitAsync();
        var id = h.State.Config.Workspaces[0].Id;

        var unconfirmed = await h.Coordinator.RemoveNativeDesktopAsync(id, false, default);
        var confirmed = await h.Coordinator.RemoveNativeDesktopAsync(id, true, default);

        Assert.Equal("confirmationRequired", unconfirmed.Error!.Code);
        Assert.True(confirmed.Success);
        Assert.Single(h.Desktops.Removed);
        Assert.Null(h.State.Config.Workspaces[0].NativeDesktopId);
        Assert.Single(h.State.Config.Workspaces);
    }

    [Fact]
    public async Task The_last_desktop_cannot_be_removed()
    {
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id)]), desktopCount: 1);
        await h.InitAsync();

        var result = await h.Coordinator.RemoveNativeDesktopAsync(h.State.Config.Workspaces[0].Id, true, default);

        Assert.Equal("lastDesktop", result.Error!.Code);
        Assert.Empty(h.Desktops.Removed);
    }

    [Fact]
    public async Task Removing_a_workspace_touches_neither_desktops_nor_windows()
    {
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id)]));
        await h.InitAsync();

        var result = await h.Coordinator.RemoveWorkspaceAsync(h.State.Config.Workspaces[0].Id, default);

        Assert.True(result.Success);
        Assert.Empty(h.Desktops.Removed);
        Assert.Empty(h.Desktops.Moved);
        Assert.Equal(2, h.Desktops.Desktops.Count);
    }

    [Fact]
    public async Task Creating_a_desktop_binds_it_and_does_not_switch()
    {
        using var h = new Harness(_ => T.Config([T.Ws("New")]));
        await h.InitAsync();

        var result = await h.Coordinator.CreateDesktopForWorkspaceAsync(h.State.Config.Workspaces[0].Id, default);

        Assert.True(result.Success);
        Assert.Equal(3, h.Desktops.Desktops.Count);
        Assert.Equal(h.Desktops.Desktops[2].Id, h.State.Config.Workspaces[0].NativeDesktopId);
        Assert.Empty(h.Desktops.Switched);
    }

    [Fact]
    public async Task Failed_save_publishes_nothing_and_keeps_the_new_desktop_when_binding_fails()
    {
        using var h = new Harness(_ => T.Config([T.Ws("New")]));
        await h.InitAsync();
        h.Store.SaveResult = Result.Fail("io", "disk full");

        var result = await h.Coordinator.CreateDesktopForWorkspaceAsync(h.State.Config.Workspaces[0].Id, default);

        Assert.False(result.Success);
        Assert.Null(h.State.Config.Workspaces[0].NativeDesktopId);
        Assert.Empty(h.Desktops.Removed);
        Assert.Equal(3, h.Desktops.Desktops.Count);
    }

    [Fact]
    public async Task Config_edits_are_refused_while_recovery_is_pending()
    {
        using var h = new Harness();
        h.Store.Status = ConfigLoadStatus.NeedsRecovery;
        await h.InitAsync();

        var result = await h.Coordinator.CreateWorkspaceAsync("X", default);

        Assert.False(result.Success);
        Assert.Equal("notWritable", result.Error!.Code);
        Assert.Empty(h.Store.Saved);
    }

    [Fact]
    public async Task Placement_is_restored_when_a_matched_window_is_found_and_moved_if_on_another_desktop()
    {
        var placement = new WindowPlacement(null, 10, 10, 800, 600, WindowShowState.Normal);
        var pin = T.Exe("p") with { Placement = placement };
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id, false, pin)]));
        await h.InitAsync();
        h.Windows.WindowToFind = new TrackedWindow(42, 101, 1, @"C:\Tools\app.exe", "t", h.Desktops.Desktops[1].Id, false, true, false);

        var result = await h.Coordinator.LaunchPinAsync(pin, null, newInstance: false, default);

        Assert.Equal(PlacementStatus.Restored, result.Placement);
        Assert.Equal([(42, h.Desktops.Desktops[0].Id)], h.Desktops.Moved.Select(m => ((int)m.Hwnd, m.Desktop)));
        Assert.Single(h.Windows.Restored);
    }

    [Fact]
    public async Task Placement_is_reported_unverified_when_no_window_is_matched_or_windows_refuses()
    {
        var pin = T.Exe("p") with { Placement = new WindowPlacement(null, 0, 0, 100, 100, WindowShowState.Normal) };
        using var h = new Harness(d => T.Config([T.Ws("A", d.Desktops[0].Id, false, pin)]));
        await h.InitAsync();

        var none = await h.Coordinator.LaunchPinAsync(pin, null, newInstance: false, default);
        h.Windows.WindowToFind = new TrackedWindow(7, 101, 1, null, "t", null, false, true, true);
        h.Windows.RestoreResult = Result.Fail("accessDenied", "Elevated window.");
        var refused = await h.Coordinator.LaunchPinAsync(pin, null, newInstance: false, default);

        Assert.Equal((LaunchOutcome.Unverified, PlacementStatus.Unverified), (none.Outcome, none.Placement));
        Assert.Equal((LaunchOutcome.Unverified, PlacementStatus.Unverified), (refused.Outcome, refused.Placement));
        Assert.True(none.IsSuccess);
    }

    [Fact]
    public async Task A_normal_start_activates_an_existing_window_instead_of_launching()
    {
        var pin = T.Exe("p");
        using var h = new Harness();
        await h.InitAsync();
        h.Windows.Reusable = new TrackedWindow(9, 55, 1, @"C:\Tools\app.exe", "t", null, false, true, false);

        var result = await h.Coordinator.LaunchPinAsync(pin, null, newInstance: false, default);

        Assert.Equal(LaunchOutcome.Activated, result.Outcome);
        Assert.Empty(h.Launcher.Requests);
        Assert.Equal<nint>([9], h.Windows.Activated);
    }

    [Fact]
    public async Task A_new_instance_start_launches_even_when_a_window_is_open()
    {
        var pin = T.Exe("p");
        using var h = new Harness();
        await h.InitAsync();
        h.Windows.Reusable = new TrackedWindow(9, 55, 1, @"C:\Tools\app.exe", "t", null, false, true, false);

        var result = await h.Coordinator.LaunchPinAsync(pin, null, newInstance: true, default);

        Assert.Equal(LaunchOutcome.Started, result.Outcome);
        Assert.Single(h.Launcher.Requests);
        Assert.Empty(h.Windows.Activated);
    }

    [Fact]
    public async Task An_open_window_on_another_desktop_is_activated_there_instead_of_started_again()
    {
        Pin pin = T.Exe("p");
        using var h = new Harness(d => T.Config([T.Ws("B", d.Desktops[1].Id)]));
        await h.InitAsync();
        h.Windows.Reusable = new TrackedWindow(9, 55, 1, pin.Target, "t", h.Desktops.Desktops[1].Id, false, true, false);

        var result = await h.Coordinator.LaunchPinAsync(pin, null, newInstance: false, default);

        Assert.Equal(LaunchOutcome.Activated, result.Outcome);
        Assert.Empty(h.Launcher.Requests);
        Assert.Equal(h.Desktops.Desktops[1].Id, h.Desktops.Current);
        Assert.Equal(h.State.Config.Workspaces[0].Id, h.State.ActiveWorkspaceId);
        Assert.Equal<nint>([9], h.Windows.Activated);
    }

    [Fact]
    public async Task Elevated_and_other_user_starts_activate_a_matching_non_normal_window_and_never_a_normal_one()
    {
        var pin = T.Exe("p", mode: LaunchMode.OtherUserElevated);
        using var h = new Harness();
        await h.InitAsync();
        // A normal same-user window must not be reused for an other-user/elevated pin.
        h.Windows.Reusable = new TrackedWindow(9, 55, 1, @"C:\Tools\app.exe", "t", h.Desktops.Current, false, SameUser: true, IsElevated: false);

        var started = await h.Coordinator.LaunchPinAsync(pin, null, newInstance: false, default);
        Assert.Equal(LaunchOutcome.Started, started.Outcome);
        Assert.Single(h.Launcher.Requests);
        Assert.Empty(h.Windows.Activated);

        // An open window outside the normal context is activated instead of starting a second instance.
        h.Windows.Reusable = new TrackedWindow(10, 56, 1, @"C:\Tools\app.exe", "t", h.Desktops.Current, false, SameUser: false, IsElevated: true);
        var activated = await h.Coordinator.LaunchPinAsync(pin, null, newInstance: false, default);
        Assert.Equal(LaunchOutcome.Activated, activated.Outcome);
        Assert.Single(h.Launcher.Requests);
        Assert.Equal<nint>([10], h.Windows.Activated);
    }

    [Fact]
    public async Task Elevated_reuse_reports_foreground_denied_instead_of_starting_a_duplicate_when_uipi_blocks_activation()
    {
        var pin = T.Exe("p", mode: LaunchMode.OtherUserElevated);
        using var h = new Harness();
        await h.InitAsync();
        h.Windows.Reusable = new TrackedWindow(10, 56, 1, @"C:\Tools\app.exe", "t", h.Desktops.Current, false, SameUser: false, IsElevated: true);
        h.Windows.ActivateResult = Result.Fail("foregroundDenied", "Windows did not allow bringing the window to the front.");

        var result = await h.Coordinator.LaunchPinAsync(pin, null, newInstance: false, default);
        Assert.Equal(LaunchOutcome.Failed, result.Outcome);
        Assert.Equal(LaunchErrorCode.ForegroundDenied, result.Error);
        Assert.Empty(h.Launcher.Requests);
    }

    [Theory]
    [InlineData(LaunchMode.Normal, true, false, true)]
    [InlineData(LaunchMode.Normal, true, true, false)]
    [InlineData(LaunchMode.Normal, false, true, false)]
    [InlineData(LaunchMode.Elevated, true, false, false)]
    [InlineData(LaunchMode.Elevated, false, true, true)]
    [InlineData(LaunchMode.OtherUser, true, false, false)]
    [InlineData(LaunchMode.OtherUser, false, false, true)]
    [InlineData(LaunchMode.OtherUserElevated, true, false, false)]
    [InlineData(LaunchMode.OtherUserElevated, false, true, true)]
    [InlineData(LaunchMode.NetworkOnly, true, false, false)]
    [InlineData(LaunchMode.NetworkOnly, false, true, false)]
    public void Context_matching_keeps_normal_and_elevated_or_foreign_windows_separate(LaunchMode mode, bool sameUser, bool elevated, bool expected)
    {
        var w = new TrackedWindow(1, 1, 1, @"C:\Tools\app.exe", "t", null, false, sameUser, elevated);
        Assert.Equal(expected, RunningMatcher.MatchesContext(w, mode));
    }

    [Fact]
    public async Task Capture_placement_stores_the_window_bounds_on_the_pin()
    {
        var pin = T.Exe("p");
        using var h = new Harness(_ => T.Config(global: [pin]));
        await h.InitAsync();
        h.Windows.Captured = new WindowPlacement("\\\\.\\DISPLAY1", 5, 6, 700, 500, WindowShowState.Maximized);

        var result = await h.Coordinator.CapturePlacementAsync(pin.Id, 1, default);

        Assert.True(result.Success);
        Assert.Equal(h.Windows.Captured, h.State.Config.GlobalPins[0].Placement);
    }

    private static async Task<T2> RunPumped<T2>(Harness h, Task<T2> task)
    {
        await h.PumpAsync(task);
        return await task;
    }
}

internal static class HarnessExtensions
{
    public static async Task<T2> PumpAndGet<T2>(this Harness h, Task<T2> task)
    {
        await h.PumpAsync(task);
        return await task;
    }
}
