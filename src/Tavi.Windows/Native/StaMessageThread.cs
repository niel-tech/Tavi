using System.Collections.Concurrent;
using Microsoft.Win32.SafeHandles;

namespace Tavi.Windows.Native;

/// <summary>
/// A dedicated STA thread with a real Win32 message pump. Needed because the COM objects used for virtual desktops
/// are apartment-bound and deliver notifications as window messages, and because WinEvent hooks need a pumping thread.
/// Work is posted as delegates; nothing here blocks the caller's thread.
/// </summary>
internal sealed class StaMessageThread : IDisposable
{
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly Action? _onIdle;
    private readonly int _idleMilliseconds;
    private volatile bool _stop;

    public StaMessageThread(string name, Action? onIdle = null, int idleMilliseconds = 250)
    {
        _onIdle = onIdle;
        _idleMilliseconds = idleMilliseconds;
        _thread = new Thread(Run) { Name = name, IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public bool IsCurrentThread => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    public void Post(Action action)
    {
        _queue.Enqueue(action);
        _wake.Set();
    }

    public Task<T> InvokeAsync<T>(Func<T> func, CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.IsCancellationRequested)
        {
            tcs.SetCanceled(cancellationToken);
            return tcs.Task;
        }

        Post(() =>
        {
            try
            {
                tcs.SetResult(func());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <summary>Wakes the loop so the idle callback runs soon (used after a hook flagged work).</summary>
    public void Wake() => _wake.Set();

    private void Run()
    {
        var handles = new[] { _wake.SafeWaitHandle.DangerousGetHandle() };
        while (!_stop)
        {
            // Returns for our event, for any window message (COM calls and hooks arrive as messages) or after the idle period.
            NativeMethods.MsgWaitForMultipleObjectsEx(1, handles, (uint)_idleMilliseconds, NativeMethods.QsAllInput, NativeMethods.MwmoInputAvailable);
            while (NativeMethods.PeekMessageW(out var message, 0, 0, 0, NativeMethods.PmRemove))
            {
                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessageW(ref message);
            }

            while (_queue.TryDequeue(out var action))
            {
                try
                {
                    action();
                }
                catch (Exception)
                {
                    // Posted actions report through their own task; a stray exception must not end the pump.
                }
            }

            try
            {
                _onIdle?.Invoke();
            }
            catch (Exception)
            {
                // Same reasoning: a failing idle pass is retried on the next iteration.
            }
        }
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _wake.Set();
        if (!IsCurrentThread) _thread.Join(TimeSpan.FromSeconds(5));
        _wake.Dispose();
    }
}

/// <summary>A process handle that is closed deterministically.</summary>
internal sealed class ProcessHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public ProcessHandle() : base(true)
    {
    }

    public ProcessHandle(nint handle) : base(true) => SetHandle(handle);

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);

    public static ProcessHandle? OpenLimited(int processId)
    {
        var h = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        return h == 0 ? null : new ProcessHandle(h);
    }
}

/// <summary>PID plus creation time identifies a process instance; a bare PID can be reused (docs/05).</summary>
internal static class ProcessIdentity
{
    public static long? GetStartTicks(ProcessHandle handle) =>
        NativeMethods.GetProcessTimes(handle.DangerousGetHandle(), out var creation, out _, out _, out _) ? creation.Value : null;

    public static long? GetStartTicks(int processId)
    {
        using var handle = ProcessHandle.OpenLimited(processId);
        return handle is null ? null : GetStartTicks(handle);
    }

    public static string? GetImagePath(ProcessHandle handle)
    {
        var buffer = new char[1024];
        var size = buffer.Length;
        return NativeMethods.QueryFullProcessImageNameW(handle.DangerousGetHandle(), 0, buffer, ref size) ? new string(buffer, 0, size) : null;
    }

    public static int? GetParentId(ProcessHandle handle) =>
        NativeMethods.NtQueryInformationProcess(handle.DangerousGetHandle(), 0, out var info, System.Runtime.InteropServices.Marshal.SizeOf<ProcessBasicInformation>(), out _) == 0
            ? (int)info.InheritedFromUniqueProcessId
            : null;

    /// <summary>
    /// Same-user and elevation facts from the process token. When the token cannot be opened (another user's or an
    /// elevated process) the result is the safe pair (not same user, elevated): such windows are never reused or placed.
    /// </summary>
    public static (bool SameUser, bool Elevated) GetTokenFacts(ProcessHandle handle, System.Security.Principal.SecurityIdentifier? currentUser)
    {
        if (!NativeMethods.OpenProcessToken(handle.DangerousGetHandle(), 0x8 /* TOKEN_QUERY */, out var token)) return (false, true);
        try
        {
            var elevated = ReadInt(token, 20 /* TokenElevation */) != 0;
            var sameUser = false;
            NativeMethods.GetTokenInformation(token, 1 /* TokenUser */, 0, 0, out var needed);
            if (needed > 0 && currentUser is not null)
            {
                var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(needed);
                try
                {
                    if (NativeMethods.GetTokenInformation(token, 1, buffer, needed, out _))
                        sameUser = new System.Security.Principal.SecurityIdentifier(System.Runtime.InteropServices.Marshal.ReadIntPtr(buffer)).Equals(currentUser);
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
                }
            }

            return (sameUser, elevated);
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }
    }

    private static int ReadInt(nint token, int infoClass)
    {
        var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
        try
        {
            return NativeMethods.GetTokenInformation(token, infoClass, buffer, 4, out _) ? System.Runtime.InteropServices.Marshal.ReadInt32(buffer) : 1;
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
        }
    }
}