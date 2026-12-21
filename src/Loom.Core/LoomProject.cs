using System.Text.Json;
using System.Text.Json.Serialization;

namespace Loom.Core;

/// <summary>A single step in a workflow: which registered task to run, and its inputs.</summary>
public sealed class TaskStep
{
    /// <summary>Name of the registered <see cref="ITask"/> to invoke, e.g. "transform-config".</summary>
    public required string Task { get; init; }

    /// <summary>Optional human-readable label shown in logs; supports <c>$(variable)</c> expansion. Defaults to <see cref="Task"/>.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Task-specific inputs; values support <c>$(variable)</c> expansion.</summary>
    public Dictionary<string, string> Inputs { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Extra attempts on top of the first if the step throws.</summary>
    public int Retries { get; init; }

    /// <summary>Seconds to wait before the first retry, doubling before each later one up to five minutes. Omit to retry immediately.</summary>
    public int? RetryDelaySeconds { get; init; }

    /// <summary>Max seconds per attempt; a timed-out attempt is treated like a thrown exception (retried if attempts remain, its child process killed). Omit for no timeout.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>Properties that match nothing above; <see cref="LoomProjectLoader"/> rejects them.</summary>
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>The deserialized shape of a <c>*.loom.json</c> project file: an ordered pipeline of steps plus default variables.</summary>
public sealed class LoomProject
{
    public string? Name { get; init; }

    /// <summary>Default variable values; a CLI <c>--set</c>/<c>--environment</c> override of the same key wins.</summary>
    public Dictionary<string, string> Variables { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names of entries in <see cref="Variables"/> (or overridden via <c>--set</c>) whose resolved value should be redacted wherever Loom logs.</summary>
    public List<string> Secrets { get; init; } = new();

    public List<TaskStep> Steps { get; init; } = new();

    /// <summary>Properties that match nothing above; <see cref="LoomProjectLoader"/> rejects them.</summary>
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}
