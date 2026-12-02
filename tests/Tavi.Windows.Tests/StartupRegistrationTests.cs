using System.Diagnostics;
using System.Runtime.InteropServices;
using Tavi.Application.Ports;
using Tavi.Windows.Launching;
using Tavi.Windows.Startup;

namespace Tavi.Windows.Tests;

public sealed class StartupRegistrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tavi-startup-" + Guid.NewGuid().ToString("N"));
    private string Folder => Path.Combine(_root, "Startup");
    private string Shortcut => Path.Combine(Folder, "Tavi.lnk");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    /// <summary>A stand-in for an installed Tavi.exe: the service validates the path and file name, never runs the file.</summary>
    private string Install(string directory)
    {
        var path = Path.Combine(_root, directory, "Tavi.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0]);
        return path;
    }

    private StartupRegistrationService ServiceFor(string executable) => new(Folder, executable);

    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task Without_a_shortcut_the_state_is_absent_even_when_the_folder_does_not_exist()
    {
        var service = ServiceFor(Install("a"));

        Assert.Equal(StartupRegistrationState.Absent, (await service.GetStatusAsync(Ct)).State);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task Enable_writes_one_shortcut_that_starts_the_executable_with_the_autostart_argument()
    {
        var exe = Install("a");
        var service = ServiceFor(exe);

        var result = await service.EnableAsync(Ct);

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(StartupRegistrationState.Registered, (await service.GetStatusAsync(Ct)).State);
        // Only the finished shortcut remains; the temporary file is gone.
        Assert.Equal(["Tavi.lnk"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName));
        var resolved = await ShortcutResolver.ResolveAsync(Shortcut, Ct);
        Assert.True(resolved.Success);
        Assert.Equal(exe, resolved.Value!.Target, ignoreCase: true);
        Assert.Equal(["--autostart"], resolved.Value.Arguments);
        Assert.Equal(Path.GetDirectoryName(exe), resolved.Value.WorkingDirectory, ignoreCase: true);
    }

    [Fact]
    public async Task Enable_again_leaves_the_existing_shortcut_untouched()
    {
        var service = ServiceFor(Install("a"));
        await service.EnableAsync(Ct);
        var written = File.GetLastWriteTimeUtc(Shortcut);
        await Task.Delay(50);

        Assert.True((await service.EnableAsync(Ct)).Success);

        Assert.Equal(written, File.GetLastWriteTimeUtc(Shortcut));
    }

    [Fact]
    public async Task Disable_removes_its_own_shortcut_and_is_harmless_when_there_is_none()
    {
        var service = ServiceFor(Install("a"));
        Assert.True((await service.DisableAsync(Ct)).Success);
        await service.EnableAsync(Ct);

        Assert.True((await service.DisableAsync(Ct)).Success);

        Assert.False(File.Exists(Shortcut));
        Assert.Equal(StartupRegistrationState.Absent, (await service.GetStatusAsync(Ct)).State);
    }

    [Fact]
    public async Task A_file_that_is_not_a_shortcut_is_a_conflict_and_stays_untouched()
    {
        var service = ServiceFor(Install("a"));
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Shortcut, "mine");

        Assert.Equal(StartupRegistrationState.Conflict, (await service.GetStatusAsync(Ct)).State);
        Assert.Equal("conflict", (await service.EnableAsync(Ct)).Error?.Code);
        Assert.Equal("conflict", (await service.RepairAsync(Ct)).Error?.Code);
        Assert.Equal("conflict", (await service.DisableAsync(Ct)).Error?.Code);
        Assert.Equal("mine", File.ReadAllText(Shortcut));
    }

    [Fact]
    public async Task A_shortcut_made_by_someone_else_is_a_conflict_even_when_it_points_at_tavi()
    {
        var exe = Install("a");
        var service = ServiceFor(exe);
        Directory.CreateDirectory(Folder);
        await Task.Run(() => CreateForeignShortcut(Shortcut, exe));
        var before = File.ReadAllBytes(Shortcut);

        Assert.Equal(StartupRegistrationState.Conflict, (await service.GetStatusAsync(Ct)).State);
        Assert.Equal("conflict", (await service.DisableAsync(Ct)).Error?.Code);
        Assert.Equal("conflict", (await service.EnableAsync(Ct)).Error?.Code);
        Assert.Equal(before, File.ReadAllBytes(Shortcut));
    }

    [Fact]
    public async Task A_moved_executable_makes_the_entry_repairable_and_only_an_explicit_repair_changes_it()
    {
        var oldExe = Install("old");
        await ServiceFor(oldExe).EnableAsync(Ct);
        var newExe = Install("new");
        var moved = ServiceFor(newExe);

        Assert.Equal(StartupRegistrationState.Repairable, (await moved.GetStatusAsync(Ct)).State);
        Assert.Equal("repairNeeded", (await moved.EnableAsync(Ct)).Error?.Code);
        Assert.Equal(StartupRegistrationState.Repairable, (await moved.GetStatusAsync(Ct)).State);

        Assert.True((await moved.RepairAsync(Ct)).Success);

        Assert.Equal(StartupRegistrationState.Registered, (await moved.GetStatusAsync(Ct)).State);
        var resolved = await ShortcutResolver.ResolveAsync(Shortcut, Ct);
        Assert.Equal(newExe, resolved.Value!.Target, ignoreCase: true);
    }

    [Fact]
    public async Task A_removed_executable_makes_the_entry_repairable()
    {
        var exe = Install("a");
        var service = ServiceFor(exe);
        await service.EnableAsync(Ct);
        File.Delete(exe);

        Assert.Equal(StartupRegistrationState.Repairable, (await service.GetStatusAsync(Ct)).State);
    }

    [Fact]
    public async Task Repair_without_an_entry_is_refused_and_creates_nothing()
    {
        var service = ServiceFor(Install("a"));

        Assert.Equal("notRepairable", (await service.RepairAsync(Ct)).Error?.Code);
        Assert.False(File.Exists(Shortcut));
    }

    [Fact]
    public async Task Disable_removes_a_repairable_entry_too()
    {
        await ServiceFor(Install("old")).EnableAsync(Ct);
        var service = ServiceFor(Install("new"));

        Assert.True((await service.DisableAsync(Ct)).Success);

        Assert.False(File.Exists(Shortcut));
    }

    [Theory]
    [InlineData("dotnet.exe")]
    [InlineData("Tavi.cmd")]
    [InlineData("tavi-renamed.exe")]
    public async Task Only_a_file_named_tavi_exe_is_registered(string fileName)
    {
        var path = Path.Combine(_root, "other", fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0]);
        var service = ServiceFor(path);

        Assert.False(service.Availability.IsUsable);
        Assert.Equal("unavailable", (await service.EnableAsync(Ct)).Error?.Code);
        Assert.False(File.Exists(Shortcut));
    }

    [Theory]
    [InlineData(@"\\server\share\Tavi.exe")]
    [InlineData(@"Tavi.exe")]
    [InlineData("")]
    public async Task Network_relative_and_unknown_paths_are_never_registered(string path)
    {
        var service = ServiceFor(path);

        Assert.False(service.Availability.IsUsable);
        Assert.Equal("unavailable", (await service.EnableAsync(Ct)).Error?.Code);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task A_missing_executable_file_is_not_registered()
    {
        var service = ServiceFor(Path.Combine(_root, "missing", "Tavi.exe"));

        Assert.False(service.Availability.IsUsable);
        Assert.Equal("unavailable", (await service.EnableAsync(Ct)).Error?.Code);
    }

    [Fact]
    public async Task An_existing_entry_can_still_be_switched_off_when_registering_is_unavailable()
    {
        await ServiceFor(Install("a")).EnableAsync(Ct);
        var unavailable = ServiceFor(Path.Combine(_root, "gone", "Tavi.exe"));

        Assert.True((await unavailable.DisableAsync(Ct)).Success);
        Assert.False(File.Exists(Shortcut));
    }

    [Theory]
    [InlineData(true, "--autostart")]
    [InlineData(true, "--other", "--autostart")]
    [InlineData(false)]
    [InlineData(false, "--Autostart")]
    [InlineData(false, "--autostart=1")]
    public void Autostart_launch_is_recognized_by_the_exact_argument(bool expected, params string[] args)
    {
        Assert.Equal(expected, StartupRegistrationService.IsAutostartLaunch(args));
    }

    /// <summary>
    /// Touches the real Startup folder of the current user for a moment: creates and removes Tavi.lnk with a stand-in
    /// executable, and does nothing when a Tavi.lnk already exists there. It does not prove a start at sign-in.
    /// </summary>
    [Fact]
    [Trait("Category", "Interactive")]
    public async Task The_real_startup_folder_gets_and_loses_the_shortcut()
    {
        var real = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        var path = Path.Combine(real, "Tavi.lnk");
        if (File.Exists(path)) return;
        var service = new StartupRegistrationService(real, Install("real"));
        try
        {
            Assert.True((await service.EnableAsync(Ct)).Success);
            Assert.Equal(StartupRegistrationState.Registered, (await service.GetStatusAsync(Ct)).State);
        }
        finally
        {
            await service.DisableAsync(Ct);
        }

        Assert.False(File.Exists(path));
    }

    /// <summary>A valid shell link without Tavi's marker, as a user or another tool would create it.</summary>
    private static void CreateForeignShortcut(string path, string target)
    {
        var thread = new Thread(() =>
        {
            var link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
            try
            {
                var shellLink = (IShellLinkW)link;
                Marshal.ThrowExceptionForHR(shellLink.SetPath(target));
                Marshal.ThrowExceptionForHR(shellLink.SetArguments("--autostart"));
                Marshal.ThrowExceptionForHR(shellLink.SetDescription("my own shortcut"));
                Marshal.ThrowExceptionForHR(((IPersistFileCom)link).Save(path, false));
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }
}

public class ShellReadinessTests
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(10);

    [Fact]
    public async Task The_start_waits_for_the_shell_and_then_keeps_the_settle_time()
    {
        var polls = 0;
        var clock = Stopwatch.StartNew();

        var found = await ShellReadiness.WaitAsync(() => ++polls >= 4, TimeSpan.FromMilliseconds(120), TimeSpan.FromSeconds(10), Poll, TimeProvider.System, CancellationToken.None);

        Assert.True(found);
        Assert.Equal(4, polls);
        Assert.True(clock.ElapsedMilliseconds >= 100, $"returned after {clock.ElapsedMilliseconds} ms, before the settle time");
    }

    [Fact]
    public async Task A_shell_that_never_appears_does_not_block_the_start_beyond_the_limit()
    {
        var found = await ShellReadiness.WaitAsync(() => false, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(150), Poll, TimeProvider.System, CancellationToken.None);

        Assert.False(found);
    }

    [Fact]
    public async Task Waiting_can_be_cancelled()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ShellReadiness.WaitAsync(() => false, TimeSpan.Zero, TimeSpan.FromSeconds(30), Poll, TimeProvider.System, cts.Token));
    }
}
