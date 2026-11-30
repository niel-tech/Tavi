using System.Runtime.InteropServices;
using System.Text.Json;
using Tavi.Application.Ports;
using Tavi.Core;
using Tavi.Core.Model;
using Tavi.Windows.Launching;
using Tavi.Windows.Native;
using Tavi.Windows.Shell;

namespace Tavi.Windows.Tests;

internal sealed class FakePrompt(Func<CredentialPromptRequest, CredentialLease?> answer) : ICredentialPrompt
{
    public List<CredentialPromptRequest> Requests { get; } = [];

    public Task<CredentialLease?> PromptAsync(CredentialPromptRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(answer(request));
    }
}

public class LaunchTests
{
    private static string TestTarget => Path.Combine(AppContext.BaseDirectory, "Tavi.TestTarget.exe");

    private static Pin Exe(string target, params string[] args) => new()
    {
        Id = Guid.NewGuid(), Kind = ItemKind.Executable, Name = "target", Target = target, Arguments = args,
    };

    private static async Task<JsonElement> ReadReportAsync(string path)
    {
        for (var i = 0; i < 100 && !File.Exists(path); i++) await Task.Delay(100);
        for (var i = 0; i < 50; i++)
        {
            try
            {
                return JsonDocument.Parse(await File.ReadAllTextAsync(path)).RootElement.Clone();
            }
            catch (IOException)
            {
                await Task.Delay(100);
            }
            catch (JsonException)
            {
                await Task.Delay(100);
            }
        }

        throw new TimeoutException("The test target did not write its report.");
    }

    [Fact]
    public async Task Normal_launch_starts_the_process_with_exact_arguments_and_the_callers_identity()
    {
        Assert.True(File.Exists(TestTarget), "TestTarget missing next to the test assembly");
        var report = Path.Combine(Path.GetTempPath(), "tavi-report-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var launcher = new WindowsLaunchService(new FakePrompt(_ => null));
            // Arguments that need MSVC quoting: spaces, quotes, trailing backslash, empty string.
            string[] args = ["--report", report, "plain", "with space", "a\"quote", @"trail\", ""];

            var result = await launcher.LaunchAsync(new LaunchRequest(Exe(TestTarget, args)), default);
            var json = await ReadReportAsync(report);

            Assert.Equal(LaunchOutcome.Started, result.Outcome);
            Assert.NotNull(result.ProcessId);
            Assert.NotNull(result.ProcessStartTicks);
            Assert.Equal(System.Security.Principal.WindowsIdentity.GetCurrent().Name, json.GetProperty("user").GetString());
            Assert.False(json.GetProperty("isElevated").GetBoolean());
            Assert.Equal(["plain", "with space", "a\"quote", @"trail\", ""], json.GetProperty("commandLineArguments").EnumerateArray().Select(e => e.GetString()!).ToArray());
            Assert.Equal(Path.GetDirectoryName(TestTarget)!.TrimEnd('\\'), json.GetProperty("workingDirectory").GetString()!.TrimEnd('\\'), ignoreCase: true);
        }
        finally
        {
            File.Delete(report);
        }
    }

    [Fact]
    public async Task Missing_target_is_reported_without_throwing()
    {
        var launcher = new WindowsLaunchService(new FakePrompt(_ => null));

        var result = await launcher.LaunchAsync(new LaunchRequest(Exe(@"C:\Definitely\Not\There\app.exe")), default);

        Assert.False(result.IsSuccess);
        Assert.Equal(LaunchErrorCode.PathNotFound, result.Error);
    }

    [Fact]
    public async Task Unreviewed_imported_entry_is_never_executed()
    {
        var launcher = new WindowsLaunchService(new FakePrompt(_ => null));
        var pin = Exe(TestTarget) with { ReviewState = ReviewState.NeedsReview };

        var result = await launcher.LaunchAsync(new LaunchRequest(pin), default);

        Assert.Equal(LaunchErrorCode.NotReviewed, result.Error);
    }

    [Fact]
    public async Task Association_mode_other_than_normal_is_refused_before_any_native_call()
    {
        var launcher = new WindowsLaunchService(new FakePrompt(_ => null));
        var folder = new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Folder, Name = "f", Target = @"C:\Windows", LaunchMode = LaunchMode.Elevated };

        var result = await launcher.LaunchAsync(new LaunchRequest(folder), default);

        Assert.Equal(LaunchOutcome.Unsupported, result.Outcome);
    }

    [Fact]
    public async Task Cancelled_credential_prompt_launches_nothing_and_reports_cancelled()
    {
        var prompt = new FakePrompt(_ => null);
        var launcher = new WindowsLaunchService(prompt);
        var pin = Exe(TestTarget) with { LaunchMode = LaunchMode.OtherUser, UsernameHint = @"CONTOSO\tester" };

        var result = await launcher.LaunchAsync(new LaunchRequest(pin), default);

        Assert.Equal(LaunchOutcome.Cancelled, result.Outcome);
        Assert.Equal(@"CONTOSO\tester", prompt.Requests.Single().UsernameHint);
    }

    [Fact]
    public async Task Cancelled_elevated_identity_prompt_launches_nothing()
    {
        var prompt = new FakePrompt(_ => null);
        var launcher = new WindowsLaunchService(prompt);
        var pin = Exe(TestTarget) with { LaunchMode = LaunchMode.OtherUserElevated, UsernameHint = @"CONTOSO\tester" };

        var result = await launcher.LaunchAsync(new LaunchRequest(pin), default);

        Assert.Equal(LaunchOutcome.Cancelled, result.Outcome);
        Assert.Equal(@"CONTOSO\tester", prompt.Requests.Single().UsernameHint);
    }

    [Fact]
    public void Elevated_helper_uses_powershell_literals_and_carries_no_secret()
    {
        var script = ElevatedIdentityLaunch.BuildScript(@"D:\Work Dir", @"C:\Apps\Config Explorer.exe", ["a b", "'; calc", ""]);
        Assert.Contains("$i.FileName='C:\\Apps\\Config Explorer.exe';", script, StringComparison.Ordinal);
        Assert.Contains("$i.Arguments='\"a b\" \"''; calc\" \"\"';", script, StringComparison.Ordinal);
        Assert.Contains("$i.WorkingDirectory='D:\\Work Dir';", script, StringComparison.Ordinal);
        Assert.Contains("$i.Verb='runas'", script, StringComparison.Ordinal);
        Assert.Contains("exit $e.NativeErrorCode", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Start-Process", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ExecutionPolicy", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('\n', script);
        Assert.Throws<ArgumentException>(() => ElevatedIdentityLaunch.BuildScript(null, "notepad.exe", []));

        // CreateProcessWithLogonW accepts at most 1024 characters; a typical UNC program must fit with room to spare.
        var unc = ElevatedIdentityLaunch.PowerShellCommandLine(
            @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", @"\\server\share\build", @"\\server\share\build\ArchiveTwo.ConfigExplorer.exe", []);
        Assert.True(unc.Length < 700, $"Command line is {unc.Length} characters.");

        var line = ElevatedIdentityLaunch.PowerShellCommandLine(
            @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", @"D:\Work Dir", @"C:\Apps\Config Explorer.exe", ["a b"]);
        var argv = NativeMethods.CommandLineToArgvW(line, out var count);
        try
        {
            Assert.NotEqual(0, argv);
            var args = new string[count];
            for (var i = 0; i < count; i++)
                args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!;
            Assert.Equal(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", args[0]);
            Assert.Equal(6, count);
            Assert.Equal(["-NoLogo", "-NoProfile", "-NonInteractive", "-Command"], args[1..5]);
            Assert.Equal(ElevatedIdentityLaunch.BuildScript(@"D:\Work Dir", @"C:\Apps\Config Explorer.exe", ["a b"]), args[5]);
            Assert.DoesNotContain("password", line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ExecutionPolicy", line, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (argv != 0) NativeMethods.LocalFree(argv);
        }
    }

    [Fact]
    public void Open_dialog_keeps_a_shortcut_instead_of_resolving_it()
    {
        uint options = 0;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { options = ShellOpenFileDialog.OptionsAfterPolicy(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        Assert.Null(error);
        Assert.Equal(0x100000u, options & 0x100000u);
    }

    [Fact]
    public void Elevated_helper_refuses_a_relative_target_without_starting_it()
    {
        Assert.Null(ElevatedIdentityLaunch.TryRun([]));
        Assert.Equal(87, ElevatedIdentityLaunch.TryRun(["--tavi-elevated-launch"]));
        Assert.Equal(87, ElevatedIdentityLaunch.Run(@"C:\Windows", "notepad.exe", []));
        Assert.Equal(87, ElevatedIdentityLaunch.Run("relative", @"C:\Windows\notepad.exe", []));
    }

    [Fact]
    public async Task Invalid_credentials_are_reported_as_a_typed_error_and_the_secret_does_not_leak()
    {
        // A synthetic account that cannot exist: the OS rejects it, so no real credential is involved.
        var secret = "tavi-not-a-real-password-" + Guid.NewGuid().ToString("N");
        var prompt = new FakePrompt(_ => new CredentialLease(@".\TaviNoSuchUser" + Guid.NewGuid().ToString("N")[..6], secret.ToCharArray()));
        var launcher = new WindowsLaunchService(prompt);
        var pin = Exe(TestTarget) with { LaunchMode = LaunchMode.OtherUser };

        var result = await launcher.LaunchAsync(new LaunchRequest(pin), default);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Error, new[] { LaunchErrorCode.InvalidCredentials, LaunchErrorCode.SecondaryLogonUnavailable });
        Assert.DoesNotContain(secret, result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, System.Text.Json.JsonSerializer.Serialize(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lease_zeroes_the_password_on_dispose()
    {
        var buffer = "secret".ToCharArray();
        var lease = new CredentialLease("u", buffer);

        lease.Dispose();

        Assert.All(buffer, c => Assert.Equal('\0', c));
        Assert.True(lease.Password.IsEmpty);
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData(@"CORP\alice", "CORP", "alice")]
    [InlineData("alice@corp.example", null, "alice@corp.example")]
    [InlineData("alice", ".", "alice")]
    public void Account_names_are_split_for_the_logon_api(string account, string? domain, string user)
    {
        WindowsLaunchService.SplitAccount(account, out var d, out var u);

        Assert.Equal((domain, user), (d, u));
    }
}
