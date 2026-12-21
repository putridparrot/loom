namespace Loom.Core;

/// <summary>
/// Resolves a task's options from its typed properties (C#) and the step's string inputs (JSON,
/// or <see cref="StepInputs"/>). Setting the same option both ways, or giving an input the task
/// doesn't have, is an error rather than silently ignored.
/// </summary>
public sealed class TaskOptions
{
    private readonly StepContext _context;
    private readonly HashSet<string> _names;

    /// <param name="context">The step being run.</param>
    /// <param name="names">Every input name the task accepts.</param>
    public TaskOptions(StepContext context, params string[] names)
    {
        _context = context;
        _names = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);

        var unknown = context.Inputs.Keys.Where(key => !_names.Contains(key)).Order().ToList();
        if (unknown.Count > 0)
        {
            throw new LoomTaskException(
                $"Step '{context.DisplayName}' has unknown input(s): {string.Join(", ", unknown)}. Valid inputs: {string.Join(", ", names)}.");
        }
    }

    public string GetRequired(string name, InputString property) =>
        Find(name, property) ?? throw new LoomTaskException($"Step '{_context.DisplayName}' is missing required input '{name}'.");

    public string Get(string name, InputString property, string defaultValue) => Find(name, property) ?? defaultValue;

    public bool GetBool(string name, bool? property, bool defaultValue = false)
    {
        CheckOneSource(name, property is not null);
        return property ?? _context.GetBool(name, defaultValue);
    }

    private string? Find(string name, InputString property)
    {
        CheckOneSource(name, property.IsSet);
        var value = property.IsSet ? property.Expand(_context) : _context.GetInputOrDefault(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private void CheckOneSource(string name, bool propertySet)
    {
        if (!_names.Contains(name))
        {
            throw new ArgumentException($"'{name}' is not one of the names this {nameof(TaskOptions)} was created with.", nameof(name));
        }

        if (propertySet && _context.Inputs.ContainsKey(name))
        {
            throw new LoomTaskException($"Step '{_context.DisplayName}' sets '{name}' both as a property and as an input; use one.");
        }
    }
}
