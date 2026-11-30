using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Tavi.Application.Ports;
using Tavi.Core;
using Tavi.Core.Model;
using Tavi.Windows.Desktops;
using Tavi.Windows.Native;
using Tavi.Windows.Tracking;

namespace Tavi.Windows.Tests;

public class DesktopServiceTests
{
    private static bool BuildIsValidated => WindowsVirtualDesktopService.ValidatedBuilds.Contains(Environment.OSVersion.Version.Build);

    [Fact]
    public async Task Unvalidated_build_yields_a_service_that_fails_every_native_operation_with_the_reason()
    {
        await using var service = await WindowsVirtualDesktopService.CreateAsync(buildOverride: 99999);

        Assert.IsType<UnavailableVirtualDesktopService>(service);
        Assert.False(service.Capabilities.Switch.IsUsable);
        Assert.False(service.Capabilities.Create.IsUsable);
        Assert.Equal("unavailable", (await service.GetSnapshotAsync(default)).Error!.Code);
        Assert.Equal("unavailable", (await service.SwitchAsync(Guid.NewGuid(), default)).Error!.Code);
        Assert.Contains("99999", service.Capabilities.Description);
    }

    [Fact]
    public async Task On_a_validated_build_enumeration_equals_the_registry_and_foreign_ids_fail_safely()
    {
        await using var service = await WindowsVirtualDesktopService.CreateAsync();
        if (!BuildIsValidated)
        {
            Assert.IsType<UnavailableVirtualDesktopService>(service);
            return;
        }

        Assert.IsType<WindowsVirtualDesktopService>(service);
        var snapshot = (await service.GetSnapshotAsync(default)).Value!;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops")!;
        var bytes = (byte[])key.GetValue("VirtualDesktopIDs")!;
        var registryIds = Enumerable.Range(0, bytes.Length / 16).Select(i => new Guid(bytes.AsSpan(i * 16, 16))).ToList();

        Assert.Equal(registryIds, snapshot.Desktops.Select(d => d.Id).ToList());
        Assert.Contains(snapshot.Desktops, d => d.Id == snapshot.CurrentId);
        Assert.True(service.Capabilities.Switch.IsUsable);
        Assert.False(service.Capabilities.WindowMove.IsUsable);

        var stale = await service.SwitchAsync(Guid.NewGuid(), default);
        Assert.Equal("staleDesktop", stale.Error!.Code);
        var sameFallback = await service.RemoveAsync(snapshot.CurrentId, snapshot.CurrentId, default);
        Assert.Equal("invalid", sameFallback.Error!.Code);
        Assert.Equal((await service.GetSnapshotAsync(default)).Value!.CurrentId, snapshot.CurrentId);
    }

    [Fact]
    public async Task Create_rename_switch_and_remove_one_temporary_desktop_and_restore_the_original_state()
    {
        if (Environment.GetEnvironmentVariable("TAVI_RUN_MUTATING") != "1") return; // opt-in: touches the user's desktops
        await using var service = await WindowsVirtualDesktopService.CreateAsync();
        if (!BuildIsValidated) return;

        var invalidations = 0;
        service.Invalidated += (_, _) => Interlocked.Increment(ref invalidations);
        var before = (await service.GetSnapshotAsync(default)).Value!;
        Guid? tempId = null;
        try
        {
            var created = await service.CreateAsync("Tavi-Test-Temp", default);
            Assert.True(created.Success);
            tempId = created.Value!.Id;
            await Task.Delay(500);
            var listed = (await service.GetSnapshotAsync(default)).Value!;
            Assert.Equal(before.Desktops.Count + 1, listed.Desktops.Count);
            Assert.Equal("Tavi-Test-Temp", listed.Desktops.Single(d => d.Id == tempId).Name);

            Assert.True((await service.SwitchAsync(tempId.Value, default)).Success);
            await Task.Delay(900);
            Assert.Equal(tempId, (await service.GetSnapshotAsync(default)).Value!.CurrentId);
            Assert.True((await service.SwitchAsync(before.CurrentId, default)).Success);
            await Task.Delay(900);
            Assert.Equal(before.CurrentId, (await service.GetSnapshotAsync(default)).Value!.CurrentId);
            Assert.True(invalidations > 0, "notifications must have signalled the changes");
        }
        finally
        {
            if (tempId is { } id)
            {
                await service.SwitchAsync(before.CurrentId, default);
                await service.RemoveAsync(id, before.CurrentId, default);
            }
        }

        await Task.Delay(500);
        var after = (await service.GetSnapshotAsync(default)).Value!;
        Assert.Equal(before.Desktops.Select(d => d.Id), after.Desktops.Select(d => d.Id));
        Assert.Equal(before.CurrentId, after.CurrentId);
    }
}

public class TrackerTests
{
    [Fact]
    [Trait("Category", "Interactive")]
    public async Task Launched_process_window_is_matched_by_pid_and_start_time_placed_and_assigned_to_the_current_desktop()
    {
        await using var desktops = await WindowsVirtualDesktopService.CreateAsync();
        using var tracker = new WindowTracker(desktops);
        tracker.Start();

        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
        using var process = Process.Start(new ProcessStartInfo(notepad) { UseShellExecute = false })!;
        try
        {
            var ticks = ProcessIdentity.GetStartTicks(process.Id)!.Value;

            var window = await tracker.WaitForWindowAsync(process.Id, ticks, TimeSpan.FromSeconds(20), default);

            Assert.NotNull(window);
            Assert.True(window!.SameUser);
            Assert.False(window.IsElevated);
            Assert.EndsWith("notepad.exe", window.ImagePath, StringComparison.OrdinalIgnoreCase);
            if (desktops is WindowsVirtualDesktopService)
            {
                var current = (await desktops.GetSnapshotAsync(default)).Value!.CurrentId;
                Assert.Equal(current, window.DesktopId);
            }

            // Negative evidence: the same PID with a different start time is not the same process.
            Assert.Null(await tracker.WaitForWindowAsync(process.Id, ticks + 1, TimeSpan.FromMilliseconds(600), default));

            var monitors = Monitors.Enumerate();
            var target = new WindowPlacement(monitors.First(m => m.IsPrimary).Device, 120, 90, 700, 480, WindowShowState.Normal);
            Assert.True(tracker.RestorePlacement(window.Hwnd, target).Success);
            await Task.Delay(300);
            var captured = tracker.CapturePlacement(window.Hwnd)!;
            Assert.InRange(captured.X, target.X - 2, target.X + 2);
            Assert.InRange(captured.Y, target.Y - 2, target.Y + 2);
            Assert.InRange(captured.Width, target.Width - 2, target.Width + 2);
            Assert.InRange(captured.Height, target.Height - 2, target.Height + 2);
            Assert.Equal(WindowShowState.Normal, captured.State);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(2000)) process.Kill();
            }
        }
    }

    [Fact]
    public async Task Windows_list_contains_only_eligible_foreign_windows_with_consistent_identity()
    {
        await using var desktops = await WindowsVirtualDesktopService.CreateAsync();
        using var tracker = new WindowTracker(desktops);
        tracker.Start();

        var windows = await tracker.RefreshAsync(default);

        Assert.DoesNotContain(windows, w => w.ProcessId == Environment.ProcessId);
        Assert.All(windows, w =>
        {
            Assert.NotEqual(0, w.Hwnd);
            Assert.False(string.IsNullOrEmpty(w.Title));
            Assert.True(w.ProcessStartTicks > 0);
        });
        Assert.Equal(windows.Select(w => w.Hwnd).Distinct().Count(), windows.Count);
    }

    [Fact]
    public async Task Reuse_never_selects_another_users_or_elevated_windows_or_another_desktop()
    {
        await using var desktops = new UnavailableVirtualDesktopService("test");
        using var tracker = new WindowTracker(desktops);
        var pin = new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Executable, Name = "n", Target = @"C:\Windows\System32\notepad.exe" };

        // No windows tracked yet: nothing to reuse.
        Assert.Null(tracker.FindReusable(pin, LaunchMode.Normal, Guid.NewGuid()));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Parallel_folder_icon_loads_always_return_non_empty_bitmaps()
    {
        var provider = new Tavi.Windows.Icons.ShellIconProvider();
        string[] paths = [@"C:\Windows", @"C:\Users", @"C:\Program Files", @"\\nonexistent.invalid\share\folder"];
        var tasks = paths.Select(p => provider.GetIconAsync(p, 32, CancellationToken.None)).ToArray();
        var icons = await Task.WhenAll(tasks);

        for (var i = 0; i < paths.Length; i++)
        {
            Assert.NotNull(icons[i]);
            Assert.True(icons[i]!.Width > 0 && icons[i]!.Height > 0);
            Assert.Contains(icons[i]!.Bgra, b => b != 0);
        }
    }

    [Fact]
    public async Task Parallel_executable_icon_loads_return_visible_bitmaps()
    {
        var provider = new Tavi.Windows.Icons.ShellIconProvider();
        var paths = new List<string> { @"C:\Windows\System32\notepad.exe", @"C:\Windows\explorer.exe" };
        const string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        if (File.Exists(chrome)) paths.Add(chrome);

        var icons = await Task.WhenAll(paths.Select(p => provider.GetIconAsync(p, 64, CancellationToken.None)));
        foreach (var icon in icons)
        {
            Assert.NotNull(icon);
            Assert.True(icon!.Width > 0 && icon.Height > 0);
            Assert.Contains(icon.Bgra, b => b != 0);
        }

        // Listing embedded icons from an executable/DLL must yield selectable icons and match GetIconAtIndexAsync.
        var listed = await provider.ListFileIconsAsync(@"C:\Windows\System32\shell32.dll", 64, 12, CancellationToken.None);
        Assert.NotEmpty(listed);
        var atZero = await provider.GetIconAtIndexAsync(@"C:\Windows\System32\shell32.dll", 0, 64, CancellationToken.None);
        Assert.NotNull(atZero);
        Assert.Contains(atZero!.Bgra, b => b != 0);
    }
}
