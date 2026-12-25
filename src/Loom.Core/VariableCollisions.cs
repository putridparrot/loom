namespace Loom.Core;

/// <summary>A step a dry run would run, and what decides when it runs.</summary>
/// <param name="Location">Where it is, for the report, e.g. <c>[build]</c>.</param>
/// <param name="Step">The step.</param>
/// <param name="Target">Its target; null for the workflow's own finally steps, which run after everything else.</param>
/// <param name="IsParallel">Whether it runs alongside the target's other parallel steps.</param>
internal sealed record PlannedStep(string Location, StepDefinition Step, string? Target, bool IsParallel = false);

/// <summary>
/// Finds variables that more than one step sets, or that a step sets over a value the workflow
/// declares. The last write wins, so which steps have a fixed order decides whether that can be relied on.
/// </summary>
internal static class VariableCollisions
{
    /// <param name="steps">The steps in an order they could run in.</param>
    /// <param name="dependencies">Each planned target's own dependencies. One that isn't a key isn't in the plan, so nothing waits for it.</param>
    /// <param name="variables">The variables known when the run starts, for a variable name that uses them.</param>
    /// <param name="overrides">Values given with <c>--set</c> and the like, which no step replaces.</param>
    /// <param name="declared">The names the workflow gives a value, each with what it is: <c>variable</c> or <c>parameter</c>.</param>
    /// <returns>What may not give the value expected, then the variables that are only set again in a fixed order.</returns>
    public static (IReadOnlyList<string> Warnings, IReadOnlyList<string> SetInOrder) Find(
        IReadOnlyList<PlannedStep> steps,
        IReadOnlyDictionary<string, IReadOnlyList<string>> dependencies,
        IReadOnlyDictionary<string, string> variables,
        IReadOnlyDictionary<string, string> overrides,
        IReadOnlyDictionary<string, string> declared)
    {
        var setters = new List<(string Name, List<int> Steps)>();
        var replacing = new List<string>();
        for (var index = 0; index < steps.Count; index++)
        {
            var names = PlanCheck.VariablesSet(steps[index].Step, variables).Where(name => !overrides.ContainsKey(name)).ToList();
            foreach (var name in names)
            {
                var setter = setters.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
                if (setter.Steps is null)
                {
                    setters.Add((name, [index]));
                }
                else
                {
                    setter.Steps.Add(index);
                }
            }

            foreach (var kind in names.Where(declared.ContainsKey).GroupBy(name => declared[name]))
            {
                replacing.Add($"{Describe(index)} replaces the workflow's {kind.Key}{(kind.Count() == 1 ? "" : "s")} {string.Join(", ", kind)}. " +
                    (HasPrefix(index) ? "Set its variablePrefix, or rename the " : "Have it set another name, or rename the ") + $"{kind.Key}.");
            }
        }

        var waitsFor = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var inOrder = new List<string>();

        // A task often sets several variables, so those that the same steps set are reported together.
        foreach (var group in setters.Where(item => item.Steps.Count > 1).GroupBy(item => string.Join(",", item.Steps)))
        {
            var indexes = group.First().Steps;
            var names = string.Join(", ", group.Select(item => item.Name));
            var unordered = GroupsWithoutAnOrder(indexes);
            if (unordered.Count == 0)
            {
                inOrder.Add($"{names}: {string.Join(", then ", indexes.Select(Describe))}");
            }

            foreach (var together in unordered)
            {
                warnings.Add($"{names}: set by {string.Join(" and ", together.Select(Describe))}, which can run at the same time or in either order, so the value kept depends on timing. " +
                    (together.All(HasPrefix) ? "Give each its own variablePrefix" : "Have each set its own name") + ", or make one run after the other.");
            }
        }

        return ([.. warnings, .. replacing], inOrder);

        string Describe(int index) => $"{steps[index].Location} {VariableExpander.ExpandOrDefault(steps[index].Step.DisplayName, variables)}";

        bool HasPrefix(int index) => TaskInputs.Describe(steps[index].Step.Task).Any(input => input.Name == "variablePrefix");

        // The steps that have no order between them, as groups; a step with a fixed place among the others is in none.
        List<List<int>> GroupsWithoutAnOrder(List<int> indexes)
        {
            var groups = new List<List<int>>();
            foreach (var index in indexes)
            {
                var joined = groups.Where(group => group.Any(other => HaveNoOrder(steps[other], steps[index]))).ToList();
                groups.RemoveAll(joined.Contains);
                groups.Add([.. joined.SelectMany(group => group).Order(), index]);
            }

            return groups.Where(group => group.Count > 1).ToList();
        }

        bool HaveNoOrder(PlannedStep a, PlannedStep b)
        {
            if (a.Target is null || b.Target is null)
            {
                return false;
            }

            return string.Equals(a.Target, b.Target, StringComparison.OrdinalIgnoreCase)
                ? a.IsParallel && b.IsParallel
                : !WaitsFor(a.Target).Contains(b.Target) && !WaitsFor(b.Target).Contains(a.Target);
        }

        // Every target that has finished before this one starts. A run starts a target as soon as its
        // dependencies are done, so two targets in different waves can still run at the same time.
        HashSet<string> WaitsFor(string target)
        {
            if (!waitsFor.TryGetValue(target, out var all))
            {
                all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var dependency in dependencies[target].Where(dependencies.ContainsKey))
                {
                    all.Add(dependency);
                    all.UnionWith(WaitsFor(dependency));
                }

                waitsFor[target] = all;
            }

            return all;
        }
    }
}
