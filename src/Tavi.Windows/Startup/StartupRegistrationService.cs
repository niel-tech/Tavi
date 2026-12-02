using System.Runtime.InteropServices;
using System.Text;
using Tavi.Application.Ports;
using Tavi.Core;
using Tavi.Windows.Launching;

namespace Tavi.Windows.Startup;

/// <summary>
/// Windows sign-in startup as one shortcut, <c>Tavi.lnk</c>, in the user's Startup folder (docs/08 section 3). No registry
/// value, scheduled task, service or machine-wide location is used, and the Startup Apps state of Windows is not touched,
/// so a start that the user or a policy has switched off stays off. Only a shortcut that carries Tavi's own marker is ever
/// replaced or deleted; any other <c>Tavi.lnk</c> is reported as a conflict and left alone.
/// </summary>
public sealed class StartupRegistrationService : IStartupRegistrationService
{
    /// <summary>Marks a Tavi launch from the Startup folder: one quiet instance, delayed, Settings never opened.</summary>
    public const string AutostartArgument = "--autostart";

    public const string ShortcutFileName = "Tavi.lnk";

    /// <summary>
    /// WinUI loads its resources by the name of the running executable, so a renamed Tavi does not start at all (docs/02).
    /// Registering any other name, such as <c>dotnet.exe</c> of a developer run, would register something that is not Tavi.
    /// </summary>
    public const string ExecutableName = "Tavi.exe";

    // The shell link has no owner field. The description plus the exact argument identify a shortcut Tavi wrote; a
    // user-made Tavi.lnk lacks them and is therefore never overwritten.
    private const string OwnerMarker = "Tavi autostart. Created by Tavi Settings; turn it off there.";
    private const int ShowNormal = 1;
    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(10);

    private readonly string _folder;
    private readonly string _executable;

    public StartupRegistrationService() : this(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.ProcessPath ?? "")
    {
    }

    internal StartupRegistrationService(string startupFolder, string executablePath)
    {
        _folder = startupFolder;
        _executable = executablePath;
        Availability = Evaluate(executablePath);
    }

    public Capability Availability { get; }

    public string StartupFolder => _folder;

    /// <summary>True when Windows started this process from the Startup folder shortcut Tavi created.</summary>
    public static bool IsAutostartLaunch(IEnumerable<string> args) => args.Contains(AutostartArgument, StringComparer.Ordinal);

    public Task<StartupRegistrationStatus> GetStatusAsync(CancellationToken cancellationToken) =>
        OnSta(ReadStatus, cancellationToken, error => new StartupRegistrationStatus(StartupRegistrationState.Error, error));

    public Task<Result> EnableAsync(CancellationToken cancellationToken) => OnSta(() =>
    {
        if (!Availability.IsUsable) return Result.Fail("unavailable", Availability.Reason ?? "Autostart is not available.");
        var status = ReadStatus();
        return status.State switch
        {
            StartupRegistrationState.Absent => WriteShortcut(),
            StartupRegistrationState.Registered => Result.Ok,
            StartupRegistrationState.Repairable => Result.Fail("repairNeeded", "Tavi's startup entry points to another file. Repair it instead."),
            StartupRegistrationState.Conflict => Conflict(),
            _ => Result.Fail(status.Error ?? new ErrorInfo("io", "The Startup folder could not be read.")),
        };
    }, cancellationToken, Result.Fail);

    public Task<Result> RepairAsync(CancellationToken cancellationToken) => OnSta(() =>
    {
        if (!Availability.IsUsable) return Result.Fail("unavailable", Availability.Reason ?? "Autostart is not available.");
        var status = ReadStatus();
        return status.State switch
        {
            StartupRegistrationState.Repairable => WriteShortcut(),
            StartupRegistrationState.Registered => Result.Ok,
            StartupRegistrationState.Conflict => Conflict(),
            StartupRegistrationState.Error => Result.Fail(status.Error ?? new ErrorInfo("io", "The Startup folder could not be read.")),
            _ => Result.Fail("notRepairable", "There is no Tavi startup entry to repair."),
        };
    }, cancellationToken, Result.Fail);

    public Task<Result> DisableAsync(CancellationToken cancellationToken) => OnSta(() =>
    {
        var status = ReadStatus();
        switch (status.State)
        {
            case StartupRegistrationState.Absent:
                return Result.Ok;
            case StartupRegistrationState.Registered or StartupRegistrationState.Repairable:
                File.Delete(ShortcutPath);
                return Result.Ok;
            case StartupRegistrationState.Conflict:
                return Conflict();
            default:
                return Result.Fail(status.Error ?? new ErrorInfo("io", "The Startup folder could not be read."));
        }
    }, cancellationToken, Result.Fail);

    private string ShortcutPath => Path.Combine(_folder, ShortcutFileName);

    private static Result Conflict() => Result.Fail("conflict", "The Startup folder holds a Tavi.lnk that Tavi did not create. Remove or rename it, then try again.");

    private static Capability Evaluate(string executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathRooted(executable))
            return Capability.Unsupported("The path of the running executable is unknown.");
        if (!string.Equals(Path.GetFileName(executable), ExecutableName, StringComparison.OrdinalIgnoreCase))
            return Capability.Unsupported($"Autostart registers {ExecutableName} only; this process is {Path.GetFileName(executable)}.");
        if (IsNetworkLocation(executable))
            return Capability.Unsupported("Autostart does not register an executable on a network location.");
        if (!File.Exists(executable))
            return Capability.Unsupported("The executable file was not found.");
        return Capability.Available;
    }

    private static bool IsNetworkLocation(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try
        {
            return new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private StartupRegistrationStatus ReadStatus()
    {
        if (string.IsNullOrWhiteSpace(_folder)) return Failed(new ErrorInfo("io", "The Windows Startup folder could not be found."));
        try
        {
            var path = ShortcutPath;
            if (Directory.Exists(path)) return new StartupRegistrationStatus(StartupRegistrationState.Conflict);
            if (!File.Exists(path)) return new StartupRegistrationStatus(StartupRegistrationState.Absent);

            var link = ReadShortcut(path);
            if (link is null || link.Description != OwnerMarker || link.Arguments != AutostartArgument)
                return new StartupRegistrationStatus(StartupRegistrationState.Conflict);

            var current = SamePath(link.Target, _executable) && SamePath(link.WorkingDirectory, Path.GetDirectoryName(_executable)) && File.Exists(link.Target);
            return new StartupRegistrationStatus(current ? StartupRegistrationState.Registered : StartupRegistrationState.Repairable);
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed(Describe(e));
        }
    }

    private static StartupRegistrationStatus Failed(ErrorInfo error) => new(StartupRegistrationState.Error, error);

    private sealed record ShortcutContent(string Target, string Arguments, string Description, string WorkingDirectory);

    /// <summary>Reads the link without resolving it: resolving searches the disk and the network when the target has moved.</summary>
    private static ShortcutContent? ReadShortcut(string path)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClsid)!);
            if (((IPersistFileCom)link!).Load(path, 0) != 0) return null;
            var shellLink = (IShellLinkW)link;
            string Read(Func<StringBuilder, int> get)
            {
                var text = new StringBuilder(2048);
                return get(text) >= 0 ? text.ToString() : "";
            }

            return new ShortcutContent(
                Read(t => shellLink.GetPath(t, t.Capacity, 0, 0)),
                Read(t => shellLink.GetArguments(t, t.Capacity)),
                Read(t => shellLink.GetDescription(t, t.Capacity)),
                Read(t => shellLink.GetWorkingDirectory(t, t.Capacity)));
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            // Not a shell link at all: the file is someone else's.
            return null;
        }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
        }
    }

    private Result WriteShortcut()
    {
        // Saved beside the target under a name Windows does not run, then moved over it: a crash or a full disk never
        // leaves a half-written Tavi.lnk in the Startup folder.
        var temp = Path.Combine(_folder, $".{ShortcutFileName}.{Guid.NewGuid():N}.tmp");
        object? link = null;
        try
        {
            Directory.CreateDirectory(_folder);
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClsid)!);
            var shellLink = (IShellLinkW)link!;
            var hr = shellLink.SetPath(_executable);
            if (hr >= 0) hr = shellLink.SetWorkingDirectory(Path.GetDirectoryName(_executable)!);
            if (hr >= 0) hr = shellLink.SetArguments(AutostartArgument);
            if (hr >= 0) hr = shellLink.SetDescription(OwnerMarker);
            if (hr >= 0) hr = shellLink.SetShowCmd(ShowNormal);
            if (hr >= 0) hr = ((IPersistFileCom)link!).Save(temp, false);
            if (hr < 0) return Result.Fail("com", "The startup shortcut could not be created.", hr);
            File.Move(temp, ShortcutPath, overwrite: true);
            return Result.Ok;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Result.Fail(Describe(e));
        }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The temporary name is not a startup entry; a leftover is harmless.
            }
        }
    }

    private static bool SamePath(string? left, string? right) =>
        !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right)
        && string.Equals(Path.GetFullPath(left).TrimEnd('\\'), Path.GetFullPath(right).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or COMException or InvalidCastException or ArgumentException or NotSupportedException;

    private static ErrorInfo Describe(Exception e) => e switch
    {
        UnauthorizedAccessException => new ErrorInfo("denied", "Access to the Startup folder was denied."),
        COMException or InvalidCastException => new ErrorInfo("com", "The startup shortcut could not be handled.", e.HResult),
        _ => new ErrorInfo("io", "The Startup folder could not be read or changed.", e.HResult),
    };

    /// <summary>
    /// Shell links are apartment-threaded, and the folder can be redirected to a slow share, so each operation runs on its
    /// own STA thread with a time limit and the caller stays responsive.
    /// </summary>
    private static Task<T> OnSta<T>(Func<T> work, CancellationToken cancellationToken, Func<ErrorInfo, T> failed)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(work());
            }
            catch (Exception e) when (IsExpected(e))
            {
                done.SetResult(failed(Describe(e)));
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        }) { IsBackground = true, Name = "Tavi.StartupRegistration" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return WaitAsync(done.Task, cancellationToken, failed);
    }

    private static async Task<T> WaitAsync<T>(Task<T> task, CancellationToken cancellationToken, Func<ErrorInfo, T> failed)
    {
        try
        {
            return await task.WaitAsync(OperationTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return failed(new ErrorInfo("timeout", "Windows did not answer in time."));
        }
    }
}
