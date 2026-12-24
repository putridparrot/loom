using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>
/// Writes whole lines to the console under one lock, so log lines and CI logging commands
/// written from concurrent steps never interleave, and each command starts its own line.
/// </summary>
internal static class ConsoleOutput
{
    private static readonly object Lock = new();

    public static void WriteLine(string line)
    {
        lock (Lock)
        {
            Console.Out.WriteLine(line);
        }
    }
}

/// <summary>
/// The console logger a workflow uses when it isn't given one: <c>HH:mm:ss level: message</c>, one
/// line per entry, written straight away (not from a background queue, as Microsoft's console
/// logger does) so CI group markers land between the right lines.
/// </summary>
internal sealed class ConsoleLineLogger(LogLevel minimumLevel) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= minimumLevel;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var line = $"{DateTime.Now:HH:mm:ss} {Label(logLevel)}: {formatter(state, exception)}";
        ConsoleOutput.WriteLine(exception is null ? line : $"{line}{Environment.NewLine}{exception}");
    }

    internal static string Label(LogLevel level) => level switch
    {
        LogLevel.Trace => "trce",
        LogLevel.Debug => "dbug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "fail",
        _ => "crit",
    };
}

/// <summary>Passes on only warnings and errors.</summary>
internal sealed class WarningsLogger(ILogger inner) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning && inner.IsEnabled(logLevel);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
        {
            inner.Log(logLevel, eventId, state, exception, formatter);
        }
    }
}

/// <summary>Prefixes every message with <c>[label] </c>, so lines from steps running side by side can be told apart.</summary>
internal sealed class LabelLogger(ILogger inner, string label) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        inner.Log(logLevel, eventId, state, exception, (s, e) => $"[{label}] {formatter(s, e)}");
}
