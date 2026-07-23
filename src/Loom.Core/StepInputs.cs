namespace Loom.Core;

/// <summary>Fluent builder for a <see cref="Workflow"/> step's inputs.</summary>
public sealed class StepInputs
{
    internal Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public StepInputs Input(string key, string value)
    {
        Values[key] = value;
        return this;
    }
}
