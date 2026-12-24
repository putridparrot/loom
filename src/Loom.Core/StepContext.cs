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

    /// <summary>The inputs given as lists (a JSON array, or <see cref="StepInputs.Input(string, IEnumerable{string})"/>), each item already expanded.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ListInputs { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// In a git hook, the files it's about that this step's target is about too, leaving out deleted ones:
    /// what <c>$(hook.files)</c> is in a list input. Relative to the folder the step runs in. Null in any
    /// other run, and in a hook that isn't about files.
    /// </summary>
    public IReadOnlyList<string>? HookFiles { get; init; }

    public string GetRequiredInput(string key) =>
        GetInputOrDefault(key) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new LoomTaskException($"Step '{DisplayName}' is missing required input '{key}'.");

    public string GetInput(string key, string defaultValue) =>
        GetInputOrDefault(key) is { } value && !string.IsNullOrWhiteSpace(value) ? value : defaultValue;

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

    /// <summary>Reads a single-value input; one given as a list is an error rather than silently missing.</summary>
    public string? GetInputOrDefault(string key) =>
        ListInputs.ContainsKey(key)
            ? throw new LoomTaskException($"Step '{DisplayName}': input '{key}' takes one value, not a list.")
            : HookFiles is not null && Inputs.TryGetValue(key, out var value) && HookFileList.IsUsedIn(value)
            ? throw new LoomTaskException($"Step '{DisplayName}': input '{key}' takes one value, but $({HookFileList.Files}) is a list of files.")
            : Inputs.GetValueOrDefault(key);
}
