using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>
/// For <c>--group-output</c>: holds each target's log lines while it runs and prints them as one
/// block when it finishes, so targets running side by side don't interleave. In CI the block is a
/// log group named after the target. Lines that belong to no target (<see cref="Live"/>) are
/// printed straight away, but never in the middle of a block.
/// </summary>
internal sealed class HeldOutput(ILogger output, CiReporter ci)
{
    private readonly object _lock = new();
    private readonly Dictionary<string, HeldLogger> _targets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Writes straight to <c>output</c>, waiting for any block being printed.</summary>
    public ILogger Live => field ??= new LockedLogger(output, _lock);

    /// <summary>The logger whose lines are held for <paramref name="target"/>.</summary>
    public ILogger For(string target)
    {
        lock (_lock)
        {
            if (!_targets.TryGetValue(target, out var held))
            {
                held = new HeldLogger(output);
                _targets[target] = held;
            }

            return held;
        }
    }

    /// <summary>Prints what <paramref name="target"/> logged as one block, then forgets it.</summary>
    /// <param name="print">False only forgets it.</param>
    public void Release(string target, bool print = true)
    {
        lock (_lock)
        {
            if (!_targets.Remove(target, out var held))
            {
                return;
            }

            var entries = held.TakeAll();
            if (entries.Count == 0 || !print)
            {
                return;
            }

            // A one-line block, such as a skipped target, isn't worth folding away.
            var group = entries.Count > 1;
            if (group)
            {
                ci.BeginGroup(target);
            }

            foreach (var entry in entries)
            {
                output.Log(entry.Level, entry.EventId, entry.Message, entry.Exception, static (message, _) => message);
            }

            if (group)
            {
                ci.EndGroup();
            }
        }
    }

    private sealed record Entry(LogLevel Level, EventId EventId, string Message, Exception? Exception);

    /// <summary>Keeps each line, formatted as it was logged; it's redacted when printed, by <c>output</c>.</summary>
    private sealed class HeldLogger(ILogger output) : ILogger
    {
        private readonly List<Entry> _entries = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => output.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var entry = new Entry(logLevel, eventId, formatter(state, exception), exception);
            lock (_entries)
            {
                _entries.Add(entry);
            }
        }

        public List<Entry> TakeAll()
        {
            lock (_entries)
            {
                var all = new List<Entry>(_entries);
                _entries.Clear();
                return all;
            }
        }
    }

    /// <summary>Writes one line at a time under the block lock.</summary>
    private sealed class LockedLogger(ILogger output, object gate) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => output.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => output.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (gate)
            {
                output.Log(logLevel, eventId, state, exception, formatter);
            }
        }
    }
}
