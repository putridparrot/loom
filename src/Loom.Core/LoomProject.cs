using System.Text.Json;
using System.Text.Json.Serialization;

namespace Loom.Core;

/// <summary>A single step in a workflow: which registered task to run, and its inputs.</summary>
public sealed class TaskStep
{
    /// <summary>Name of the registered <see cref="ITask"/> to invoke, e.g. "transform-config".</summary>
    public required string Task { get; init; }

    /// <summary>Optional human-readable label shown in logs; supports <c>$(variable)</c> expansion. Defaults to <see cref="Task"/>.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Task-specific inputs; values support <c>$(variable)</c> expansion. In JSON, a string, number or true/false.</summary>
    [JsonIgnore]
    public Dictionary<string, string> Inputs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Inputs given as lists (a JSON array); each item supports <c>$(variable)</c> expansion on its own.</summary>
    [JsonIgnore]
    public Dictionary<string, IReadOnlyList<string>> ListInputs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The "inputs" object as read; <see cref="LoomProjectLoader"/> sorts it into <see cref="Inputs"/> and <see cref="ListInputs"/>.</summary>
    [JsonInclude, JsonPropertyName("inputs")]
    internal Dictionary<string, JsonElement>? JsonInputs { get; set; }

    /// <summary>Extra attempts on top of the first if the step throws.</summary>
    public int Retries { get; set; }

    /// <summary>Seconds to wait before the first retry, doubling before each later one up to five minutes. Omit to retry immediately.</summary>
    public int? RetryDelaySeconds { get; set; }

    /// <summary>Max seconds per attempt; a timed-out attempt is treated like a thrown exception (retried if attempts remain, its child process killed). Omit for no timeout.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>Run the step only when every condition holds, as a target's <c>when</c>.</summary>
    public Dictionary<string, LoomCondition>? When { get; set; }

    /// <summary>A failure is logged as a warning and doesn't fail the target.</summary>
    public bool ContinueOnError { get; set; }

    /// <summary>Properties that match nothing above; <see cref="LoomProjectLoader"/> rejects them.</summary>
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>A comparison of one variable's value, ignoring case. Exactly one of the two is set.</summary>
public sealed class LoomCondition
{
    /// <summary>The variable must have this value.</summary>
    [JsonPropertyName("equals")]
    public string? EqualTo { get; set; }

    /// <summary>The variable must not have this value.</summary>
    [JsonPropertyName("notEquals")]
    public string? NotEqualTo { get; set; }

    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>A named group of steps in a <c>*.loom.json</c> project, as <see cref="Workflow.Target"/> is in C#.</summary>
public sealed class LoomTarget
{
    /// <summary>The file the target came from, for an error naming it; set by <see cref="LoomProjectLoader"/>.</summary>
    internal string? Source { get; set; }

    /// <summary>A one-line summary shown by <c>--list</c>.</summary>
    public string? Description { get; set; }

    /// <summary>Targets that run first, each at most once per run.</summary>
    public List<string> DependsOn { get; set; } = new();

    /// <summary>Run this target's steps concurrently instead of in order.</summary>
    public bool Parallel { get; set; }

    /// <summary>
    /// Only run the target when every entry holds, keyed by variable name. A target skipped this
    /// way isn't a failure; one that names an undefined variable fails.
    /// </summary>
    public Dictionary<string, LoomCondition>? When { get; set; }

    public List<TaskStep> Steps { get; set; } = new();

    /// <summary>Parameters this target needs, so they're required only when it runs. See <see cref="TargetBuilder.Requires"/>.</summary>
    public List<string> Requires { get; set; } = new();

    /// <summary>Shared resources this target needs to itself: targets naming the same one never run at once. See <see cref="TargetBuilder.Exclusive"/>.</summary>
    public List<string> Exclusive { get; set; } = new();

    /// <summary>The files this target is about, for <c>--affected-since</c> and <c>--affected-files</c>. See <see cref="TargetBuilder.Paths"/>.</summary>
    public List<string> Paths { get; set; } = new();

    /// <summary>The .NET project this target is about: its folder and those of the projects it references. See <see cref="TargetBuilder.Project"/>.</summary>
    public string? Project { get; set; }

    /// <summary>The full path of the included file that defines the target; null for the main project's own.</summary>
    internal string? IncludedFrom { get; set; }

    /// <summary>
    /// Ask before running the target: <c>true</c>, or the question to show, e.g. <c>"Deploy $(version) to
    /// production?"</c>. See <see cref="TargetBuilder.RequireConfirmation"/>.
    /// </summary>
    public JsonElement? Confirm { get; set; }

    /// <summary>
    /// Make this a matrix: an axis name and its values each, as <see cref="Workflow.Matrix"/> takes in C#, and
    /// <c>"exclude"</c>, a list of combinations to leave out. <c>$(matrix.axis)</c> in the target is each
    /// combination's value.
    /// </summary>
    public Dictionary<string, JsonElement>? Matrix { get; set; }

    /// <summary>Skip the target when its inputs, outputs, variables and steps are unchanged since its last successful run. See <see cref="TargetBuilder.Incremental"/>.</summary>
    public LoomIncremental? Incremental { get; set; }

    /// <summary>Steps that run after <see cref="Steps"/> whatever happened, once one of them has started. See <see cref="TargetBuilder.Finally"/>.</summary>
    public List<TaskStep> Finally { get; set; } = new();

    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>What decides whether a target is up to date, as <see cref="TargetBuilder.Incremental"/> takes in C#.</summary>
public sealed class LoomIncremental
{
    /// <summary>File patterns relative to the working directory; a leading <c>!</c> excludes.</summary>
    public List<string> Inputs { get; set; } = new();

    /// <summary>File patterns for what the target produces.</summary>
    public List<string> Outputs { get; set; } = new();

    /// <summary>Variables whose values matter.</summary>
    public List<string> Variables { get; set; } = new();

    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>What a git hook runs, as <see cref="Workflow.Hook(string, string[])"/> takes in C#.</summary>
public sealed class LoomHook
{
    /// <summary>The targets to run, if the hook's files affect them.</summary>
    public List<string> Targets { get; set; } = new();

    /// <summary>For <c>pre-commit</c>: add what the targets change in the staged files to the commit.</summary>
    public bool Restage { get; set; }

    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>A value the run needs, as <see cref="Workflow.WithParameter"/> declares in C#.</summary>
public sealed class LoomParameter
{
    /// <summary>Shown by <c>--list</c>, and when the parameter is missing.</summary>
    public string? Description { get; set; }

    /// <summary>An environment variable to read the value from when <c>--set</c> doesn't give one.</summary>
    public string? FromEnvironment { get; set; }

    /// <summary>Redact the value wherever Loom logs.</summary>
    public bool Secret { get; set; }

    /// <summary>The value when it isn't set any other way. Omit to make the parameter required.</summary>
    public string? Default { get; set; }

    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}

/// <summary>
/// The deserialized shape of a <c>*.loom.json</c> project file: steps and/or named targets, plus
/// default variables. Run it with <see cref="Workflow.FromProject"/>.
/// </summary>
public sealed class LoomProject
{
    public string? Name { get; set; }

    /// <summary>
    /// Other files, relative to this one, whose variables, secrets, parameters and targets this
    /// project takes in. <see cref="LoomProjectLoader"/> merges them, so after loading it's empty.
    /// </summary>
    public List<string> Include { get; set; } = new();

    /// <summary>Git hooks and the targets each runs, keyed by the hook's name. See <see cref="Workflow.Hook(string, string[])"/>.</summary>
    public Dictionary<string, LoomHook> Hooks { get; set; } = new(StringComparer.Ordinal);

    /// <summary>File patterns that matter to every target, as <see cref="Workflow.AffectsEverything"/>.</summary>
    public List<string> AffectsEverything { get; set; } = new();

    /// <summary>The full paths of the project file and everything it includes; set by <see cref="LoomProjectLoader"/>.</summary>
    internal IReadOnlyList<string> SourceFiles { get; set; } = [];

    /// <summary>Default variable values; a CLI <c>--set</c>/<c>--environment</c> override of the same key wins.</summary>
    public Dictionary<string, string> Variables { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names of entries in <see cref="Variables"/> (or overridden via <c>--set</c>) whose resolved value should be redacted wherever Loom logs.</summary>
    public List<string> Secrets { get; set; } = new();

    /// <summary>Values the run needs, keyed by name; see <see cref="LoomParameter"/>. A name can't also be in <see cref="Variables"/>.</summary>
    public Dictionary<string, LoomParameter> Parameters { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Read values from the .NET user secrets with this id, as <see cref="Workflow.WithUserSecrets"/>.</summary>
    public string? UserSecretsId { get; set; }

    /// <summary>Steps outside any target, which form a target named "default", as in C#.</summary>
    public List<TaskStep> Steps { get; set; } = new();

    public Dictionary<string, LoomTarget> Targets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Steps that run after everything else, whatever happened. See <see cref="Workflow.Finally"/>.</summary>
    public List<TaskStep> Finally { get; set; } = new();

    /// <summary>What runs without <c>--target</c>. Not needed when there's only one target.</summary>
    public string? DefaultTarget { get; set; }

    /// <summary>Keep running what doesn't depend on a failure, and report every failure at the end. <c>--fail-fast</c> overrides it.</summary>
    public bool ContinueOnError { get; set; }

    /// <summary>At most this many steps at once. <c>--max-parallel</c> overrides it.</summary>
    public int? MaxParallel { get; set; }

    /// <summary>Variables to pass on to later steps of the CI pipeline at the end of the run, as <see cref="Workflow.ExportToCi"/>.</summary>
    public List<string> ExportToCi { get; set; } = new();

    /// <summary>Add a table of the run's targets to the CI run's summary page, as <see cref="Workflow.CiSummary"/>. Defaults to true; <c>--no-ci-summary</c> overrides it.</summary>
    public bool CiSummary { get; set; } = true;

    /// <summary>Print each target's log as one block when it finishes, as <see cref="Workflow.GroupOutput"/>. Defaults to false; <c>--group-output</c> and <c>--no-group-output</c> override it.</summary>
    public bool GroupOutput { get; set; }

    /// <summary>Properties that match nothing above; <see cref="LoomProjectLoader"/> rejects them.</summary>
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownProperties { get; set; }
}
