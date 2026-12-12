using Microsoft.Extensions.Logging;

namespace AegisSync.Service.Logging;

// Adapts host logging to the application's diagnostic log file.
public sealed class AegisSyncFileLoggerProvider : ILoggerProvider
{
    private readonly string _path;
    private readonly object _gate = new();

    public AegisSyncFileLoggerProvider(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName, _path, _gate);

    public void Dispose()
    {
    }

    // Keeps file logger information together while aegis sync file logger provider processes it.
    private sealed class FileLogger(string categoryName, string path, object gate) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel >= LogLevel.Information &&
            categoryName.StartsWith("AegisSync.", StringComparison.Ordinal);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;

            var line =
                $"{DateTimeOffset.Now:O} [{logLevel}] {categoryName}: {formatter(state, exception)}" +
                (exception is null ? "" : Environment.NewLine + exception) +
                Environment.NewLine;
            lock (gate)
                DiagnosticLogFile.Append(path, line);
        }
    }

    // Satisfies the logger scope contract for a provider that stores no scope state.
    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}
