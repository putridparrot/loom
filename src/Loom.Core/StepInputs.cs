namespace Loom.Core;

/// <summary>Fluent builder for a <see cref="Workflow"/> step's inputs.</summary>
public sealed class StepInputs
{
    internal Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal Dictionary<string, IReadOnlyList<string>> Lists { get; } = new(StringComparer.OrdinalIgnoreCase);

    public StepInputs Input(string key, string value)
    {
        Lists.Remove(key);
        Values[key] = value;
        return this;
    }

    /// <summary>A list input, e.g. <c>.Input("tag", ["app:latest", "app:$(version)"])</c>. Each item is expanded on its own.</summary>
    public StepInputs Input(string key, IEnumerable<string> values)
    {
        Values.Remove(key);
        Lists[key] = values.ToList();
        return this;
    }
}
