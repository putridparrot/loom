using Microsoft.Extensions.Logging;

namespace Loom.Core.Tests;

/// <summary>A minimal <see cref="ILogger"/> that records every formatted message it receives, for asserting on logger-wrapper behavior without touching Console.</summary>
internal sealed class CapturingLogger : ILogger
{
    public List<string> Messages { get; } = [];

    public List<Exception> Exceptions { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Messages)
        {
            Messages.Add(formatter(state, exception));
            if (exception is not null)
            {
                Exceptions.Add(exception);
            }
        }
    }
}
