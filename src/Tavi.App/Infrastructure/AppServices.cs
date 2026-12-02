using Microsoft.Extensions.Logging;
using Tavi.Application.Configuration;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Tavi.Windows.Desktops;
using Tavi.Windows.Dock;
using Tavi.Windows.Icons;
using Tavi.Windows.Launching;
using Tavi.Windows.Startup;
using Tavi.Windows.Tracking;

namespace Tavi.App.Infrastructure;

/// <summary>Composition root: the one place that wires Windows adapters into the application layer.</summary>
internal sealed class AppServices : IAsyncDisposable
{
    private readonly ILoggerFactory _logs;

    private AppServices(ILoggerFactory logs, string dataDirectory, IConfigurationStore store, IVirtualDesktopService desktops,
        IWindowTracker windows, IIconProvider icons, IDockHost dock, IStartupRegistrationService startup, WorkspaceCoordinator coordinator)
    {
        _logs = logs;
        DataDirectory = dataDirectory;
        Store = store;
        Desktops = desktops;
        Windows = windows;
        Icons = icons;
        Dock = dock;
        Startup = startup;
        Coordinator = coordinator;
    }

    public string DataDirectory { get; }
    public string LogDirectory => Path.Combine(DataDirectory, "logs");
    public IConfigurationStore Store { get; }
    public IVirtualDesktopService Desktops { get; }
    public IWindowTracker Windows { get; }
    public IIconProvider Icons { get; }
    public IDockHost Dock { get; }
    public IStartupRegistrationService Startup { get; }
    public WorkspaceCoordinator Coordinator { get; }
    public ILogger Log => _logs.CreateLogger("Tavi");

    public static async Task<AppServices> CreateAsync()
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tavi");
        var logs = LoggerFactory.Create(b => b.AddProvider(new FileLoggerProvider(Path.Combine(data, "logs"))).SetMinimumLevel(LogLevel.Information));

        var store = new JsonConfigurationStore(data);
        var desktops = await WindowsVirtualDesktopService.CreateAsync(logs.CreateLogger("Desktops")).ConfigureAwait(true);
        var windows = new WindowTracker(desktops);
        var launcher = new WindowsLaunchService(new WindowsCredentialPrompt(), logs.CreateLogger("Launch"));
        var coordinator = new WorkspaceCoordinator(store, desktops, launcher, windows, TimeProvider.System, new LoggerAdapter(logs.CreateLogger("Coordinator")));
        return new AppServices(logs, data, store, desktops, windows, new ShellIconProvider(), new DockHost(stateFilePath: Path.Combine(data, "taskbar-state.json")), new StartupRegistrationService(), coordinator);
    }

    public async ValueTask DisposeAsync()
    {
        Dock.Dispose();
        Coordinator.Dispose();
        Windows.Dispose();
        await Desktops.DisposeAsync().ConfigureAwait(true);
        Store.Dispose();
        _logs.Dispose();
    }

    // The coordinator takes a typed logger; this adapts the factory logger without a DI container.
    private sealed class LoggerAdapter(ILogger inner) : ILogger<WorkspaceCoordinator>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            inner.Log(logLevel, eventId, state, exception, formatter);
    }
}
