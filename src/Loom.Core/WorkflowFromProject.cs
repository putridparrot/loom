using System.Text.Json;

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
            workflow.Target(name, t =>
            {
                if (target.Description is not null)
                {
                    t.Description(target.Description);
                }

                t.DependsOn([.. target.DependsOn]);
                t.Requires([.. target.Requires]);
                t.Exclusive([.. target.Exclusive]);

                switch (target.Confirm)
                {
                    case null:
                    case { ValueKind: JsonValueKind.False or JsonValueKind.Null }:
                        break;
                    case { ValueKind: JsonValueKind.True }:
                        t.RequireConfirmation();
                        break;
                    case { ValueKind: JsonValueKind.String } message:
                        t.RequireConfirmation(message.GetString());
                        break;
                    default:
                        throw new LoomException($"Target '{name}': 'confirm' must be true, false or the question to ask.");
                }

                if (target.Parallel)
                {
                    t.Parallel();
                }

                if (target.When is { Count: > 0 } conditions)
                {
                    t.When(context => conditions.All(condition => Holds($"target '{name}'", condition.Key, condition.Value, context)));
                }

                if (target.Incremental is { } incremental)
                {
                    t.Incremental(incremental.Inputs, incremental.Outputs, incremental.Variables);
                }

                AddSteps(t, target.Steps, tasks);

                if (target.Finally.Count > 0)
                {
                    t.Finally(f => AddSteps(f, target.Finally, tasks));
                }
            });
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

    private static void AddSteps(TargetBuilder target, List<TaskStep> steps, ITaskRegistry tasks)
    {
        foreach (var step in steps)
        {
            var displayName = string.IsNullOrWhiteSpace(step.DisplayName) ? step.Task : step.DisplayName;
            var conditions = step.When is { Count: > 0 } when ? when : null;
            target.Step(
                displayName,
                tasks.Resolve(step.Task),
                inputs =>
                {
                    foreach (var (key, value) in step.Inputs)
                    {
                        inputs.Input(key, value);
                    }

                    foreach (var (key, values) in step.ListInputs)
                    {
                        inputs.Input(key, values);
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
