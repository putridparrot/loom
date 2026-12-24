namespace Loom.Core;

/// <summary>Builds one named target within a <see cref="Workflow"/>: its own steps, plus any other targets it depends on.</summary>
public sealed class TargetBuilder(string name)
{
    /// <summary>True for the builder given to <c>Finally(...)</c>, which may only add steps.</summary>
    private bool _finallyOnly;

    internal string Name { get; } = name;

    internal List<StepDefinition> Steps { get; } = [];

    internal List<StepDefinition> FinallySteps { get; } = [];

    internal List<string> Dependencies { get; } = [];

    internal bool RunStepsConcurrently { get; private set; }

    internal Func<WorkflowContext, bool>? Condition { get; private set; }

    internal string? DescriptionText { get; private set; }

    internal IncrementalSpec? IncrementalSpec { get; private set; }

    /// <summary>The files this target is about; see <see cref="Paths"/>.</summary>
    internal List<string> PathPatterns { get; } = [];

    /// <summary>The .NET projects this target is about; see <see cref="Project"/>.</summary>
    internal List<string> ProjectFiles { get; } = [];

    /// <summary>The full path of the included JSON file that defines this target; null for any other.</summary>
    internal string? IncludedFrom { get; set; }

    internal List<string> RequiredParameters { get; } = [];

    /// <summary>The shared resources this target uses alone; see <see cref="Exclusive"/>.</summary>
    internal List<string> ExclusiveResources { get; } = [];

    /// <summary>Null when the target runs without asking; otherwise what to show when asking ("" for no message). See <see cref="RequireConfirmation"/>.</summary>
    internal string? ConfirmationMessage { get; private set; }

    internal static TargetBuilder ForFinally(string name) => new(name) { _finallyOnly = true };

    /// <summary>
    /// Asks before running this target, for one that changes something hard to undo, such as a
    /// production deploy. Before anything in the run starts, Loom shows <paramref name="message"/>
    /// (with <c>$(name)</c> expanded, e.g. <c>"Deploy $(version) to production?"</c>) and runs only
    /// if the answer is yes. Where nobody can answer, in CI or with input redirected, the run fails
    /// straight away instead of waiting; <c>--yes</c> confirms every such target.
    /// </summary>
    public TargetBuilder RequireConfirmation(string? message = null)
    {
        RejectInFinally(nameof(RequireConfirmation));
        ConfirmationMessage = message?.Trim() ?? "";
        return this;
    }

    /// <summary>A one-line summary of what the target does, shown by <c>--list</c> and <c>--help</c>.</summary>
    public TargetBuilder Description(string description)
    {
        RejectInFinally(nameof(Description));
        DescriptionText = description;
        return this;
    }

    /// <summary>
    /// Skips the target when nothing it depends on has changed since its last successful run: the
    /// same <paramref name="inputs"/> files with the same contents, the same values for
    /// <paramref name="variables"/>, the same steps (task, display name and inputs, with
    /// <c>$(name)</c> expanded), and <paramref name="outputs"/> still the files that run left,
    /// unchanged. A skipped target counts as a success, so what depends on it still runs.
    /// </summary>
    /// <param name="inputs">File patterns relative to the working directory, e.g. <c>src/**/*.cs</c>; a leading <c>!</c> excludes. <c>$(name)</c> is expanded.</param>
    /// <param name="outputs">File patterns for what the target produces, e.g. <c>dist/**</c>. If they match no files after a run, the target always runs.</param>
    /// <param name="variables">Variables whose values matter, such as <c>configuration</c>. A typed task property isn't included on its own, so name any variable it uses here.</param>
    /// <remarks>
    /// What each successful run leaves is kept in <c>.loom/incremental.json</c> under the working
    /// directory (add <c>.loom/</c> to <c>.gitignore</c>). <c>--force</c> runs the target anyway.
    /// Hashes are of file contents, not timestamps, so a fresh checkout or a touched file doesn't
    /// count as a change.
    /// </remarks>
    public TargetBuilder Incremental(IEnumerable<string> inputs, IEnumerable<string> outputs, IEnumerable<string>? variables = null)
    {
        RejectInFinally(nameof(Incremental));

        var spec = new IncrementalSpec([.. inputs], [.. outputs], [.. variables ?? []]);
        if (!spec.Inputs.Any(pattern => !pattern.StartsWith('!')) || !spec.Outputs.Any(pattern => !pattern.StartsWith('!')))
        {
            throw new ArgumentException($"Incremental target '{Name}' needs at least one input and one output pattern that isn't an exclude.");
        }

        IncrementalSpec = spec;
        return this;
    }

    /// <summary>
    /// The files this target is about, so a run with <c>--affected-since</c> or <c>--affected-files</c>
    /// can leave it out when none of them changed: <c>.Paths("apps/web/**", "libs/ui/**")</c>. Other
    /// runs ignore it. Without it or <see cref="Project"/>, an <see cref="Incremental"/> target's inputs are used; a target
    /// with none of them always runs if it was asked for, since Loom can't tell. A target is also
    /// affected when one it depends on is.
    /// </summary>
    /// <param name="patterns">File patterns relative to the working directory; a leading <c>!</c> excludes, and with only excludes everything else counts. <c>$(name)</c> is expanded.</param>
    public TargetBuilder Paths(params string[] patterns)
    {
        RejectInFinally(nameof(Paths));
        if (patterns.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException($"Target '{Name}': a path pattern can't be empty.");
        }

        PathPatterns.AddRange(patterns);
        return this;
    }

    /// <summary>
    /// The .NET project this target is about, as <see cref="Paths"/> for a project: every file in its
    /// folder, and in the folder of each project it references, directly or not. With paths as
    /// well, either counts, and their excludes apply to the folders too. Call it again for another project.
    /// </summary>
    /// <param name="projectFile">The project file, relative to the working directory, e.g. <c>src/Api/Api.csproj</c>. <c>$(name)</c> is expanded.</param>
    /// <remarks>
    /// References are read from the project files as they're written, so one that comes from an
    /// import, such as <c>Directory.Build.props</c>, is missed; add its folder with <see cref="Paths"/>.
    /// </remarks>
    public TargetBuilder Project(string projectFile)
    {
        RejectInFinally(nameof(Project));
        if (string.IsNullOrWhiteSpace(projectFile))
        {
            throw new ArgumentException($"Target '{Name}': a project file's path can't be empty.");
        }

        ProjectFiles.Add(projectFile);
        return this;
    }

    /// <summary>
    /// Parameters (see <see cref="Workflow.WithParameter"/>) this target needs. A parameter with no
    /// default that one or more targets require is only required when one of them is in the run,
    /// instead of on every run: an API key only <c>publish</c> uses, say.
    /// </summary>
    public TargetBuilder Requires(params string[] parameterNames)
    {
        RejectInFinally(nameof(Requires));
        RequiredParameters.AddRange(parameterNames);
        return this;
    }

    /// <summary>
    /// Shared resources this target needs to itself, such as an output folder, a test database or
    /// a port: no two targets that name the same resource run at the same time, though each still
    /// runs alongside everything else. Use it for targets that would otherwise run concurrently
    /// and get in each other's way, instead of a <see cref="DependsOn"/> that isn't really there or
    /// <c>--max-parallel 1</c>. A target takes its resources once its dependencies have finished,
    /// and holds them until its finally steps have run. For example:
    /// <c>.Target("integration-tests", t =&gt; t.Exclusive("database").Step(...))</c>.
    /// </summary>
    public TargetBuilder Exclusive(params string[] resources)
    {
        RejectInFinally(nameof(Exclusive));
        foreach (var resource in resources)
        {
            if (string.IsNullOrWhiteSpace(resource))
            {
                throw new ArgumentException($"Target '{Name}': an exclusive resource needs a name.");
            }

            if (!ExclusiveResources.Contains(resource.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                ExclusiveResources.Add(resource.Trim());
            }
        }

        return this;
    }

    /// <summary>Targets that must run (in the order given, each only once overall) before this target's own steps.</summary>
    public TargetBuilder DependsOn(params string[] targetNames)
    {
        RejectInFinally(nameof(DependsOn));
        Dependencies.AddRange(targetNames);
        return this;
    }

    /// <summary>
    /// Steps that run after this target's own steps, whether they succeeded, failed or were
    /// cancelled, as long as one of them started. They run in order, each even if one before it
    /// failed, and a failure among them fails the target. <c>--step</c> doesn't filter them.
    /// For example: <c>t.Step("Start database", ...).Step("Integration tests", ...).Finally(f =&gt; f.Step("Stop database", ...))</c>.
    /// </summary>
    public TargetBuilder Finally(Action<TargetBuilder> configure)
    {
        RejectInFinally(nameof(Finally));
        var builder = ForFinally(Name);
        configure(builder);
        FinallySteps.AddRange(builder.Steps);
        return this;
    }

    /// <summary>
    /// Only run this target when <paramref name="condition"/> returns true, evaluated once
    /// against the resolved workflow variables right before the target would otherwise run
    /// (e.g. <c>t.When(ctx =&gt; ctx.Variables["build_reason"] != "PullRequest")</c>). A target
    /// skipped this way isn't treated as a failure - anything depending on it still runs.
    /// </summary>
    public TargetBuilder When(Func<WorkflowContext, bool> condition)
    {
        RejectInFinally(nameof(When));
        Condition = condition;
        return this;
    }

    /// <summary>
    /// Runs this target's own steps concurrently instead of in order. Only worth it when the
    /// steps are genuinely independent of each other (no step depends on an earlier one's
    /// output) - unlike targets, which Loom can safely parallelize on its own from
    /// <see cref="DependsOn"/>, steps within one target are assumed sequential unless you opt in here.
    /// </summary>
    public TargetBuilder Parallel()
    {
        RejectInFinally(nameof(Parallel));
        RunStepsConcurrently = true;
        return this;
    }

    /// <param name="retries">Extra attempts on top of the first if the step throws.</param>
    /// <param name="timeout">Max duration per attempt; a timed-out attempt is treated like a thrown exception (retried if attempts remain, its child process killed).</param>
    /// <param name="retryDelay">How long to wait before the first retry, doubling before each later one up to five minutes. Omit to retry immediately.</param>
    /// <param name="when">Run the step only when this returns true, checked right before it would start, so it sees variables earlier steps set. A skipped step counts as a success.</param>
    /// <param name="continueOnError">A failure, after any retries, is logged as a warning and the target carries on, for optional work such as uploading coverage.</param>
    public TargetBuilder Step(string displayName, ITask task, Action<StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        if (retryDelay is { } delay && !RetryBackoff.IsValid(delay))
        {
            throw new ArgumentOutOfRangeException(nameof(retryDelay), delay, "The retry delay must be between zero and one day.");
        }

        var inputs = new StepInputs();
        configure?.Invoke(inputs);
        Steps.Add(new StepDefinition(displayName, task, inputs.Values, retries, timeout, retryDelay, inputs.Lists, when, continueOnError));
        return this;
    }

    /// <summary>Adds an ad-hoc step backed by inline C# instead of a dedicated <see cref="ITask"/> class.</summary>
    public TargetBuilder Step(string displayName, Func<StepContext, CancellationToken, Task> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false) =>
        Step(displayName, new DelegateTask(displayName, action), retries: retries, timeout: timeout, retryDelay: retryDelay, when: when, continueOnError: continueOnError);

    /// <summary>Adds an ad-hoc synchronous step, e.g. a one-line <c>File.Copy</c>.</summary>
    public TargetBuilder Step(string displayName, Action<StepContext> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false) =>
        Step(displayName, (ctx, _) =>
        {
            action(ctx);
            return Task.CompletedTask;
        }, retries: retries, timeout: timeout, retryDelay: retryDelay, when: when, continueOnError: continueOnError);

    /// <summary>
    /// Adds one step per item in <paramref name="items"/>, each a real, independently named,
    /// independently filterable/retryable step - not one step hiding a loop. Combine with
    /// <see cref="Parallel"/> to run every item concurrently.
    /// </summary>
    public TargetBuilder ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, ITask task, Action<T, StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        foreach (var item in items)
        {
            Step(displayName(item), task, configure is null ? null : inputs => configure(item, inputs), retries, timeout, retryDelay, when, continueOnError);
        }

        return this;
    }

    /// <summary>
    /// Like the overload taking one <see cref="ITask"/>, but creates a task per item, so each can
    /// set its own options: <c>project =&gt; new DotNetTestTask { Projects = [project] }</c>.
    /// </summary>
    public TargetBuilder ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Func<T, ITask> task, Action<T, StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        foreach (var item in items)
        {
            Step(displayName(item), task(item), configure is null ? null : inputs => configure(item, inputs), retries, timeout, retryDelay, when, continueOnError);
        }

        return this;
    }

    /// <summary>Adds one ad-hoc inline step per item in <paramref name="items"/>.</summary>
    public TargetBuilder ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Func<T, StepContext, CancellationToken, Task> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        foreach (var item in items)
        {
            Step(displayName(item), (ctx, ct) => action(item, ctx, ct), retries, timeout, retryDelay, when, continueOnError);
        }

        return this;
    }

    /// <summary>Adds one ad-hoc synchronous inline step per item in <paramref name="items"/>.</summary>
    public TargetBuilder ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Action<T, StepContext> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null, Func<WorkflowContext, bool>? when = null, bool continueOnError = false)
    {
        foreach (var item in items)
        {
            Step(displayName(item), ctx => action(item, ctx), retries, timeout, retryDelay, when, continueOnError);
        }

        return this;
    }

    private void RejectInFinally(string method)
    {
        if (_finallyOnly)
        {
            throw new InvalidOperationException($"{method}(...) can't be used inside Finally(...), which only adds steps; they always run in order.");
        }
    }
}
