namespace Loom.Core;

/// <summary>The context handed to a single task invocation: its already variable-expanded inputs plus the shared workflow state.</summary>
public sealed class StepContext
{
    public required WorkflowContext Workflow { get; init; }

    public required string DisplayName { get; init; }

    public required IReadOnlyDictionary<string, string> Inputs { get; init; }

    public string GetRequiredInput(string key) =>
        Inputs.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new LoomTaskException($"Step '{DisplayName}' is missing required input '{key}'.");

    public string GetInput(string key, string defaultValue) =>
        Inputs.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : defaultValue;

    public string? GetInputOrDefault(string key) => Inputs.GetValueOrDefault(key);
}
