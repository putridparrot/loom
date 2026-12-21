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

    /// <summary>Task-specific inputs; values support <c>$(variable)</c> expansion. In JSON, a string, number or true/false.</summary>
    [JsonIgnore]
    public Dictionary<string, string> Inputs { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Inputs given as lists (a JSON array); each item supports <c>$(variable)</c> expansion on its own.</summary>
    [JsonIgnore]
    public Dictionary<string, IReadOnlyList<string>> ListInputs { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The "inputs" object as read; <see cref="LoomProjectLoader"/> sorts it into <see cref="Inputs"/> and <see cref="ListInputs"/>.</summary>
    [JsonInclude, JsonPropertyName("inputs")]
    internal Dictionary<string, JsonElement>? JsonInputs { get; set; }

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

/// <summary>A comparison of one variable's value, ignoring case. Exactly one of the two is set.</summary>
public sealed class LoomCondition
{
    /// <summary>The variable must have this value.</summary>
    [JsonPropertyName("equals")]
    public string? EqualTo { get; init; }

    /// <summary>The variable must not have this value.</summary>
    [JsonPropertyName("notEquals")]
    public string? NotEqualTo { get; init; }

    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>A named group of steps in a <c>*.loom.json</c> project, as <see cref="Workflow.Target"/> is in C#.</summary>
public sealed class LoomTarget
{
    /// <summary>A one-line summary shown by <c>--list</c>.</summary>
    public string? Description { get; init; }

    /// <summary>Targets that run first, each at most once per run.</summary>
    public List<string> DependsOn { get; init; } = new();

    /// <summary>Run this target's steps concurrently instead of in order.</summary>
    public bool Parallel { get; init; }

    /// <summary>
    /// Only run the target when every entry holds, keyed by variable name. A target skipped this
    /// way isn't a failure; one that names an undefined variable fails.
    /// </summary>
    public Dictionary<string, LoomCondition>? When { get; init; }

    public List<TaskStep> Steps { get; init; } = new();

    /// <summary>Parameters this target needs, so they're required only when it runs. See <see cref="TargetBuilder.Requires"/>.</summary>
    public List<string> Requires { get; init; } = new();

    /// <summary>Skip the target when its inputs, outputs, variables and steps are unchanged since its last successful run. See <see cref="TargetBuilder.Incremental"/>.</summary>
    public LoomIncremental? Incremental { get; init; }

    /// <summary>Steps that run after <see cref="Steps"/> whatever happened, once one of them has started. See <see cref="TargetBuilder.Finally"/>.</summary>
    public List<TaskStep> Finally { get; init; } = new();

    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>What decides whether a target is up to date, as <see cref="TargetBuilder.Incremental"/> takes in C#.</summary>
public sealed class LoomIncremental
{
    /// <summary>File patterns relative to the working directory; a leading <c>!</c> excludes.</summary>
    public List<string> Inputs { get; init; } = new();

    /// <summary>File patterns for what the target produces.</summary>
    public List<string> Outputs { get; init; } = new();

    /// <summary>Variables whose values matter.</summary>
    public List<string> Variables { get; init; } = new();

    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>A value the run needs, as <see cref="Workflow.WithParameter"/> declares in C#.</summary>
public sealed class LoomParameter
{
    /// <summary>Shown by <c>--list</c>, and when the parameter is missing.</summary>
    public string? Description { get; init; }

    /// <summary>An environment variable to read the value from when <c>--set</c> doesn't give one.</summary>
    public string? FromEnvironment { get; init; }

    /// <summary>Redact the value wherever Loom logs.</summary>
    public bool Secret { get; init; }

    /// <summary>The value when it isn't set any other way. Omit to make the parameter required.</summary>
    public string? Default { get; init; }

    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>
/// The deserialized shape of a <c>*.loom.json</c> project file: steps and/or named targets, plus
/// default variables. Run it with <see cref="Workflow.FromProject"/>.
/// </summary>
public sealed class LoomProject
{
    public string? Name { get; init; }

    /// <summary>Default variable values; a CLI <c>--set</c>/<c>--environment</c> override of the same key wins.</summary>
    public Dictionary<string, string> Variables { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names of entries in <see cref="Variables"/> (or overridden via <c>--set</c>) whose resolved value should be redacted wherever Loom logs.</summary>
    public List<string> Secrets { get; init; } = new();

    /// <summary>Values the run needs, keyed by name; see <see cref="LoomParameter"/>. A name can't also be in <see cref="Variables"/>.</summary>
    public Dictionary<string, LoomParameter> Parameters { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Steps outside any target, which form a target named "default", as in C#.</summary>
    public List<TaskStep> Steps { get; init; } = new();

    public Dictionary<string, LoomTarget> Targets { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Steps that run after everything else, whatever happened. See <see cref="Workflow.Finally"/>.</summary>
    public List<TaskStep> Finally { get; init; } = new();

    /// <summary>What runs without <c>--target</c>. Not needed when there's only one target.</summary>
    public string? DefaultTarget { get; init; }

    /// <summary>Keep running what doesn't depend on a failure, and report every failure at the end. <c>--fail-fast</c> overrides it.</summary>
    public bool ContinueOnError { get; init; }

    /// <summary>At most this many steps at once. <c>--max-parallel</c> overrides it.</summary>
    public int? MaxParallel { get; init; }

    /// <summary>Properties that match nothing above; <see cref="LoomProjectLoader"/> rejects them.</summary>
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}
