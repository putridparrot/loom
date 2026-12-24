using System.Text.Json;
using System.Text.RegularExpressions;

namespace Loom.Core;

public sealed partial class Workflow
{
    /// <summary>
    /// Builds a workflow from a <c>*.loom.json</c> project, looking each step's task up by name, so
    /// it runs on the same engine as a C# workflow. An unknown task fails here, before anything runs.
    /// </summary>
    public static Workflow FromProject(LoomProject project, ITaskRegistry tasks)
    {
        var workflow = new Workflow(string.IsNullOrWhiteSpace(project.Name) ? "loom" : project.Name);

        foreach (var (key, value) in project.Variables)
        {
            workflow.WithVariable(key, value);
        }

        foreach (var key in project.Secrets)
        {
            workflow.WithSecret(key);
        }

        foreach (var (name, parameter) in project.Parameters)
        {
            workflow.WithParameter(name, parameter.Description, parameter.FromEnvironment, parameter.Secret, parameter.Default);
        }

        if (project.UserSecretsId is not null)
        {
            workflow.WithUserSecrets(project.UserSecretsId);
        }

        workflow.ContinueOnError(project.ContinueOnError);
        workflow.ExportToCi([.. project.ExportToCi]);
        workflow.CiSummary(project.CiSummary);
        workflow.GroupOutput(project.GroupOutput);
        workflow.AffectsEverything([.. project.AffectsEverything]);
        workflow.DefinedIn(project.SourceFiles);

        foreach (var (name, hook) in project.Hooks)
        {
            workflow.Hook(name, hook.Targets, hook.Restage);
        }

        if (project.MaxParallel is { } maxParallel)
        {
            workflow.MaxParallel(maxParallel);
        }

        if (project.Steps.Count > 0)
        {
            AddSteps(workflow.GetOrAddDefaultTarget(), project.Steps, tasks);
        }

        foreach (var (name, target) in project.Targets)
        {
            if (target.Matrix is null)
            {
                workflow.Target(name, t => ConfigureTarget(t, name, target, tasks, NoMatrix(name)));
                continue;
            }

            var matrix = target.Matrix;
            workflow.Matrix(
                name,
                axes => DefineMatrix(axes, name, matrix),
                (t, cell) => ConfigureTarget(t, $"{name}-{cell.Suffix}", target, tasks, value => FillMatrix(name, value, cell)));
        }

        if (project.Finally.Count > 0)
        {
            workflow.Finally(f => AddSteps(f, project.Finally, tasks));
        }

        if (project.DefaultTarget is not null)
        {
            workflow.DefaultTarget(project.DefaultTarget);
        }

        return workflow;
    }

    /// <summary>
    /// Sets a target up from its JSON, passing every piece of text through <paramref name="fill"/>,
    /// which puts a matrix combination's values in for <c>$(matrix.axis)</c>.
    /// </summary>
    private static void ConfigureTarget(TargetBuilder t, string name, LoomTarget target, ITaskRegistry tasks, Func<string, string> fill)
    {
        if (target.Description is not null)
        {
            t.Description(fill(target.Description));
        }

        t.DependsOn([.. target.DependsOn.Select(fill)]);
        t.Requires([.. target.Requires.Select(fill)]);
        t.Exclusive([.. target.Exclusive.Select(fill)]);
        t.Paths([.. target.Paths.Select(fill)]);
        t.IncludedFrom = target.IncludedFrom;
        if (target.Project is not null)
        {
            t.Project(fill(target.Project));
        }

        switch (target.Confirm)
        {
            case null:
            case { ValueKind: JsonValueKind.False or JsonValueKind.Null }:
                break;
            case { ValueKind: JsonValueKind.True }:
                t.RequireConfirmation();
                break;
            case { ValueKind: JsonValueKind.String } message:
                t.RequireConfirmation(fill(message.GetString()!));
                break;
            default:
                throw new LoomException($"Target '{name}': 'confirm' must be true, false or the question to ask.");
        }

        if (target.Parallel)
        {
            t.Parallel();
        }

        if (target.When is { Count: > 0 } when)
        {
            var conditions = Fill(when, fill);
            t.When(context => conditions.All(condition => Holds($"target '{name}'", condition.Key, condition.Value, context)));
        }

        if (target.Incremental is { } incremental)
        {
            t.Incremental(
                [.. incremental.Inputs.Select(fill)],
                [.. incremental.Outputs.Select(fill)],
                [.. incremental.Variables.Select(fill)]);
        }

        AddSteps(t, target.Steps, tasks, fill);

        if (target.Finally.Count > 0)
        {
            t.Finally(f => AddSteps(f, target.Finally, tasks, fill));
        }
    }

    private static Dictionary<string, LoomCondition> Fill(Dictionary<string, LoomCondition> conditions, Func<string, string> fill) =>
        conditions.ToDictionary(
            condition => condition.Key,
            condition => new LoomCondition
            {
                EqualTo = condition.Value.EqualTo is null ? null : fill(condition.Value.EqualTo),
                NotEqualTo = condition.Value.NotEqualTo is null ? null : fill(condition.Value.NotEqualTo),
            },
            StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\$\(matrix\.([^)]*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex MatrixValue();

    private static Func<string, string> NoMatrix(string target) => value =>
        MatrixValue().Match(value) is { Success: true } match
            ? throw new LoomException($"Target '{target}' uses {match.Value}, but it has no 'matrix'.")
            : value;

    private static string FillMatrix(string target, string value, MatrixCell cell) =>
        MatrixValue().Replace(value, match => cell.TryGetValue(match.Groups[1].Value, out var axisValue)
            ? axisValue
            : throw new LoomException(
                $"Target '{target}' uses {match.Value}, but its matrix has no axis '{match.Groups[1].Value}' (it has {string.Join(", ", cell.Keys)})."));

    private static void DefineMatrix(MatrixBuilder axes, string target, Dictionary<string, JsonElement> matrix)
    {
        List<Dictionary<string, string>> exclusions = [];
        foreach (var (key, element) in matrix)
        {
            if (string.Equals(key, "exclude", StringComparison.OrdinalIgnoreCase))
            {
                exclusions = ReadExclusions(target, element);
                continue;
            }

            if (element.ValueKind != JsonValueKind.Array || element.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String))
            {
                throw new LoomException($"Target '{target}': matrix axis '{key}' must be a list of values, e.g. [\"net8.0\", \"net10.0\"].");
            }

            axes.Axis(key, [.. element.EnumerateArray().Select(value => value.GetString()!)]);
        }

        foreach (var exclusion in exclusions)
        {
            var unknown = exclusion.Keys.FirstOrDefault(axis => !axes.AxisNames.Contains(axis, StringComparer.OrdinalIgnoreCase));
            if (unknown is not null)
            {
                throw new LoomException(
                    $"Target '{target}': a matrix 'exclude' entry names '{unknown}', which isn't one of its axes ({string.Join(", ", axes.AxisNames)}).");
            }

            axes.Exclude(cell => exclusion.All(pair => string.Equals(cell[pair.Key], pair.Value, StringComparison.OrdinalIgnoreCase)));
        }
    }

    private static List<Dictionary<string, string>> ReadExclusions(string target, JsonElement element)
    {
        var error = $"Target '{target}': matrix 'exclude' must be a list of combinations, e.g. [{{ \"os\": \"windows\", \"framework\": \"net8.0\" }}].";
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new LoomException(error);
        }

        List<Dictionary<string, string>> exclusions = [];
        foreach (var entry in element.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.EnumerateObject().Any()
                || entry.EnumerateObject().Any(pair => pair.Value.ValueKind != JsonValueKind.String))
            {
                throw new LoomException(error);
            }

            exclusions.Add(entry.EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.GetString()!, StringComparer.OrdinalIgnoreCase));
        }

        return exclusions;
    }

    private static void AddSteps(TargetBuilder target, List<TaskStep> steps, ITaskRegistry tasks, Func<string, string>? fill = null)
    {
        fill ??= static value => value;
        foreach (var step in steps)
        {
            var displayName = fill(string.IsNullOrWhiteSpace(step.DisplayName) ? step.Task : step.DisplayName);
            var conditions = step.When is { Count: > 0 } when ? Fill(when, fill) : null;
            target.Step(
                displayName,
                tasks.Resolve(step.Task),
                inputs =>
                {
                    foreach (var (key, value) in step.Inputs)
                    {
                        inputs.Input(key, fill(value));
                    }

                    foreach (var (key, values) in step.ListInputs)
                    {
                        inputs.Input(key, values.Select(fill));
                    }
                },
                step.Retries,
                step.TimeoutSeconds is { } timeout ? TimeSpan.FromSeconds(timeout) : null,
                step.RetryDelaySeconds is { } delay ? TimeSpan.FromSeconds(delay) : null,
                when: conditions is null ? null : context => conditions.All(condition => Holds($"step '{displayName}'", condition.Key, condition.Value, context)),
                continueOnError: step.ContinueOnError);
        }
    }

    private static bool Holds(string owner, string variable, LoomCondition condition, WorkflowContext context)
    {
        if (!context.Variables.TryGetValue(variable, out var value))
        {
            throw new LoomException($"The condition on {owner} uses variable '{variable}', which is not defined.");
        }

        return condition.EqualTo is not null
            ? string.Equals(value, condition.EqualTo, StringComparison.OrdinalIgnoreCase)
            : !string.Equals(value, condition.NotEqualTo, StringComparison.OrdinalIgnoreCase);
    }
}
