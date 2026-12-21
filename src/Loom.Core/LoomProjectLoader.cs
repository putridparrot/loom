using System.Text.Json;

namespace Loom.Core;

public static class LoomProjectLoader
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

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
            project = JsonSerializer.Deserialize<LoomProject>(stream, SerializerOptions);
        }
        catch (JsonException ex)
        {
            throw new LoomException($"Project file '{path}' is not valid JSON: {ex.Message}", ex);
        }

        if (project is null)
        {
            throw new LoomException($"Project file '{path}' is empty.");
        }

        // "$schema" is how editors are pointed at a JSON schema; it means nothing to Loom.
        RejectUnknown(
            project.UnknownProperties?.Keys.Where(name => name != "$schema"),
            $"Project file '{path}'",
            "name, variables, secrets, steps");

        if (project.Steps.Count == 0)
        {
            throw new LoomException($"Project file '{path}' defines no steps.");
        }

        foreach (var step in project.Steps)
        {
            RejectUnknown(
                step.UnknownProperties?.Keys,
                $"Project file '{path}': step '{step.DisplayName ?? step.Task}'",
                "task, displayName, inputs, retries, retryDelaySeconds, timeoutSeconds");

            if (step.RetryDelaySeconds is { } seconds && !RetryBackoff.IsValid(TimeSpan.FromSeconds(seconds)))
            {
                throw new LoomException(
                    $"Project file '{path}': step '{step.DisplayName ?? step.Task}' has retryDelaySeconds {seconds}; it must be between 0 and {RetryBackoff.MaxDelay.TotalSeconds}.");
            }
        }

        return project;
    }

    private static void RejectUnknown(IEnumerable<string>? names, string owner, string validNames)
    {
        var unknown = names?.Order().ToList() ?? [];
        if (unknown.Count > 0)
        {
            throw new LoomException($"{owner} has unknown properties: {string.Join(", ", unknown)}. Valid properties: {validNames}.");
        }
    }
}
