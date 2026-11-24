namespace Loom.Core;

/// <summary>
/// Replaces known secret values with <c>***</c>. Shared by everything that writes text a user
/// or CI system can see: the logger, Azure Pipelines annotations, dry-run plans, and errors.
/// </summary>
internal sealed class SecretRedactor
{
    private readonly string[] _values;

    public SecretRedactor(IEnumerable<string?> values)
    {
        // Longest first: otherwise a secret that is a prefix of another would be replaced
        // inside it, leaving the rest of the longer secret readable.
        _values = values
            .Where(value => !string.IsNullOrEmpty(value))
            .Select(value => value!)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(value => value.Length)
            .ToArray();
    }

    public bool HasSecrets => _values.Length > 0;

    public string Redact(string text)
    {
        foreach (var value in _values)
        {
            text = text.Replace(value, "***", StringComparison.Ordinal);
        }

        return text;
    }

    /// <summary>
    /// Returns <paramref name="exception"/> itself unless its text contains a secret, in which case
    /// returns a replacement carrying only redacted text, still a <see cref="LoomException"/> if and
    /// only if the original was.
    /// </summary>
    public Exception Redact(Exception exception)
    {
        var text = exception.ToString();
        if (string.Equals(Redact(text), text, StringComparison.Ordinal))
        {
            return exception;
        }

        return exception is LoomException
            ? new LoomTaskException(Redact(exception.Message))
            : new InvalidOperationException(Redact(text));
    }
}
