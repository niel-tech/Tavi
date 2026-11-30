using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Tavi.App.Infrastructure;

/// <summary>
/// Minimal rolling file log in the local app data folder. Callers log event names and error codes only: no paths,
/// command lines, user names or secrets (AGENTS.md rule 5). Failure to write never affects the app.
/// </summary>
internal sealed class FileLoggerProvider : ILoggerProvider
{
    private const int KeepDays = 7;
    private readonly string _directory;
    private readonly object _lock = new();

    public FileLoggerProvider(string directory)
    {
        _directory = directory;
        try
        {
            Directory.CreateDirectory(directory);
            foreach (var old in Directory.EnumerateFiles(directory, "tavi-*.log").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-KeepDays)))
                File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No log directory: logging stays disabled.
        }
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Write(string line)
    {
        try
        {
            lock (_lock) File.AppendAllText(Path.Combine(_directory, $"tavi-{DateTime.UtcNow:yyyyMMdd}.log"), line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dropped on purpose.
        }
    }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            // The message template written in code, the exception type/HRESULT and only those arguments that are numbers,
            // enum values or booleans are logged. Text arguments can contain paths, names or titles and are never written.
            var values = state as IReadOnlyList<KeyValuePair<string, object?>>;
            var template = values?.FirstOrDefault(v => v.Key == "{OriginalFormat}").Value as string;
            var text = template ?? "(unstructured message)";
            var fields = values is null ? "" : string.Concat(values.Where(v => v.Key != "{OriginalFormat}").Select(v => $" {v.Key}={Safe(v.Value)}"));
            var error = exception is null ? "" : $" [{exception.GetType().Name} 0x{exception.HResult:X8}]";
            owner.Write($"{DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)} {logLevel,-11} {category.Split('.').Last()}: {text}{fields}{error}");
        }

        private static string Safe(object? value) => value switch
        {
            null => "null",
            Enum e => e.ToString(),
            bool b => b ? "true" : "false",
            int or long or short or byte or sbyte or ushort => Convert.ToString(value, CultureInfo.InvariantCulture)!,
            uint u => $"{u} (0x{u:X8})",
            ulong u => $"{u} (0x{u:X16})",
            _ => "(redacted)",
        };
    }
}
