namespace Loom.Core;

/// <summary>A problem <c>--dry-run</c> found in a step, or with <see cref="IsError"/> false, something it can't know until the run.</summary>
internal sealed record PlanFinding(string Location, string Message, bool IsError);

/// <summary>
/// Checks the steps a run would execute, in order, without running them: required inputs that
/// aren't given, inputs the task doesn't have, and <c>$(name)</c> references that nothing defines.
/// </summary>
internal static class PlanCheck
{
    /// <param name="steps">The steps in the order they'd run, each with where it is (e.g. its target) for the report.</param>
    /// <param name="variables">The variables and parameters known when the run starts.</param>
    /// <param name="inHook">Whether the run is a git hook's that is about files, so <c>$(hook.files)</c> is known.</param>
    public static List<PlanFinding> Check(IEnumerable<(string Location, StepDefinition Step)> steps, IReadOnlyDictionary<string, string> variables, bool inHook = false)
    {
        var findings = new List<PlanFinding>();
        var defined = new HashSet<string>(variables.Keys, StringComparer.OrdinalIgnoreCase);
        string? inlineStepBefore = null;
        if (inHook)
        {
            defined.Add(HookFileList.Files);
        }

        foreach (var (location, step) in steps)
        {
            var displayName = VariableExpander.ExpandOrDefault(step.DisplayName, variables);
            var where = $"{location} {displayName}";
            var inputs = new Dictionary<string, string>(step.Inputs, StringComparer.OrdinalIgnoreCase);
            var listInputs = new Dictionary<string, IReadOnlyList<string>>(
                step.ListInputs ?? new Dictionary<string, IReadOnlyList<string>>(), StringComparer.OrdinalIgnoreCase);

            foreach (var message in CheckInputs(step.Task, inputs, listInputs))
            {
                findings.Add(new PlanFinding(where, message, IsError: true));
            }

            foreach (var name in References(step, inputs, listInputs).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (defined.Contains(name))
                {
                    continue;
                }

                findings.Add(inlineStepBefore is not null
                    ? new PlanFinding(where, $"$({name}) is unknown until run: nothing defines it, but the inline step '{inlineStepBefore}' runs first and may set it.", IsError: false)
                    : new PlanFinding(where, $"$({name}) isn't defined: no variable, parameter or earlier step sets it. Set it with --set {name}=<value>, or write $$({name}) for the text itself.{HookFileList.Hint(name)}", IsError: true));
            }

            switch (step.Task)
            {
                case ISetsVariables:
                    defined.UnionWith(VariablesSet(step, variables));
                    break;
                case DelegateTask:
                    inlineStepBefore ??= displayName;
                    break;
            }
        }

        return findings;
    }

    /// <summary>The names of the variables a step says it sets (see <see cref="ISetsVariables"/>); none for an inline step, which can't say.</summary>
    public static IReadOnlyList<string> VariablesSet(StepDefinition step, IReadOnlyDictionary<string, string> variables) =>
        step.Task is ISetsVariables setter
            ? setter.VariablesSet(new Dictionary<string, string>(step.Inputs, StringComparer.OrdinalIgnoreCase))
                .Select(name => VariableExpander.ExpandOrDefault(name, variables))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];

    // The same rules TaskOptions applies when the step runs, for a task that describes its inputs.
    private static IEnumerable<string> CheckInputs(ITask task, Dictionary<string, string> inputs, Dictionary<string, IReadOnlyList<string>> listInputs)
    {
        var described = TaskInputs.DescribeWithProperties(task);
        if (described.Count == 0)
        {
            yield break;
        }

        var names = described.Select(input => input.Descriptor.Name).ToList();
        var unknown = inputs.Keys.Concat(listInputs.Keys)
            .Where(key => !names.Contains(key, StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (unknown.Count > 0)
        {
            yield return $"unknown input(s): {string.Join(", ", unknown)}. Valid inputs: {string.Join(", ", names)}.";
        }

        foreach (var (descriptor, property) in described)
        {
            var propertySet = IsSet(property.GetValue(task));
            var inputGiven = inputs.ContainsKey(descriptor.Name) || listInputs.ContainsKey(descriptor.Name);
            if (propertySet && inputGiven)
            {
                yield return $"sets '{descriptor.Name}' both as a property and as an input; use one.";
            }
            else if (descriptor.Required && !propertySet && !HasValue(descriptor.Name))
            {
                yield return $"missing required input '{descriptor.Name}'.";
            }
        }

        bool HasValue(string name) =>
            (inputs.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
            || (listInputs.TryGetValue(name, out var list) && list.Count > 0);
    }

    private static bool IsSet(object? value) => value switch
    {
        InputString text => text.IsSet,
        IReadOnlyList<InputString> list => list.Count > 0,
        _ => value is not null,
    };

    // Every $(name) a real run would expand for this step: its display name, its inputs, and its task's text options.
    internal static IEnumerable<string> References(StepDefinition step) =>
        References(step, step.Inputs, step.ListInputs ?? new Dictionary<string, IReadOnlyList<string>>());

    private static IEnumerable<string> References(StepDefinition step, IReadOnlyDictionary<string, string> inputs, IReadOnlyDictionary<string, IReadOnlyList<string>> listInputs)
    {
        var templates = new List<string> { step.DisplayName };
        templates.AddRange(inputs.Values);
        templates.AddRange(listInputs.Values.SelectMany(items => items));

        foreach (var (_, property) in TaskInputs.DescribeWithProperties(step.Task))
        {
            switch (property.GetValue(step.Task))
            {
                case InputString text when text.Template is not null:
                    templates.Add(text.Template);
                    break;
                case IReadOnlyList<InputString> items:
                    templates.AddRange(items.Select(item => item.Template ?? ""));
                    break;
            }
        }

        return templates.SelectMany(VariableExpander.References);
    }
}
