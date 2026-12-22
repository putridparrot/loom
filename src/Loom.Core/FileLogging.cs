using System.Text;
using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>
/// Writes every entry, debug included, to a file (<c>--log-file</c>), replacing one from an
/// earlier run. Lines carry the date and milliseconds, since a file outlives the run that wrote it.
/// </summary>
internal sealed class FileLineLogger : ILogger, IDisposable
{
    private readonly StreamWriter _writer;
    private readonly object _lock = new();
    private bool _disposed;

    private FileLineLogger(StreamWriter writer) => _writer = writer;

    /// <exception cref="LoomException">The file can't be created, e.g. its folder can't be made or it's in use.</exception>
    public static FileLineLogger Create(string path)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            return new FileLineLogger(new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new LoomException($"Could not create the log file '{path}': {ex.Message}");
        }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {ConsoleLineLogger.Label(logLevel)}: {formatter(state, exception)}";
        lock (_lock)
        {
            // A step that outlives the run (a timed-out process still printing) must not write to a closed file.
            if (_disposed)
            {
                return;
            }

            _writer.WriteLine(line);
            if (exception is not null)
            {
                _writer.WriteLine(exception);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (!_disposed)
            {
                _disposed = true;
                _writer.Dispose();
            }
        }
    }
}

/// <summary>Sends each entry to every logger that wants it at that level: the console and the log file.</summary>
internal sealed class TeeLogger(params ILogger[] loggers) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => loggers.Any(logger => logger.IsEnabled(logLevel));

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        foreach (var logger in loggers)
        {
            if (logger.IsEnabled(logLevel))
            {
                logger.Log(logLevel, eventId, state, exception, formatter);
            }
        }
    }
}
