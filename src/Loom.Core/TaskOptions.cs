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

        var unknown = context.Inputs.Keys.Concat(context.ListInputs.Keys).Where(key => !_names.Contains(key)).Order().ToList();
        if (unknown.Count > 0)
        {
            throw new LoomTaskException(
                $"Step '{context.DisplayName}' has unknown input(s): {string.Join(", ", unknown)}. Valid inputs: {string.Join(", ", names)}.");
        }
    }

    public string GetRequired(string name, InputString property) =>
        Find(name, property) ?? throw new LoomTaskException($"Step '{_context.DisplayName}' is missing required input '{name}'.");

    public string Get(string name, InputString property, string defaultValue) => Find(name, property) ?? defaultValue;

    /// <summary>The option's value, or null when it isn't set.</summary>
    public string? GetOptional(string name, InputString property) => Find(name, property);

    /// <summary>
    /// A list option, from the property, a list input, or a single string input. A string becomes
    /// one item unless <paramref name="splitString"/> is given, which splits it before its
    /// <c>$(name)</c> tokens are expanded, so a value never adds items. Empty when not set.
    /// </summary>
    public IReadOnlyList<string> GetList(string name, IReadOnlyList<InputString>? property, Func<string, IReadOnlyList<string>>? splitString = null)
    {
        CheckOneSource(name, property is not null);

        if (property is not null)
        {
            return property.SelectMany(item => HookFileList.ExpandItem(item.Template ?? "", _context.HookFiles, _context.Workflow.Variables)).ToList();
        }

        if (_context.ListInputs.TryGetValue(name, out var list))
        {
            return list;
        }

        if (!_context.Inputs.TryGetValue(name, out var value))
        {
            return [];
        }

        if (splitString is null)
        {
            return string.IsNullOrWhiteSpace(value) ? []
                : _context.HookFiles is not null && HookFileList.IsUsedIn(value) ? HookFileList.ExpandItem(value, _context.HookFiles, _context.Workflow.Variables).ToList()
                : [value];
        }

        // A context built without raw inputs (a unit test) only has the expanded value.
        return _context.RawInputs.TryGetValue(name, out var raw)
            ? splitString(raw).SelectMany(item => HookFileList.ExpandItem(item, _context.HookFiles, _context.Workflow.Variables)).ToList()
            : splitString(value);
    }

    public IReadOnlyList<string> GetRequiredList(string name, IReadOnlyList<InputString>? property, Func<string, IReadOnlyList<string>>? splitString = null)
    {
        var list = GetList(name, property, splitString);
        return list.Count > 0 ? list : throw new LoomTaskException($"Step '{_context.DisplayName}' is missing required input '{name}'.");
    }

    /// <summary>
    /// Environment variables from a list of <c>KEY=VALUE</c> items (the value may contain <c>=</c>),
    /// or null when none are given.
    /// </summary>
    public IReadOnlyDictionary<string, string>? GetEnvironment(string name, IReadOnlyList<InputString>? property)
    {
        var items = GetList(name, property);
        if (items.Count == 0)
        {
            return null;
        }

        // Windows treats variable names as case-insensitive; elsewhere they are not.
        var variables = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var item in items)
        {
            var separator = item.IndexOf('=');
            if (separator <= 0)
            {
                throw new LoomTaskException($"Step '{_context.DisplayName}': '{name}' expects KEY=VALUE items, got '{item}'.");
            }

            variables[item[..separator]] = item[(separator + 1)..];
        }

        return variables;
    }

    public int? GetInt(string name, int? property)
    {
        CheckOneSource(name, property is not null);
        if (property is not null)
        {
            return property;
        }

        var value = _context.GetInputOrDefault(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var result)
            ? result
            : throw new LoomTaskException($"Step '{_context.DisplayName}': input '{name}' must be a whole number, got '{value}'.");
    }

    /// <summary>A list of whole numbers, from the property or a list (or comma-separated string) input. Empty when not set.</summary>
    public IReadOnlyList<int> GetIntList(string name, IReadOnlyList<int>? property)
    {
        CheckOneSource(name, property is not null);
        if (property is not null)
        {
            return property;
        }

        var items = GetList(name, null, value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return items.Select(item =>
                int.TryParse(item, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var result)
                    ? result
                    : throw new LoomTaskException($"Step '{_context.DisplayName}': input '{name}' must list whole numbers, got '{item}'."))
            .ToList();
    }

    public bool GetBool(string name, bool? property, bool defaultValue = false)
    {
        CheckOneSource(name, property is not null);
        return property ?? _context.GetBool(name, defaultValue);
    }

    /// <summary>A true/false option that may also be left unset (null), for a flag with three states.</summary>
    public bool? GetOptionalBool(string name, bool? property)
    {
        CheckOneSource(name, property is not null);
        return property ?? (string.IsNullOrWhiteSpace(_context.GetInputOrDefault(name)) ? null : _context.GetBool(name));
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

        if (propertySet && (_context.Inputs.ContainsKey(name) || _context.ListInputs.ContainsKey(name)))
        {
            throw new LoomTaskException($"Step '{_context.DisplayName}' sets '{name}' both as a property and as an input; use one.");
        }
    }
}
