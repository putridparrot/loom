using Microsoft.Extensions.Logging;

namespace Loom.Testing;

/// <summary>One entry a <see cref="RecordingLogger"/> recorded.</summary>
/// <param name="Level">The entry's level.</param>
/// <param name="Message">The formatted message, as Loom would print it.</param>
/// <param name="Exception">The exception logged with it, if any.</param>
public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

/// <summary>
/// A logger that keeps every entry at or above <see cref="MinimumLevel"/> (debug by default, so the
/// commands a task runs are there too) for a test to check. Safe to use from steps that run at the same time.
/// </summary>
public sealed class RecordingLogger : ILogger
{
    private readonly List<LogEntry> _entries = [];
    private readonly object _lock = new();

    /// <summary>Entries below this level are dropped. Debug by default.</summary>
    public LogLevel MinimumLevel { get; set; } = LogLevel.Debug;

    /// <summary>Every entry kept so far, in order.</summary>
    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries];
            }
        }
    }

    /// <summary>The message of every entry kept so far, in order.</summary>
    public IReadOnlyList<string> Messages => [.. Entries.Select(entry => entry.Message)];

    /// <summary>The messages of the entries at <paramref name="level"/>.</summary>
    public IReadOnlyList<string> MessagesAt(LogLevel level) =>
        [.. Entries.Where(entry => entry.Level == level).Select(entry => entry.Message)];

    /// <summary>Every message, one per line, for checking whether some text was logged anywhere.</summary>
    public string Text => string.Join(Environment.NewLine, Messages);

    /// <summary>Forgets the entries kept so far.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= MinimumLevel;

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var entry = new LogEntry(logLevel, formatter(state, exception), exception);
        lock (_lock)
        {
            _entries.Add(entry);
        }
    }
}
