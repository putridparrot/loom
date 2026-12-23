using System.Text.Json;
using System.Text.Json.Serialization;

namespace Loom.Core;

public static class LoomProjectLoader
{
    public static LoomProject Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new LoomException($"Project file not found: '{path}'.");
        }

        using var stream = File.OpenRead(path);

        LoomProject? project;
        try
        {
            // Source-generated, so it also works where reflection-based JSON is off, such as a *.loom.cs file-based app.
            project = JsonSerializer.Deserialize(stream, LoomProjectJson.Default.LoomProject);
        }
        catch (JsonException ex)
        {
            throw new LoomException($"Project file '{path}' is not valid JSON: {ex.Message}", ex);
        }

        if (project is null)
        {
            throw new LoomException($"Project file '{path}' is empty.");
        }

        var owner = $"Project file '{path}'";

        // "$schema" is how editors are pointed at a JSON schema; it means nothing to Loom.
        RejectUnknown(
            project.UnknownProperties?.Keys.Where(name => name != "$schema"),
            owner,
            "name, variables, secrets, parameters, userSecretsId, steps, targets, finally, defaultTarget, continueOnError, maxParallel, exportToCi, ciSummary, groupOutput");

        if (project.MaxParallel is < 1)
        {
            throw new LoomException($"{owner} has maxParallel {project.MaxParallel}; it must be at least 1.");
        }

        if (project.Steps.Count == 0 && project.Targets.Count == 0)
        {
            throw new LoomException($"{owner} defines no steps or targets.");
        }

        ReadSteps(project.Steps, owner);
        ReadSteps(project.Finally, $"{owner}: finally");

        foreach (var (name, parameter) in project.Parameters)
        {
            RejectUnknown(parameter.UnknownProperties?.Keys, $"{owner}: parameter '{name}'", "description, fromEnvironment, secret, default");
        }

        foreach (var (name, target) in project.Targets)
        {
            var targetOwner = $"{owner}: target '{name}'";
            RejectUnknown(target.UnknownProperties?.Keys, targetOwner, "description, dependsOn, parallel, when, requires, exclusive, confirm, matrix, incremental, steps, finally");

            if (target.Incremental is { } incremental)
            {
                RejectUnknown(incremental.UnknownProperties?.Keys, $"{targetOwner}: incremental", "inputs, outputs, variables");
                if (!incremental.Inputs.Any(p => !p.StartsWith('!')) || !incremental.Outputs.Any(p => !p.StartsWith('!')))
                {
                    throw new LoomException($"{targetOwner}: 'incremental' needs at least one input and one output pattern that isn't an exclude.");
                }
            }
            ReadSteps(target.Steps, targetOwner);
            ReadSteps(target.Finally, $"{targetOwner}: finally");

            ReadConditions(target.When, targetOwner);
        }

        return project;
    }

    private static void ReadConditions(Dictionary<string, LoomCondition>? conditions, string owner)
    {
        foreach (var (variable, condition) in conditions ?? [])
        {
            RejectUnknown(condition.UnknownProperties?.Keys, $"{owner}: condition on '{variable}'", "equals, notEquals");
            if ((condition.EqualTo is null) == (condition.NotEqualTo is null))
            {
                throw new LoomException($"{owner}: the condition on '{variable}' needs exactly one of 'equals' and 'notEquals'.");
            }
        }
    }

    private static void ReadSteps(List<TaskStep> steps, string owner)
    {
        foreach (var step in steps)
        {
            var stepOwner = $"{owner}: step '{step.DisplayName ?? step.Task}'";

            RejectUnknown(step.UnknownProperties?.Keys, stepOwner, "task, displayName, inputs, retries, retryDelaySeconds, timeoutSeconds, when, continueOnError");
            ReadInputs(step, stepOwner);
            ReadConditions(step.When, stepOwner);

            if (step.RetryDelaySeconds is { } seconds && !RetryBackoff.IsValid(TimeSpan.FromSeconds(seconds)))
            {
                throw new LoomException(
                    $"{stepOwner} has retryDelaySeconds {seconds}; it must be between 0 and {RetryBackoff.MaxDelay.TotalSeconds}.");
            }

            if (step.TimeoutSeconds is <= 0)
            {
                throw new LoomException($"{stepOwner} has timeoutSeconds {step.TimeoutSeconds}; it must be more than 0.");
            }
        }
    }

    private static void ReadInputs(TaskStep step, string owner)
    {
        foreach (var (name, value) in step.JsonInputs ?? [])
        {
            if (step.Inputs.ContainsKey(name) || step.ListInputs.ContainsKey(name))
            {
                throw new LoomException($"{owner} sets input '{name}' more than once (input names ignore case).");
            }

            if (value.ValueKind == JsonValueKind.Array)
            {
                step.ListInputs[name] = value.EnumerateArray()
                    .Select(item => Scalar(item) ?? throw new LoomException($"{owner}: input '{name}' can only list strings, numbers and true/false."))
                    .ToList();
            }
            else
            {
                step.Inputs[name] = Scalar(value)
                    ?? throw new LoomException($"{owner}: input '{name}' must be a string, number, true/false or an array of them.");
            }
        }

        step.JsonInputs = null;
    }

    private static string? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    private static void RejectUnknown(IEnumerable<string>? names, string owner, string validNames)
    {
        var unknown = names?.Order().ToList() ?? [];
        if (unknown.Count > 0)
        {
            throw new LoomException($"{owner} has unknown properties: {string.Join(", ", unknown)}. Valid properties: {validNames}.");
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(LoomProject))]
internal sealed partial class LoomProjectJson : JsonSerializerContext;
