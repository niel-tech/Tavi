namespace Tavi.Windows.Shell;

/// <summary>
/// One Tavi per Windows session. Kernel objects in the Local namespace are per logon session, so another user's Tavi
/// (fast user switching) or a different session never blocks this one. A second start signals the first instance
/// (to open Settings) and exits; it never reads or writes the configuration.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _signal;
    private readonly CancellationTokenSource _stop = new();
    private Thread? _listener;

    private SingleInstance(Mutex mutex, EventWaitHandle signal, bool isFirst)
    {
        _mutex = mutex;
        _signal = signal;
        IsFirst = isFirst;
    }

    public bool IsFirst { get; }

    public static SingleInstance Acquire(string name = "Tavi")
    {
        var mutex = new Mutex(false, $@"Local\{name}.Instance", out _);
        var first = false;
        try
        {
            first = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // The previous instance died without releasing; ownership passes to this process, which is the desired outcome.
            first = true;
        }

        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Signal");
        return new SingleInstance(mutex, signal, first);
    }

    /// <summary>For a second instance: ask the running one to show itself.</summary>
    public void SignalFirstInstance() => _signal.Set();

    /// <summary>For the first instance: runs <paramref name="onSignal"/> on a background thread whenever a second start asks for attention.</summary>
    public void Listen(Action onSignal)
    {
        _listener = new Thread(() =>
        {
            var handles = new WaitHandle[] { _signal, _stop.Token.WaitHandle };
            while (WaitHandle.WaitAny(handles) == 0) onSignal();
        }) { IsBackground = true, Name = "Tavi.SingleInstance" };
        _listener.Start();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Join(TimeSpan.FromSeconds(2));
        if (IsFirst)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned by this thread (disposed from another thread during shutdown); the OS releases it at process exit.
            }
        }

        _mutex.Dispose();
        _signal.Dispose();
        _stop.Dispose();
    }
}
