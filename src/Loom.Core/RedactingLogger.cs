using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>
/// Wraps another <see cref="ILogger"/>, replacing any occurrence of a known secret value with
/// <c>***</c> in every message before it's written. Because <see cref="ProcessRunner"/> and every
/// step log through <see cref="WorkflowContext.Logger"/>, wrapping that one logger is enough to
/// redact both Loom's own log lines and anything a task (including subprocess stdout/stderr) writes.
/// </summary>
internal sealed class RedactingLogger(ILogger inner, IReadOnlyCollection<string> secretValues) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var redacted = Redact(formatter(state, exception));
        inner.Log(logLevel, eventId, redacted, exception, static (s, _) => s);
    }

    private string Redact(string message)
    {
        foreach (var secret in secretValues)
        {
            if (!string.IsNullOrEmpty(secret))
            {
                message = message.Replace(secret, "***", StringComparison.Ordinal);
            }
        }

        return message;
    }
}
