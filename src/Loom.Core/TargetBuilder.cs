namespace Loom.Core;

/// <summary>Builds one named target within a <see cref="Workflow"/>: its own steps, plus any other targets it depends on.</summary>
public sealed class TargetBuilder(string name)
{
    internal string Name { get; } = name;

    internal List<StepDefinition> Steps { get; } = [];

    internal List<string> Dependencies { get; } = [];

    internal bool RunStepsConcurrently { get; private set; }

    internal Func<WorkflowContext, bool>? Condition { get; private set; }

    /// <summary>Targets that must run (in the order given, each only once overall) before this target's own steps.</summary>
    public TargetBuilder DependsOn(params string[] targetNames)
    {
        Dependencies.AddRange(targetNames);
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
        RunStepsConcurrently = true;
        return this;
    }

    /// <param name="retries">Extra attempts on top of the first if the step throws.</param>
    /// <param name="timeout">Max duration per attempt; a timed-out attempt is treated like a thrown exception (retried if attempts remain, its child process killed).</param>
    /// <param name="retryDelay">How long to wait before the first retry, doubling before each later one up to five minutes. Omit to retry immediately.</param>
    public TargetBuilder Step(string displayName, ITask task, Action<StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        if (retryDelay is { } delay && !RetryBackoff.IsValid(delay))
        {
            throw new ArgumentOutOfRangeException(nameof(retryDelay), delay, "The retry delay must be between zero and one day.");
        }

        var inputs = new StepInputs();
        configure?.Invoke(inputs);
        Steps.Add(new StepDefinition(displayName, task, inputs.Values, retries, timeout, retryDelay));
        return this;
    }

    /// <summary>Adds an ad-hoc step backed by inline C# instead of a dedicated <see cref="ITask"/> class.</summary>
    public TargetBuilder Step(string displayName, Func<StepContext, CancellationToken, Task> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null) =>
        Step(displayName, new DelegateTask(displayName, action), retries: retries, timeout: timeout, retryDelay: retryDelay);

    /// <summary>Adds an ad-hoc synchronous step, e.g. a one-line <c>File.Copy</c>.</summary>
    public TargetBuilder Step(string displayName, Action<StepContext> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null) =>
        Step(displayName, (ctx, _) =>
        {
            action(ctx);
            return Task.CompletedTask;
        }, retries: retries, timeout: timeout, retryDelay: retryDelay);

    /// <summary>
    /// Adds one step per item in <paramref name="items"/>, each a real, independently named,
    /// independently filterable/retryable step - not one step hiding a loop. Combine with
    /// <see cref="Parallel"/> to run every item concurrently.
    /// </summary>
    public TargetBuilder ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, ITask task, Action<T, StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        foreach (var item in items)
        {
            Step(displayName(item), task, configure is null ? null : inputs => configure(item, inputs), retries, timeout, retryDelay);
        }

        return this;
    }

    /// <summary>Adds one ad-hoc inline step per item in <paramref name="items"/>.</summary>
    public TargetBuilder ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Func<T, StepContext, CancellationToken, Task> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        foreach (var item in items)
        {
            Step(displayName(item), (ctx, ct) => action(item, ctx, ct), retries, timeout, retryDelay);
        }

        return this;
    }

    /// <summary>Adds one ad-hoc synchronous inline step per item in <paramref name="items"/>.</summary>
    public TargetBuilder ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Action<T, StepContext> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        foreach (var item in items)
        {
            Step(displayName(item), ctx => action(item, ctx), retries, timeout, retryDelay);
        }

        return this;
    }
}
