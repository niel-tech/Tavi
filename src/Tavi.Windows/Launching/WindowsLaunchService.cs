using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tavi.Application.Ports;
using Tavi.Core;
using Tavi.Core.Launch;
using Tavi.Core.Model;
using Tavi.Windows.Native;

namespace Tavi.Windows.Launching;

/// <summary>
/// Executes launch plans (docs/05). Routes: CreateProcess for normal runs, ShellExecuteEx for associations and the
/// documented UAC consent ("runas"), CreateProcessWithLogonW for another identity or network-only credentials.
/// Administrator rights for another account start Windows PowerShell from System32 under that account. Its one-line
/// script only requests UAC for the target, because that account may be unable to read Tavi's own file. Tavi never
/// elevates itself, never stores or logs a secret, and never puts a password on a command line.
/// A process id proves that a process was created, nothing more: network-only runs are reported as
/// <see cref="LaunchOutcome.Unverified"/> because Windows validates those credentials only on first network access.
/// </summary>
public sealed class WindowsLaunchService : ILaunchService
{
    private const uint SeeMaskNoCloseProcess = 0x40, SeeMaskNoUi = 0x400, SeeMaskNoAsync = 0x100;
    private const uint LogonWithProfile = 0x1, LogonNetCredentialsOnly = 0x2, CreateUnicodeEnvironment = 0x400, CreateNoWindow = 0x08000000;
    private const int StartfUseShowWindow = 0x1;
    private const int MaxLogonCommandLine = 1024;

    private readonly ICredentialPrompt _credentials;
    private readonly LaunchPlannerContext _context;
    private readonly ILogger _log;

    public WindowsLaunchService(ICredentialPrompt credentials, ILogger? logger = null, LaunchPlannerContext? context = null)
    {
        _credentials = credentials;
        _log = logger ?? NullLogger.Instance;
        _context = context ?? new LaunchPlannerContext(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"));
    }

    public async Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken)
    {
        var planned = LaunchPlanner.Build(request.Pin, request.ModeOverride, _context);
        if (!planned.Success) return FromPlanError(planned.Error!);
        var plan = planned.Value!;

        if (plan.Route == LaunchRoute.ResolveShortcut)
        {
            var resolved = await ResolveShortcutPlanAsync(request, plan, cancellationToken).ConfigureAwait(false);
            if (!resolved.Success) return resolved.Error!.Code == "plan" ? new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.InvalidPlan, Message: resolved.Error.Message) : Failure(resolved.Error);
            plan = resolved.Value!;
        }

        _log.LogInformation("Launch planned (route {Route}, mode {Mode}, target {TargetKind}, working directory {WorkingDirectoryKind}, arguments {ArgumentCount})",
            plan.Route, plan.Mode, PathClassifier.Classify(plan.FileName), PathClassifier.Classify(plan.WorkingDirectory), plan.Arguments.Count);
        LaunchResult result;
        try
        {
            result = plan.Route switch
            {
                LaunchRoute.Process => await RunOffThreadAsync(() => StartProcess(plan), cancellationToken).ConfigureAwait(false),
                LaunchRoute.ShellOpen => await RunOffThreadAsync(() => ShellExecute(plan, runAs: false), cancellationToken).ConfigureAwait(false),
                LaunchRoute.ShellRunAs => await RunOffThreadAsync(() => ShellExecute(plan, runAs: true), cancellationToken).ConfigureAwait(false),
                LaunchRoute.LogonWithProfile or LaunchRoute.LogonNetworkOnly or LaunchRoute.LogonElevated => await LaunchWithIdentityAsync(plan, cancellationToken).ConfigureAwait(false),
                _ => new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.InvalidPlan, Message: "Unsupported route."),
            };
        }
        catch (OperationCanceledException)
        {
            result = new LaunchResult(LaunchOutcome.Cancelled, LaunchErrorCode.Cancelled, Message: "Cancelled.");
        }

        _log.LogInformation("Launch finished (route {Route}, outcome {Outcome}, error {Error}, native {Native})", plan.Route, result.Outcome, result.Error, result.NativeError);
        return result;
    }

    private static LaunchResult FromPlanError(ErrorInfo error) => error.Code switch
    {
        PlanErrors.NotReviewed => new LaunchResult(LaunchOutcome.Denied, LaunchErrorCode.NotReviewed, Message: error.Message),
        PlanErrors.UnsupportedMode => new LaunchResult(LaunchOutcome.Unsupported, LaunchErrorCode.InvalidPlan, Message: error.Message),
        _ => new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.InvalidPlan, Message: error.Message),
    };

    private static LaunchResult Failure(ErrorInfo error) =>
        new(LaunchOutcome.Failed, error.NativeError is { } n && n != 0 ? LaunchErrors.FromWin32(n).Error : LaunchErrorCode.PathNotFound, NativeError: error.NativeError, Message: error.Message);

    /// <summary>
    /// A shortcut that must run elevated or as another identity is resolved first and then planned again as an explicit
    /// executable, so the same mode rules, review state and validation apply to the resolved target.
    /// </summary>
    private async Task<Result<LaunchPlan>> ResolveShortcutPlanAsync(LaunchRequest request, LaunchPlan plan, CancellationToken ct)
    {
        Result<ResolvedShortcut> resolved;
        try
        {
            resolved = await ShortcutResolver.ResolveAsync(plan.FileName, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Result<LaunchPlan>.Fail("timeout", "Reading the shortcut took too long.");
        }

        if (!resolved.Success) return Result<LaunchPlan>.Fail(resolved.Error!);
        var target = resolved.Value!;
        var executable = request.Pin with
        {
            Kind = ItemKind.Executable,
            Target = target.Target,
            Arguments = target.Arguments,
            WorkingDirectory = target.WorkingDirectory ?? request.Pin.WorkingDirectory,
        };
        var replanned = LaunchPlanner.Build(executable, plan.Mode, _context);
        return replanned.Success ? replanned : Result<LaunchPlan>.Fail("plan", replanned.Error!.Message);
    }

    private static Task<LaunchResult> RunOffThreadAsync(Func<LaunchResult> work, CancellationToken cancellationToken) =>
        // Shell and process APIs can block on slow shares; they run on the pool and the caller stays responsive. The
        // native call itself cannot be cancelled, so cancellation abandons the wait, not a half-finished launch.
        Task.Run(work, CancellationToken.None).WaitAsync(cancellationToken);

    // ---- routes -----------------------------------------------------------------------------------------------------

    private static LaunchResult StartProcess(LaunchPlan plan)
    {
        var info = new ProcessStartInfo(plan.FileName) { UseShellExecute = false, WorkingDirectory = plan.WorkingDirectory ?? "" };
        foreach (var argument in plan.Arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info);
            if (process is null) return new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.Unknown, Message: "Windows did not return a process.");
            var ticks = NativeMethods.GetProcessTimes(process.Handle, out var creation, out _, out _, out _) ? creation.Value : (long?)null;
            return new LaunchResult(LaunchOutcome.Started, ProcessId: process.Id, ProcessStartTicks: ticks);
        }
        catch (Win32Exception ex)
        {
            return LaunchErrors.FromWin32(ex.NativeErrorCode);
        }
        catch (InvalidOperationException ex)
        {
            return new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.InvalidPlan, Message: ex.Message);
        }
    }

    private static LaunchResult ShellExecute(LaunchPlan plan, bool runAs)
    {
        var info = new ShellExecuteInfo
        {
            Size = Marshal.SizeOf<ShellExecuteInfo>(),
            // NO_UI: error dialogs would block this thread; failures are reported through the result instead. The UAC
            // consent prompt is not affected by this flag.
            Mask = SeeMaskNoCloseProcess | SeeMaskNoUi | SeeMaskNoAsync,
            Verb = runAs ? "runas" : null,
            File = plan.FileName,
            Parameters = plan.Arguments.Count > 0 ? plan.Parameters : null,
            Directory = plan.WorkingDirectory,
            Show = NativeMethods.SwShowNormal,
        };

        if (!NativeMethods.ShellExecuteExW(ref info)) return LaunchErrors.FromWin32(NativeMethods.Win32Error);
        return ResultFromProcessHandle(info.Process, LaunchOutcome.Started);
    }

    private static LaunchResult ResultFromProcessHandle(nint handle, LaunchOutcome outcome)
    {
        if (handle == 0) return new LaunchResult(outcome, Message: "Started; no process handle was returned, so its window cannot be tracked.");
        try
        {
            var pid = NativeMethods.GetProcessId(handle);
            long? ticks = NativeMethods.GetProcessTimes(handle, out var creation, out _, out _, out _) ? creation.Value : null;
            return new LaunchResult(outcome, ProcessId: pid > 0 ? pid : null, ProcessStartTicks: ticks);
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    private async Task<LaunchResult> LaunchWithIdentityAsync(LaunchPlan plan, CancellationToken ct)
    {
        var networkOnly = plan.Route == LaunchRoute.LogonNetworkOnly;
        var elevated = plan.Route == LaunchRoute.LogonElevated;
        var prompt = new CredentialPromptRequest(
            plan.UsernameHint,
            "Tavi",
            networkOnly
                ? $"Network credentials for \"{plan.DisplayName}\". Your local identity stays the same."
                : elevated
                    ? $"Run \"{plan.DisplayName}\" as another user with administrator rights. Windows asks that account for consent afterwards."
                    : $"Run \"{plan.DisplayName}\" as another user.");

        LaunchResult InvalidCommand(string message)
        {
            _log.LogInformation("Logon command rejected before the prompt (elevated helper {Elevated})", elevated);
            return new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.InvalidPlan, Message: message);
        }

        Result<LogonCommand> built;
        try
        {
            built = BuildLogonCommand(plan, elevated);
        }
        catch (ArgumentException)
        {
            return InvalidCommand("The command line is not valid.");
        }

        if (!built.Success) return InvalidCommand(built.Error!.Message);
        var command = built.Value!;

        using var lease = await _credentials.PromptAsync(prompt, ct).ConfigureAwait(false);
        if (lease is null)
        {
            _log.LogInformation("Credential prompt cancelled");
            return new LaunchResult(LaunchOutcome.Cancelled, LaunchErrorCode.Cancelled, Message: "The credential prompt was cancelled.");
        }

        // The lease is disposed (zeroed) right after the call; the unmanaged copy used for the API is wiped in finally.
        return await Task.Run(() => CreateWithLogon(command, lease, networkOnly, elevated), CancellationToken.None).WaitAsync(ct).ConfigureAwait(false);
    }

    private sealed record LogonCommand(string Application, string? Directory, string CommandLine);

    /// <summary>
    /// Built before the credential prompt, so a launch Windows would reject never asks for a password.
    /// PowerShell lives in System32, which the other account can execute. Tavi's own file often grants only the
    /// signed-in user, so starting it under the other account fails with access denied before any consent prompt.
    /// </summary>
    private static Result<LogonCommand> BuildLogonCommand(LaunchPlan plan, bool elevated)
    {
        LogonCommand command;
        if (elevated)
        {
            var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(powershell)) return Result<LogonCommand>.Fail("plan", "Windows PowerShell was not found.");
            command = new LogonCommand(powershell, Environment.SystemDirectory,
                ElevatedIdentityLaunch.PowerShellCommandLine(powershell, plan.WorkingDirectory, plan.FileName, plan.Arguments));
        }
        else
        {
            command = new LogonCommand(plan.FileName, plan.WorkingDirectory, plan.CommandLine);
        }

        // CreateProcessWithLogonW rejects a longer command line with error 87.
        return command.CommandLine.Length <= MaxLogonCommandLine
            ? Result<LogonCommand>.Ok(command)
            : Result<LogonCommand>.Fail("plan", $"The command line is longer than Windows allows for another account ({MaxLogonCommandLine} characters).");
    }

    private LaunchResult CreateWithLogon(LogonCommand command, CredentialLease lease, bool networkOnly, bool elevated)
    {
        SplitAccount(lease.UserName, out var domain, out var user);
        var password = Marshal.AllocCoTaskMem((lease.Password.Length + 1) * 2);
        nint commandLine = 0;
        var wiped = false;
        void Wipe()
        {
            if (wiped) return;
            wiped = true;
            NativeMethods.ZeroMemory(password, (nuint)((lease.Password.Length + 1) * 2));
            Marshal.FreeCoTaskMem(password);
            if (commandLine != 0) Marshal.FreeCoTaskMem(commandLine);
        }

        try
        {
            var span = lease.Password;
            for (var i = 0; i < span.Length; i++) Marshal.WriteInt16(password, i * 2, span[i]);
            Marshal.WriteInt16(password, span.Length * 2, 0);

            var creationFlags = CreateUnicodeEnvironment;
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            if (elevated)
            {
                creationFlags |= CreateNoWindow;
                startup.Flags = StartfUseShowWindow;
                startup.ShowWindow = NativeMethods.SwHide;
            }

            commandLine = Marshal.StringToCoTaskMemUni(command.CommandLine);
            var ok = NativeMethods.CreateProcessWithLogonW(
                user, domain, password, networkOnly ? LogonNetCredentialsOnly : LogonWithProfile, command.Application, commandLine,
                creationFlags, 0, command.Directory, ref startup, out var created);
            if (!ok)
            {
                var error = NativeMethods.Win32Error;
                _log.LogInformation("CreateProcessWithLogonW failed (elevated helper {Elevated}, network only {NetworkOnly}, native {Native})", elevated, networkOnly, error);
                return elevated ? FromElevatedWin32(error) : LaunchErrors.FromWin32(error);
            }

            NativeMethods.CloseHandle(created.Thread);
            if (elevated)
            {
                // The consent prompt can stay open for minutes. The password is already consumed and must not wait with it.
                Wipe();
                return WaitForElevatedHelper(created.Process);
            }

            // Own the handle until the creation time was read; the identity of the new process is PID + start time.
            var result = ResultFromProcessHandle(created.Process, networkOnly ? LaunchOutcome.Unverified : LaunchOutcome.Started);
            return networkOnly
                ? result with { Message = "Started with network-only credentials. Windows checks these credentials only when the program first uses the network, so authentication is not verified." }
                : result;
        }
        catch (ArgumentException)
        {
            return new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.InvalidPlan, Message: "The command line is too long or not valid.");
        }
        finally
        {
            Wipe();
        }
    }

    /// <summary>
    /// The helper's process is not the program the user asked for. Its exit code is the consent result, and the
    /// elevated process is deliberately left without a pid: it is not a child of the dock.
    /// </summary>
    private LaunchResult WaitForElevatedHelper(nint process)
    {
        const uint consentWaitMs = 5 * 60 * 1000;
        try
        {
            var wait = NativeMethods.WaitForSingleObject(process, consentWaitMs);
            if (wait == NativeMethods.WaitTimeout)
            {
                _log.LogInformation("Elevated helper timed out waiting for consent");
                return new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.Timeout, Message: "The administrator consent prompt was not answered in time.");
            }

            if (wait != NativeMethods.WaitObject0 || !NativeMethods.GetExitCodeProcess(process, out var exit))
            {
                _log.LogInformation("Elevated helper wait failed (wait {Wait}, native {Native})", wait, NativeMethods.Win32Error);
                return new LaunchResult(LaunchOutcome.Failed, LaunchErrorCode.Unknown, Message: "The elevated launch did not complete.");
            }

            _log.LogInformation("Elevated helper exited (exit code {ExitCode})", exit);
            if (exit == 0)
                return new LaunchResult(LaunchOutcome.Started, Message: "Started with administrator consent for the other account.");
            // A non-Win32 exception exits with its HRESULT, which FromElevatedWin32 reduces to the Win32 code where possible.
            return FromElevatedWin32(unchecked((int)exit));
        }
        finally
        {
            NativeMethods.CloseHandle(process);
        }
    }

    /// <summary>Error 5 on this route means the other account was refused, not the account Tavi is running as.</summary>
    private static LaunchResult FromElevatedWin32(int error)
    {
        var result = LaunchErrors.FromWin32(error);
        return result.NativeError == 5
            ? new LaunchResult(LaunchOutcome.Denied, LaunchErrorCode.IdentityAccessDenied, NativeError: 5, Message: "The other account was denied access.")
            : result;
    }

    /// <summary>"DOMAIN\user" splits; a UPN keeps the whole name and no domain; a bare name means the local machine.</summary>
    internal static void SplitAccount(string account, out string? domain, out string user)
    {
        var slash = account.IndexOf('\\');
        if (slash > 0)
        {
            domain = account[..slash];
            user = account[(slash + 1)..];
        }
        else if (account.Contains('@'))
        {
            domain = null;
            user = account;
        }
        else
        {
            domain = ".";
            user = account;
        }
    }
}
