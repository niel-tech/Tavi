using System.Diagnostics;
using Tavi.Windows.Dock;

namespace Tavi.Windows.Tests;

public sealed class TaskbarRecoveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "tavi-test-" + Guid.NewGuid().ToString("N"));
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);
    private string Marker => Path.Combine(_directory, "taskbar-state.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class FakeTaskbar : ITaskbarControl
    {
        public List<bool> AutoHideValues { get; } = [];
        public int Shown { get; private set; }
        public Action? OnSetAutoHide { get; init; }

        public void SetAutoHide(bool autoHide)
        {
            OnSetAutoHide?.Invoke();
            AutoHideValues.Add(autoHide);
        }

        public void ShowBars() => Shown++;
    }

    [Fact]
    public void Restore_switches_auto_hide_off_shows_the_bars_and_removes_the_marker()
    {
        Assert.True(TaskbarRecovery.WriteMarker(Marker));
        var taskbar = new FakeTaskbar();

        Assert.True(TaskbarRecovery.Restore(Marker, taskbar));

        Assert.Equal([false], taskbar.AutoHideValues);
        Assert.Equal(1, taskbar.Shown);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void Restore_without_a_marker_changes_nothing()
    {
        var taskbar = new FakeTaskbar();

        Assert.False(TaskbarRecovery.Restore(Marker, taskbar));

        Assert.Empty(taskbar.AutoHideValues);
        Assert.Equal(0, taskbar.Shown);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"autoHideBefore\":true}")]
    public void Restore_ignores_the_marker_content_so_unreadable_and_older_markers_also_switch_auto_hide_off(string content)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Marker, content);
        var taskbar = new FakeTaskbar();

        Assert.True(TaskbarRecovery.Restore(Marker, taskbar));

        Assert.Equal([false], taskbar.AutoHideValues);
        Assert.Equal(1, taskbar.Shown);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task The_watchdog_restores_only_after_the_watched_process_has_ended()
    {
        TaskbarRecovery.WriteMarker(Marker);
        using var watched = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 > nul") { UseShellExecute = false, CreateNoWindow = true })!;
        var exitedAtRestore = false;
        var taskbar = new FakeTaskbar { OnSetAutoHide = () => exitedAtRestore = watched.HasExited };

        var run = Task.Run(() => TaskbarWatchdog.Run(watched.Id, watched.StartTime.ToUniversalTime().Ticks, Marker, taskbar, Poll));

        await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(exitedAtRestore);
        Assert.Equal([false], taskbar.AutoHideValues);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task The_watchdog_treats_a_recycled_process_id_as_ended()
    {
        TaskbarRecovery.WriteMarker(Marker);
        using var self = Process.GetCurrentProcess();
        var taskbar = new FakeTaskbar();

        // The test process keeps running; a start time that does not match must not make the watchdog wait for it.
        var run = Task.Run(() => TaskbarWatchdog.Run(self.Id, self.StartTime.ToUniversalTime().Ticks + 1, Marker, taskbar, Poll));

        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([false], taskbar.AutoHideValues);
    }

    [Fact]
    public async Task The_watchdog_restores_at_once_when_the_process_is_already_gone()
    {
        TaskbarRecovery.WriteMarker(Marker);
        var taskbar = new FakeTaskbar();

        var run = Task.Run(() => TaskbarWatchdog.Run(int.MaxValue, 0, Marker, taskbar, Poll));

        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([false], taskbar.AutoHideValues);
    }

    [Fact]
    public async Task The_watchdog_ends_without_restoring_when_the_marker_disappears_while_tavi_runs()
    {
        TaskbarRecovery.WriteMarker(Marker);
        using var self = Process.GetCurrentProcess();
        var taskbar = new FakeTaskbar();

        var run = Task.Run(() => TaskbarWatchdog.Run(self.Id, self.StartTime.ToUniversalTime().Ticks, Marker, taskbar, Poll));
        await Task.Delay(200);
        Assert.False(run.IsCompleted);
        File.Delete(Marker);

        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(taskbar.AutoHideValues);
        Assert.Equal(0, taskbar.Shown);
    }

    [Fact]
    public void The_watchdog_switches_are_recognized_only_as_the_first_argument_and_validate_their_parameters()
    {
        Assert.Null(TaskbarWatchdog.TryRun([]));
        Assert.Null(TaskbarWatchdog.TryRun(["--other", TaskbarWatchdog.Switch]));
        Assert.NotEqual(0, TaskbarWatchdog.TryRun([TaskbarWatchdog.Switch]));
        Assert.NotEqual(0, TaskbarWatchdog.TryRun([TaskbarWatchdog.Switch, "x", "0", Marker]));
        Assert.NotEqual(0, TaskbarWatchdog.TryRun([TaskbarWatchdog.LaunchSwitch]));
        Assert.NotEqual(0, TaskbarWatchdog.TryRun([TaskbarWatchdog.LaunchSwitch, "-1", "0", Marker]));
    }

    /// <summary>
    /// Changes the real auto-hide setting and puts the original back in <c>finally</c>. The taskbar flickers once; run it
    /// only on a machine where that is acceptable. It confirms that ABM_SETSTATE with the taskbar window handle works.
    /// </summary>
    [Fact]
    [Trait("Category", "Interactive")]
    public void The_shell_control_toggles_auto_hide_and_restores_the_original_value()
    {
        var control = ShellTaskbarControl.Instance;
        var original = ShellTaskbarControl.ReadAutoHide();
        var originalState = ShellTaskbarControl.ReadState();
        try
        {
            control.SetAutoHide(!original);
            Assert.Equal(!original, ShellTaskbarControl.ReadAutoHide());
        }
        finally
        {
            control.SetAutoHide(original);
        }

        Assert.Equal(original, ShellTaskbarControl.ReadAutoHide());
        Assert.Equal(originalState, ShellTaskbarControl.ReadState());
    }
}
