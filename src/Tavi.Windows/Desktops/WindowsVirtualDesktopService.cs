using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using Tavi.Application.Ports;
using Tavi.Core;
using Tavi.Windows.Native;

namespace Tavi.Windows.Desktops;

/// <summary>Used where no validated layout exists: every native operation fails with the reason and Tavi stays a global-only dock.</summary>
public sealed class UnavailableVirtualDesktopService(string reason) : IVirtualDesktopService
{
    public VirtualDesktopCapabilities Capabilities { get; } = VirtualDesktopCapabilities.None(reason);
    public event EventHandler? Invalidated { add { } remove { } }

    private Result<T> Fail<T>() => Result<T>.Fail("unavailable", reason);
    public Task<Result<DesktopSnapshot>> GetSnapshotAsync(CancellationToken cancellationToken) => Task.FromResult(Fail<DesktopSnapshot>());
    public Task<Result<DesktopInfo>> CreateAsync(string? name, CancellationToken cancellationToken) => Task.FromResult(Fail<DesktopInfo>());
    public Task<Result> RenameAsync(Guid desktopId, string name, CancellationToken cancellationToken) => Task.FromResult(Result.Fail("unavailable", reason));
    public Task<Result> SwitchAsync(Guid desktopId, CancellationToken cancellationToken) => Task.FromResult(Result.Fail("unavailable", reason));
    public Task<Result> RemoveAsync(Guid desktopId, Guid fallbackDesktopId, CancellationToken cancellationToken) => Task.FromResult(Result.Fail("unavailable", reason));
    public Task<Result<Guid?>> GetWindowDesktopAsync(nint hwnd, CancellationToken cancellationToken) => Task.FromResult(Fail<Guid?>());
    public Task<Result> MoveWindowAsync(nint hwnd, Guid desktopId, CancellationToken cancellationToken) => Task.FromResult(Result.Fail("unavailable", reason));
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// Native virtual desktops through an internal, build-specific COM interface. Safety rules (docs/03, compatibility.md):
/// created only for builds in <see cref="ValidatedBuilds"/>; after creation the enumeration is cross-checked against the
/// registry value Explorer itself maintains and the adapter is rejected on any mismatch; all COM calls run on one STA
/// thread with a message pump; notification arguments are never dereferenced; failures are HRESULT results, never crashes.
/// </summary>
public sealed class WindowsVirtualDesktopService : IVirtualDesktopService
{
    /// <summary>Builds whose interface layout passed the S01 validation. Extending this list requires the same evidence on that build.</summary>
    public static readonly IReadOnlyList<int> ValidatedBuilds = [22000];

    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
    private static readonly Guid ImmersiveShell = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    private static readonly Guid ManagerService = new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
    private static readonly Guid NotificationServiceClsid = new("A501FDEC-4A09-464C-AE4E-1B9C21B84918");
    private static readonly Guid VirtualDesktopManagerClsid = new("AA509086-5CA9-4C25-8F95-589D3C07B48A");
    private static readonly Guid DesktopIid = typeof(IVirtualDesktop22000).GUID;
    private const int MaxDesktopNameLength = 128;

    private readonly StaMessageThread _sta = new("Tavi.VirtualDesktops");
    private readonly ILogger _log;
    private IVirtualDesktopManagerInternal22000? _manager;
    private IVirtualDesktopManagerCom? _documented;
    private IVirtualDesktopNotificationService22000? _notifications;
    private DesktopNotificationSink? _sink;
    private uint _cookie;
    private bool _disposed;

    private WindowsVirtualDesktopService(ILogger log)
    {
        _log = log;
        Capabilities = new VirtualDesktopCapabilities(
            Capability.Available, Capability.Available, Capability.Available, Capability.Available, Capability.Available,
            Capability.Available, Capability.Available,
            Capability.Unsupported("The documented API moves only Tavi's own windows; moving other applications' windows needs undocumented view APIs that are not validated."),
            $"Validated for Windows build {string.Join(", ", ValidatedBuilds)}.");
    }

    public VirtualDesktopCapabilities Capabilities { get; }
    public event EventHandler? Invalidated;

    /// <summary>Creates the adapter for this machine or an <see cref="UnavailableVirtualDesktopService"/> with the reason. Never throws.</summary>
    public static async Task<IVirtualDesktopService> CreateAsync(ILogger? logger = null, int? buildOverride = null)
    {
        var build = buildOverride ?? Environment.OSVersion.Version.Build;
        if (!ValidatedBuilds.Contains(build))
        {
            return new UnavailableVirtualDesktopService(
                $"Native desktop control is not validated for Windows build {build}. Tavi works as a global dock; validated builds: {string.Join(", ", ValidatedBuilds)}.");
        }

        var service = new WindowsVirtualDesktopService(logger ?? NullLogger.Instance);
        try
        {
            var problem = await service._sta.InvokeAsync(service.InitializeOnSta).ConfigureAwait(false);
            if (problem is null) return service;
            await service.DisposeAsync().ConfigureAwait(false);
            return new UnavailableVirtualDesktopService(problem);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException)
        {
            await service.DisposeAsync().ConfigureAwait(false);
            return new UnavailableVirtualDesktopService($"The native desktop interface could not be created ({ex.GetType().Name}, 0x{ex.HResult:X8}).");
        }
    }

    /// <returns>Null on success, otherwise the reason this adapter must not be used.</returns>
    private string? InitializeOnSta()
    {
        var shell = (IServiceProviderCom)Activator.CreateInstance(Type.GetTypeFromCLSID(ImmersiveShell)!)!;
        var service = ManagerService;
        var iid = typeof(IVirtualDesktopManagerInternal22000).GUID;
        _manager = (IVirtualDesktopManagerInternal22000)shell.QueryService(ref service, ref iid);
        _documented = (IVirtualDesktopManagerCom)Activator.CreateInstance(Type.GetTypeFromCLSID(VirtualDesktopManagerClsid)!)!;

        // Self-check against the registry value that Explorer maintains independently of this interface.
        var snapshot = ReadSnapshot();
        if (!snapshot.Success) return "Reading the desktop list failed: " + snapshot.Error!.Message;
        var truth = ReadRegistry();
        if (truth is null) return "The reference desktop list in the registry could not be read, so the interface layout cannot be verified.";
        if (!snapshot.Value!.Desktops.Select(d => d.Id).SequenceEqual(truth.Value.Ids))
            return "The desktop list returned by Windows does not match the registry reference; the interface layout of this build is not what was validated.";

        var notificationService = NotificationServiceClsid;
        var notificationIid = typeof(IVirtualDesktopNotificationService22000).GUID;
        _notifications = (IVirtualDesktopNotificationService22000)shell.QueryService(ref notificationService, ref notificationIid);
        _sink = new DesktopNotificationSink(() => Invalidated?.Invoke(this, EventArgs.Empty));
        if (_notifications.Register(_sink, out _cookie) != 0)
        {
            // Without events the dock could not follow Task View; refuse instead of polling blindly (docs/03).
            return "Registering for desktop change notifications failed.";
        }

        return null;
    }

    private static (List<Guid> Ids, Guid Current)? ReadRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            if (key?.GetValue("VirtualDesktopIDs") is not byte[] ids || key.GetValue("CurrentVirtualDesktop") is not byte[] current || current.Length != 16 || ids.Length % 16 != 0)
                return null;
            return (Enumerable.Range(0, ids.Length / 16).Select(i => new Guid(ids.AsSpan(i * 16, 16))).ToList(), new Guid(current));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    // ---- operations (all run on the STA thread) ---------------------------------------------------------------------

    public Task<Result<DesktopSnapshot>> GetSnapshotAsync(CancellationToken cancellationToken) => Run(ReadSnapshot, cancellationToken);

    private Result<DesktopSnapshot> ReadSnapshot()
    {
        IObjectArrayCom? array = null;
        IVirtualDesktop22000? current = null;
        try
        {
            var hr = _manager!.GetDesktops(0, out array);
            if (hr != 0) return Result<DesktopSnapshot>.Fail("com", "Listing desktops failed.", hr);
            array.GetCount(out var count);
            var list = new List<DesktopInfo>(count);
            var iid = DesktopIid;
            for (var i = 0; i < count; i++)
            {
                array.GetAt(i, ref iid, out var obj);
                var desktop = (IVirtualDesktop22000)obj;
                try
                {
                    desktop.GetId(out var id);
                    desktop.GetName(out var name);
                    var text = HString.Take(name);
                    list.Add(new DesktopInfo(id, string.IsNullOrWhiteSpace(text) ? null : text, i));
                }
                finally
                {
                    Marshal.ReleaseComObject(desktop);
                }
            }

            hr = _manager.GetCurrentDesktop(0, out current);
            if (hr != 0) return Result<DesktopSnapshot>.Fail("com", "Reading the current desktop failed.", hr);
            current.GetId(out var currentId);
            return Result<DesktopSnapshot>.Ok(new DesktopSnapshot(list, currentId));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return Result<DesktopSnapshot>.Fail("com", "The desktop service did not answer as expected.", ex.HResult);
        }
        finally
        {
            if (array is not null) Marshal.ReleaseComObject(array);
            if (current is not null) Marshal.ReleaseComObject(current);
        }
    }

    public Task<Result<DesktopInfo>> CreateAsync(string? name, CancellationToken cancellationToken) => Run(() =>
    {
        IVirtualDesktop22000? desktop = null;
        try
        {
            var hr = _manager!.CreateDesktop(0, out desktop);
            if (hr != 0) return Result<DesktopInfo>.Fail("com", "Creating a desktop failed.", hr);
            desktop.GetId(out var id);
            var applied = name is { Length: > 0 } ? SetName(desktop, name) : Result.Ok;
            // A rename failure keeps the desktop: it exists and is bound; the name is cosmetic.
            if (!applied.Success) _log.LogWarning("Desktop created but renaming failed ({Code})", applied.Error!.Code);
            return Result<DesktopInfo>.Ok(new DesktopInfo(id, name, -1));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return Result<DesktopInfo>.Fail("com", "Creating a desktop failed.", ex.HResult);
        }
        finally
        {
            if (desktop is not null) Marshal.ReleaseComObject(desktop);
        }
    }, cancellationToken);

    public Task<Result> RenameAsync(Guid desktopId, string name, CancellationToken cancellationToken) =>
        WithDesktop(desktopId, desktop => SetName(desktop, name), cancellationToken);

    public Task<Result> SwitchAsync(Guid desktopId, CancellationToken cancellationToken) =>
        WithDesktop(desktopId, desktop =>
        {
            var hr = _manager!.SwitchDesktop(0, desktop);
            return hr == 0 ? Result.Ok : Result.Fail("com", "Switching the desktop failed.", hr);
        }, cancellationToken);

    public Task<Result> RemoveAsync(Guid desktopId, Guid fallbackDesktopId, CancellationToken cancellationToken)
    {
        if (desktopId == fallbackDesktopId) return Task.FromResult(Result.Fail("invalid", "The fallback desktop must differ from the removed one."));
        return WithDesktop(desktopId, remove => FindAnd(fallbackDesktopId, fallback =>
        {
            var hr = _manager!.RemoveDesktop(remove, fallback);
            return hr == 0 ? Result.Ok : Result.Fail("com", "Removing the desktop failed.", hr);
        }), cancellationToken);
    }

    public Task<Result<Guid?>> GetWindowDesktopAsync(nint hwnd, CancellationToken cancellationToken) => Run(() =>
    {
        var hr = _documented!.GetWindowDesktopId(hwnd, out var id);
        return hr == 0 ? Result<Guid?>.Ok(id) : Result<Guid?>.Fail("com", "The window has no desktop (or is not eligible).", hr);
    }, cancellationToken);

    public Task<Result> MoveWindowAsync(nint hwnd, Guid desktopId, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Fail("unsupported", Capabilities.WindowMove.Reason ?? "Not supported."));

    private Task<Result> WithDesktop(Guid desktopId, Func<IVirtualDesktop22000, Result> action, CancellationToken cancellationToken) =>
        Run(() => FindAnd(desktopId, action), cancellationToken);

    private Result FindAnd(Guid desktopId, Func<IVirtualDesktop22000, Result> action)
    {
        IVirtualDesktop22000? desktop = null;
        try
        {
            var id = desktopId;
            var hr = _manager!.FindDesktop(ref id, out desktop);
            if (hr != 0 || desktop is null) return Result.Fail("staleDesktop", "That desktop no longer exists.", hr);
            return action(desktop);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return Result.Fail("com", "The desktop service did not answer as expected.", ex.HResult);
        }
        finally
        {
            if (desktop is not null) Marshal.ReleaseComObject(desktop);
        }
    }

    private Result SetName(IVirtualDesktop22000 desktop, string name)
    {
        var trimmed = name.Length > MaxDesktopNameLength ? name[..MaxDesktopNameLength] : name;
        var h = HString.Create(trimmed);
        try
        {
            var hr = _manager!.SetDesktopName(desktop, h);
            return hr == 0 ? Result.Ok : Result.Fail("com", "Renaming the desktop failed.", hr);
        }
        finally
        {
            HString.Delete(h);
        }
    }

    private Task<Result> Run(Func<Result> func, CancellationToken cancellationToken) => RunCore(func, cancellationToken);
    private Task<Result<T>> Run<T>(Func<Result<T>> func, CancellationToken cancellationToken) => RunCore(func, cancellationToken);

    private async Task<TResult> RunCore<TResult>(Func<TResult> func, CancellationToken cancellationToken)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WindowsVirtualDesktopService));
        return await _sta.InvokeAsync(func, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            await _sta.InvokeAsync(() =>
            {
                if (_notifications is not null && _cookie != 0) _notifications.Unregister(_cookie);
                if (_notifications is not null) Marshal.ReleaseComObject(_notifications);
                if (_manager is not null) Marshal.ReleaseComObject(_manager);
                if (_documented is not null) Marshal.ReleaseComObject(_documented);
                _notifications = null;
                _manager = null;
                _documented = null;
                return 0;
            }).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or TimeoutException or InvalidCastException)
        {
            _log.LogWarning("Releasing the desktop adapter was not clean ({Type})", ex.GetType().Name);
        }

        _sta.Dispose();
    }
}
