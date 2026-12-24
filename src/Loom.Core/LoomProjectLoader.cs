using System.Text.Json;
using System.Text.Json.Serialization;

namespace Loom.Core;

public static class LoomProjectLoader
{
    private const string ProjectProperties =
        "name, include, affectsEverything, hooks, variables, secrets, parameters, userSecretsId, steps, targets, finally, defaultTarget, continueOnError, maxParallel, exportToCi, ciSummary, groupOutput";

    /// <summary>What an included file may hold: the rest are settings for the whole run, which only the main project file gives.</summary>
    private static readonly HashSet<string> IncludedProperties = new(StringComparer.Ordinal) { "$schema", "include", "variables", "secrets", "parameters", "targets" };

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    /// <summary>The files on the way to the one being loaded, to catch a cycle, and every file loaded, so one reached twice is merged once.</summary>
    private sealed class Includes
    {
        public List<string> Chain { get; } = [];

        public HashSet<string> Loaded { get; } = new(PathComparer);
    }

    public static LoomProject Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new LoomException($"Project file not found: '{path}'.");
        }

        var fullPath = Path.GetFullPath(path);
        var includes = new Includes();
        includes.Loaded.Add(fullPath);
        var project = Load(path, fullPath, included: false, includes);

        if (project.Steps.Count == 0 && project.Targets.Count == 0)
        {
            throw new LoomException($"Project file '{path}' defines no steps or targets.");
        }

        project.SourceFiles = [.. includes.Loaded];
        return project;
    }

    private static LoomProject Load(string path, string fullPath, bool included, Includes includes)
    {
        var json = File.ReadAllBytes(fullPath);

        LoomProject? project;
        try
        {
            // Source-generated, so it also works where reflection-based JSON is off, such as a *.loom.cs file-based app.
            project = JsonSerializer.Deserialize(json, LoomProjectJson.Default.LoomProject);
        }
        catch (JsonException ex)
        {
            throw new LoomException($"{(included ? "Included file" : "Project file")} '{path}' is not valid JSON: {ex.Message}", ex);
        }

        var owner = $"{(included ? "Included file" : "Project file")} '{path}'";
        if (project is null)
        {
            throw new LoomException($"{owner} is empty.");
        }

        // "$schema" is how editors are pointed at a JSON schema; it means nothing to Loom.
        RejectUnknown(project.UnknownProperties?.Keys.Where(name => name != "$schema"), owner, ProjectProperties);

        if (included)
        {
            RejectRunSettings(json, owner);
        }

        if (project.MaxParallel is < 1)
        {
            throw new LoomException($"{owner} has maxParallel {project.MaxParallel}; it must be at least 1.");
        }

        if (project.AffectsEverything.Any(string.IsNullOrWhiteSpace)
            || (project.AffectsEverything.Count > 0 && project.AffectsEverything.All(pattern => pattern.StartsWith('!'))))
        {
            throw new LoomException($"{owner}: 'affectsEverything' needs at least one pattern that isn't an exclude, and none that is empty.");
        }

        ReadSteps(project.Steps, owner);
        ReadSteps(project.Finally, $"{owner}: finally");

        foreach (var (name, hook) in project.Hooks)
        {
            RejectUnknown(hook.UnknownProperties?.Keys, $"{owner}: hook '{name}'", "targets, restage");
        }

        foreach (var (name, parameter) in project.Parameters)
        {
            RejectUnknown(parameter.UnknownProperties?.Keys, $"{owner}: parameter '{name}'", "description, fromEnvironment, secret, default");
        }

        foreach (var (name, target) in project.Targets)
        {
            var targetOwner = $"{owner}: target '{name}'";
            RejectUnknown(target.UnknownProperties?.Keys, targetOwner, "description, dependsOn, parallel, when, requires, exclusive, paths, project, confirm, matrix, incremental, steps, finally");

            if (target.Paths.Any(string.IsNullOrWhiteSpace))
            {
                throw new LoomException($"{targetOwner}: 'paths' has an empty pattern.");
            }

            if (target.Project is not null && string.IsNullOrWhiteSpace(target.Project))
            {
                throw new LoomException($"{targetOwner}: 'project' is empty.");
            }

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
            target.Source = path;
            target.IncludedFrom = included ? fullPath : null;
        }

        if (project.Include.Count > 0)
        {
            includes.Chain.Add(fullPath);
            Merge(project, [.. project.Include.Select(include => Include(fullPath, owner, include, includes)).OfType<LoomProject>()]);
            includes.Chain.RemoveAt(includes.Chain.Count - 1);
        }

        return project;
    }

    /// <summary>Loads one of a file's includes, or returns null for a file already merged in by another include.</summary>
    private static LoomProject? Include(string fullPath, string owner, string include, Includes includes)
    {
        if (string.IsNullOrWhiteSpace(include))
        {
            throw new LoomException($"{owner} has an empty 'include' entry.");
        }
        var includedFullPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(fullPath)!, include));

        var loop = includes.Chain.FindIndex(file => PathComparer.Equals(file, includedFullPath));
        if (loop >= 0)
        {
            var cycle = includes.Chain.Skip(loop).Append(includedFullPath).Select(Path.GetFileName);
            throw new LoomException($"{owner} includes '{include}', which leads back to itself: {string.Join(" -> ", cycle)}.");
        }

        if (!includes.Loaded.Add(includedFullPath))
        {
            return null;
        }

        if (!File.Exists(includedFullPath))
        {
            throw new LoomException($"{owner} includes '{include}', which isn't there ({includedFullPath}).");
        }

        return Load(includedFullPath, includedFullPath, included: true, includes);
    }

    /// <summary>
    /// Takes the included files' variables, secrets, parameters and targets into
    /// <paramref name="project"/>. Its own variables and parameters win, and a later include's win
    /// over an earlier one's; a target defined twice is an error.
    /// </summary>
    private static void Merge(LoomProject project, IReadOnlyList<LoomProject> included)
    {
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parameters = new Dictionary<string, LoomParameter>(StringComparer.OrdinalIgnoreCase);
        var targets = new Dictionary<string, LoomTarget>(StringComparer.OrdinalIgnoreCase);
        List<string> secrets = [];

        foreach (var source in included.Append(project))
        {
            foreach (var (name, value) in source.Variables)
            {
                variables[name] = value;
            }

            foreach (var (name, parameter) in source.Parameters)
            {
                parameters[name] = parameter;
            }

            secrets.AddRange(source.Secrets);

            foreach (var (name, target) in source.Targets)
            {
                if (targets.TryGetValue(name, out var existing))
                {
                    throw new LoomException($"Target '{name}' is defined in both '{existing.Source}' and '{target.Source}'.");
                }

                targets[name] = target;
            }
        }

        project.Variables = variables;
        project.Parameters = parameters;
        project.Secrets = [.. secrets.Distinct(StringComparer.OrdinalIgnoreCase)];
        project.Targets = targets;
        project.Include = [];
    }

    private static void RejectRunSettings(byte[] json, string owner)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var settings = document.RootElement.EnumerateObject()
            .Select(property => property.Name)
            .Where(name => !IncludedProperties.Contains(name))
            .ToList();

        if (settings.Count > 0)
        {
            throw new LoomException(
                $"{owner} sets {string.Join(", ", settings)}, which only the main project file can. An included file holds include, variables, secrets, parameters and targets.");
        }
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
