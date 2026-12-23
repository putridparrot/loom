namespace Loom.Core;

/// <summary>
/// Replaces known secret values with <c>***</c>. Shared by everything that writes text a user
/// or CI system can see: the logger, Azure Pipelines annotations, dry-run plans, and errors.
/// Safe to use from concurrent steps.
/// </summary>
internal sealed class SecretRedactor
{
    /// <summary>Shorter lines of a multi-line secret ("{", "},") reveal nothing, and redacting them would garble unrelated output.</summary>
    private const int MinimumLineLength = 4;

    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyDictionary<string, string>? _variables;
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    /// <summary>Everything to replace, longest first. Swapped as a whole, never modified in place.</summary>
    private volatile string[] _patterns = [];

    public SecretRedactor(IEnumerable<string?> values)
    {
        foreach (var value in values)
        {
            Add(value);
        }
    }

    /// <summary>
    /// Redacts the values of the named variables, including one a step only sets (or changes) while
    /// the workflow is running.
    /// </summary>
    public SecretRedactor(IEnumerable<string> names, IReadOnlyDictionary<string, string> variables)
    {
        _names.UnionWith(names);
        _variables = variables;
        AddCurrentValues();
    }

    public bool IsSecret(string variableName)
    {
        lock (_lock)
        {
            return _names.Contains(variableName);
        }
    }

    /// <summary>
    /// Makes <paramref name="variableName"/> a secret while the workflow runs, and redacts
    /// <paramref name="value"/> from now on, before anyone can set or print it. Without a value, the
    /// variable's own is redacted once it is set.
    /// </summary>
    public void MarkSecret(string variableName, string? value = null)
    {
        lock (_lock)
        {
            _names.Add(variableName);
        }

        Add(value);
    }

    public string Redact(string text)
    {
        AddCurrentValues();

        foreach (var pattern in _patterns)
        {
            text = text.Replace(pattern, "***", StringComparison.Ordinal);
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

    private void AddCurrentValues()
    {
        if (_variables is null)
        {
            return;
        }

        string[] names;
        lock (_lock)
        {
            names = [.. _names];
        }

        foreach (var name in names)
        {
            if (_variables.TryGetValue(name, out var value))
            {
                Add(value);
            }
        }
    }

    private void Add(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        lock (_lock)
        {
            // Earlier values stay redacted: a secret that has been replaced may still be printed.
            if (!_known.Add(value))
            {
                return;
            }

            // Longest first: otherwise a secret that is a prefix of another would be replaced
            // inside it, leaving the rest of the longer secret readable.
            _patterns = _patterns
                .Append(value)
                .Concat(LinesOf(value))
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(pattern => pattern.Length)
                .ToArray();
        }
    }

    /// <summary>Process output is logged a line at a time, so a multi-line secret (a PEM key, say) never appears whole.</summary>
    private static IEnumerable<string> LinesOf(string value) =>
        value.IndexOfAny(['\r', '\n']) < 0
            ? []
            : value
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(line => line.Length >= MinimumLineLength && line.Any(char.IsLetterOrDigit));
}
