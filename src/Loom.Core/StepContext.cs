namespace Loom.Core;

/// <summary>The context handed to a single task invocation: its already variable-expanded inputs plus the shared workflow state.</summary>
public sealed class StepContext
{
    public required WorkflowContext Workflow { get; init; }

    public required string DisplayName { get; init; }

    public required IReadOnlyDictionary<string, string> Inputs { get; init; }

    /// <summary>The same inputs before <c>$(variable)</c> expansion, for a task that must parse an input's structure before substituting values into it.</summary>
    public IReadOnlyDictionary<string, string> RawInputs { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string GetRequiredInput(string key) =>
        Inputs.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new LoomTaskException($"Step '{DisplayName}' is missing required input '{key}'.");

    public string GetInput(string key, string defaultValue) =>
        Inputs.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : defaultValue;

    /// <summary>Reads a true/false input, ignoring case; anything else is an error rather than silently false.</summary>
    public bool GetBool(string key, bool defaultValue = false)
    {
        var value = GetInputOrDefault(key);
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return bool.TryParse(value, out var result)
            ? result
            : throw new LoomTaskException($"Step '{DisplayName}': input '{key}' must be 'true' or 'false', got '{value}'.");
    }

    public string? GetInputOrDefault(string key) => Inputs.GetValueOrDefault(key);
}
