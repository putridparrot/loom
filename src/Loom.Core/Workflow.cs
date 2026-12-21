using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>
/// A code-first alternative to a <c>*.loom.json</c> project file: build a pipeline directly in C#,
/// using either the same built-in <see cref="ITask"/> implementations a JSON project file would
/// reference, or plain inline C# (file copies, custom logic, anything) as an ad-hoc step. Designed
/// to be the entire body of a .NET 10 file-based app, e.g.:
/// <code>
/// #:project ../src/Loom.Core/Loom.Core.csproj
/// #:project ../src/Loom.Tasks/Loom.Tasks.csproj
///
/// using Loom.Core;
/// using Loom.Tasks;
///
/// return await new Workflow("MyApp")
///     .WithVariable("environment", "dev")
///     .Target("transform", t =&gt; t.Step("Switch appsettings", new TransformConfigTask(), s =&gt; s
///         .Input("source", "appsettings.json")
///         .Input("overlay", "appsettings.$(environment).json")))
///     .Target("build", t =&gt; t.Step("Build", new DotNetBuildTask(), s =&gt; s.Input("project", "MyApp.csproj")))
///     .Target("test", t =&gt; t.DependsOn("build").Step("Test", new DotNetTestTask(), s =&gt; s.Input("project", "MyApp.Tests.csproj")))
///     .Target("all", t =&gt; t.DependsOn("transform", "test"))
///     .DefaultTarget("all")
///     .RunAsync(args);
/// </code>
/// Run with <c>dotnet run workflow.loom.cs -- --target build</c> to build on its own, or with no
/// <c>--target</c> to run the default target — here, "all", which pulls in "transform" and "test"
/// (which in turn pulls in "build") without running "build" twice. Targets with no dependency
/// relationship between them - "transform" and "build" here - run concurrently automatically.
/// </summary>
public sealed class Workflow(string name)
{
    internal const string DefaultTargetName = "default";

    /// <summary>The conventional exit code for a process stopped by Ctrl+C (128 + SIGINT).</summary>
    internal const int CancelledExitCode = 130;

    private readonly Dictionary<string, TargetBuilder> _targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _variables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _secretKeys = new(StringComparer.OrdinalIgnoreCase);
    private string? _defaultTargetName;
    private bool _continueOnError;

    public string Name { get; } = name;

    public Workflow WithVariable(string key, string value)
    {
        _variables[key] = value;
        return this;
    }

    /// <summary>Like <see cref="WithVariable"/>, but the resolved value is redacted (replaced with <c>***</c>) everywhere Loom logs, including subprocess output a task streams through.</summary>
    public Workflow WithSecret(string key, string value)
    {
        _variables[key] = value;
        _secretKeys.Add(key);
        return this;
    }

    /// <summary>
    /// Declares a secret that has no value yet, because a step produces it (e.g. <c>exec</c>'s
    /// <c>captureStdoutAs</c>) or it must be given with <c>--set</c>. Redacted from the moment it is set.
    /// </summary>
    public Workflow WithSecret(string key)
    {
        _secretKeys.Add(key);
        return this;
    }

    /// <summary>Which target to run when <c>--target</c> isn't passed on the command line. Defaults to the only target, if there's just one.</summary>
    public Workflow DefaultTarget(string targetName)
    {
        _defaultTargetName = targetName;
        return this;
    }

    /// <summary>
    /// When a step fails, run everything else that doesn't (directly or transitively) depend on
    /// its target, instead of stopping immediately, and report every failure together at the end.
    /// Overridable per run with <c>--continue-on-error</c> / <c>--fail-fast</c>.
    /// </summary>
    public Workflow ContinueOnError(bool continueOnError = true)
    {
        _continueOnError = continueOnError;
        return this;
    }

    /// <summary>Sets a run condition on the implicit "default" target - see <see cref="TargetBuilder.When"/>.</summary>
    public Workflow When(Func<WorkflowContext, bool> condition)
    {
        GetOrAddDefaultTarget().When(condition);
        return this;
    }

    /// <summary>Groups a set of steps under a named target that can depend on other targets and be run on its own via <c>--target</c>.</summary>
    public Workflow Target(string targetName, Action<TargetBuilder> configure)
    {
        if (_targets.ContainsKey(targetName))
        {
            throw new LoomException($"Target '{targetName}' is already defined.");
        }

        var builder = new TargetBuilder(targetName);
        configure(builder);
        _targets[targetName] = builder;
        return this;
    }

    /// <summary>Shorthand for a workflow with no named targets: adds directly to an implicit "default" target.</summary>
    public Workflow Step(string displayName, ITask task, Action<StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        GetOrAddDefaultTarget().Step(displayName, task, configure, retries, timeout, retryDelay);
        return this;
    }

    /// <summary>Adds an ad-hoc step backed by inline C# instead of a dedicated <see cref="ITask"/> class.</summary>
    public Workflow Step(string displayName, Func<StepContext, CancellationToken, Task> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        GetOrAddDefaultTarget().Step(displayName, action, retries, timeout, retryDelay);
        return this;
    }

    /// <summary>Adds an ad-hoc synchronous step, e.g. a one-line <c>File.Copy</c>.</summary>
    public Workflow Step(string displayName, Action<StepContext> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        GetOrAddDefaultTarget().Step(displayName, action, retries, timeout, retryDelay);
        return this;
    }

    /// <summary>Adds one step per item in <paramref name="items"/> to the implicit "default" target - see <see cref="TargetBuilder.ForEach{T}(IEnumerable{T}, Func{T, string}, ITask, Action{T, StepInputs}?, int, TimeSpan?, TimeSpan?)"/>.</summary>
    public Workflow ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, ITask task, Action<T, StepInputs>? configure = null, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        GetOrAddDefaultTarget().ForEach(items, displayName, task, configure, retries, timeout, retryDelay);
        return this;
    }

    /// <summary>Adds one ad-hoc inline step per item in <paramref name="items"/> to the implicit "default" target.</summary>
    public Workflow ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Func<T, StepContext, CancellationToken, Task> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        GetOrAddDefaultTarget().ForEach(items, displayName, action, retries, timeout, retryDelay);
        return this;
    }

    /// <summary>Adds one ad-hoc synchronous inline step per item in <paramref name="items"/> to the implicit "default" target.</summary>
    public Workflow ForEach<T>(IEnumerable<T> items, Func<T, string> displayName, Action<T, StepContext> action, int retries = 0, TimeSpan? timeout = null, TimeSpan? retryDelay = null)
    {
        GetOrAddDefaultTarget().ForEach(items, displayName, action, retries, timeout, retryDelay);
        return this;
    }

    /// <summary>
    /// Parses <paramref name="args"/> (<c>--target</c>, <c>--environment</c>, <c>--set</c>, <c>--step</c>,
    /// <c>--working-directory</c>, <c>--verbose</c>, <c>--continue-on-error</c>/<c>--fail-fast</c>,
    /// <c>--dry-run</c>, <c>--ado</c>/<c>--no-ado</c>), resolves the requested target's dependencies
    /// into concurrent waves, runs every step, and returns a process exit code — 0 on success, 1 if
    /// every failure was a recognized <see cref="LoomException"/> (including an unknown/ambiguous
    /// target or a dependency cycle), 2 if anything unexpected failed, 130 if the run was cancelled.
    /// </summary>
    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        RunArguments options;
        try
        {
            options = RunArguments.Parse(args);
        }
        catch (LoomException ex)
        {
            Console.Error.WriteLine($"loom: {ex.Message}");
            return 1;
        }

        List<List<string>> waves;
        try
        {
            waves = ResolveWaves(options.Target);
        }
        catch (LoomException ex)
        {
            Console.Error.WriteLine($"loom: {ex.Message}");
            return 1;
        }

        if (options.OnlyStep is not null && !waves.SelectMany(wave => wave).Any(HasMatchingStep))
        {
            Console.Error.WriteLine($"loom: No step matches '{options.OnlyStep}'.");
            return 1;
        }

        var variables = MergeVariables(_variables, options.VariableOverrides);

        var redactor = new SecretRedactor(_secretKeys, variables);

        if (options.DryRun)
        {
            PrintDryRun(options, waves, variables, redactor);
            return 0;
        }

        using var loggerFactory = LoggerFactory.Create(builder => builder
            .AddSimpleConsole(o =>
            {
                o.SingleLine = true;
                o.TimestampFormat = "HH:mm:ss ";
            })
            .SetMinimumLevel(options.Verbose ? LogLevel.Debug : LogLevel.Information));

        var logger = new RedactingLogger(loggerFactory.CreateLogger(Name), redactor);

        var workflowContext = new WorkflowContext
        {
            WorkingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory(),
            Logger = logger,
            VariableOverrides = options.VariableOverrides,
            Variables = variables,
            Redactor = redactor,
        };

        var continueOnError = options.ContinueOnError ?? _continueOnError;
        var adoMode = options.AzureDevOps ?? AzureDevOpsLogging.IsRunningInAzureDevOps;

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // A first Ctrl+C asks the run to stop; a second falls through to the default handler,
        // which terminates the process even if a step is ignoring its cancellation token.
        ConsoleCancelEventHandler onCancelKeyPress = (_, e) =>
        {
            if (!cancellation.IsCancellationRequested)
            {
                e.Cancel = true;
                cancellation.Cancel();
            }
        };

        var failures = new List<StepFailure>();
        var failuresLock = new object();
        var runs = new Dictionary<string, Task<bool>>(StringComparer.OrdinalIgnoreCase);

        Console.CancelKeyPress += onCancelKeyPress;
        try
        {
            // Dependencies are always in an earlier wave, so their runs are already in the dictionary.
            // Each target waits only for those, not for the rest of the wave. Task.Run keeps a
            // target whose steps block synchronously from holding up its siblings.
            foreach (var targetName in waves.SelectMany(wave => wave))
            {
                var dependencies = _targets[targetName].Dependencies.Select(dependency => runs[dependency]).ToList();
                runs[targetName] = Task.Run(() => RunAfterDependenciesAsync(targetName, dependencies), CancellationToken.None);
            }

            await Task.WhenAll(runs.Values).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= onCancelKeyPress;
        }

        if (failures.Count > 0)
        {
            logger.LogError("{Count} step(s) failed:", failures.Count);
            foreach (var failure in failures)
            {
                logger.LogError(" - [{Target}] {Step}: {Message}", failure.Target, failure.Step, failure.Error.Message);
            }

            return failures.Any(f => f.Error is not LoomException) ? 2 : 1;
        }

        if (cancellation.IsCancellationRequested)
        {
            logger.LogWarning("Workflow was cancelled before it completed.");
            return CancelledExitCode;
        }

        logger.LogInformation("Workflow completed successfully.");
        return 0;

        bool HasMatchingStep(string targetName) => _targets[targetName].Steps.Any(step => StepMatches(step, options.OnlyStep!));

        async Task<bool> RunAfterDependenciesAsync(string targetName, List<Task<bool>> dependencies)
        {
            var results = await Task.WhenAll(dependencies).ConfigureAwait(false);

            if (cancellation.IsCancellationRequested)
            {
                return false;
            }

            if (results.Contains(false))
            {
                logger.LogWarning("Skipping target '{Target}': a dependency failed.", targetName);
                if (adoMode)
                {
                    AzureDevOpsLogging.LogIssue("warning", redactor.Redact($"Skipping target '{targetName}': a dependency failed."));
                }

                return false;
            }

            return await RunTargetAsync(targetName).ConfigureAwait(false);
        }

        async Task<bool> RunTargetAsync(string targetName)
        {
            var target = _targets[targetName];

            try
            {
                if (target.Condition is not null && !target.Condition(workflowContext))
                {
                    logger.LogInformation("Skipping target '{Target}': condition not met.", targetName);
                    return true;
                }
            }
            catch (Exception ex)
            {
                RecordFailure(targetName, "condition", ex);
                return false;
            }

            var steps = target.Steps.Where(step => options.OnlyStep is null || StepMatches(step, options.OnlyStep)).ToList();

            if (target.RunStepsConcurrently)
            {
                var results = await Task.WhenAll(steps.Select(step => Task.Run(() => RunStepAsync(targetName, step)))).ConfigureAwait(false);
                return results.All(ok => ok);
            }

            foreach (var step in steps)
            {
                if (cancellation.IsCancellationRequested)
                {
                    return false;
                }

                if (!await RunStepAsync(targetName, step).ConfigureAwait(false))
                {
                    return false;
                }
            }

            return true;
        }

        async Task<bool> RunStepAsync(string targetName, StepDefinition step)
        {
            string displayName;
            try
            {
                displayName = VariableExpander.Expand(step.DisplayName, variables);
            }
            catch (LoomException ex)
            {
                RecordFailure(targetName, step.DisplayName, ex);
                return false;
            }

            var attempts = Math.Max(1, step.Retries + 1);

            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                if (cancellation.IsCancellationRequested)
                {
                    return false;
                }

                logger.LogInformation("==> {DisplayName}{AttemptSuffix}", displayName, attempts > 1 ? $" (attempt {attempt}/{attempts})" : "");

                using var timeoutCts = step.Timeout is not null
                    ? CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token)
                    : null;
                if (timeoutCts is not null)
                {
                    timeoutCts.CancelAfter(step.Timeout!.Value);
                }

                var stepToken = timeoutCts?.Token ?? cancellation.Token;

                Exception? failure;
                try
                {
                    var stepContext = new StepContext
                    {
                        Workflow = workflowContext,
                        DisplayName = displayName,
                        Inputs = VariableExpander.ExpandAll(step.Inputs, variables),
                        RawInputs = step.Inputs,
                    };

                    await step.Task.ExecuteAsync(stepContext, stepToken).ConfigureAwait(false);
                    return true;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    // The overall run is aborting (fail-fast, Ctrl+C) - not this step's own doing.
                    return false;
                }
                catch (OperationCanceledException) when (timeoutCts is not null && timeoutCts.IsCancellationRequested)
                {
                    failure = new LoomTaskException($"Step '{displayName}' timed out after {step.Timeout}.");
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                if (attempt < attempts && !cancellation.IsCancellationRequested)
                {
                    var delay = RetryBackoff.DelayAfter(step.RetryDelay, attempt);
                    logger.LogWarning("Step '{DisplayName}' failed (attempt {Attempt}/{Attempts}): {Message} - {Retrying}.", displayName, attempt, attempts, failure.Message, RetryBackoff.Describe(delay));

                    try
                    {
                        await Task.Delay(delay, cancellation.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return false;
                    }

                    continue;
                }

                RecordFailure(targetName, displayName, failure);
                return false;
            }

            return false;
        }

        void RecordFailure(string targetName, string stepName, Exception error)
        {
            lock (failuresLock)
            {
                failures.Add(new StepFailure(targetName, stepName, error));
            }

            // A LoomException's message is the whole story; anything else is a bug worth a stack trace.
            logger.LogError(error is LoomException ? null : error, "Step '{DisplayName}' failed: {Message}", stepName, error.Message);
            if (adoMode)
            {
                AzureDevOpsLogging.LogIssue("error", redactor.Redact($"{stepName}: {error.Message}"));
            }

            if (!continueOnError)
            {
                cancellation.Cancel();
            }
        }
    }

    private static bool StepMatches(StepDefinition step, string filter) =>
        string.Equals(step.DisplayName, filter, StringComparison.OrdinalIgnoreCase)
        || string.Equals(step.Task.Name, filter, StringComparison.OrdinalIgnoreCase);

    private void PrintDryRun(RunArguments options, List<List<string>> waves, ConcurrentDictionary<string, string> variables, SecretRedactor redactor)
    {
        var resolvedTarget = options.Target ?? _defaultTargetName ?? SoleTargetOrThrow();
        Console.WriteLine($"Dry run for target '{resolvedTarget}' - nothing will be executed:");
        Console.WriteLine();

        var evaluationContext = new WorkflowContext
        {
            WorkingDirectory = options.WorkingDirectory ?? Directory.GetCurrentDirectory(),
            Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            VariableOverrides = options.VariableOverrides,
            Variables = variables,
            Redactor = redactor,
        };

        for (var waveIndex = 0; waveIndex < waves.Count; waveIndex++)
        {
            var wave = waves[waveIndex];
            var concurrencyNote = wave.Count > 1 ? " (these targets run concurrently)" : "";
            Console.WriteLine($"Wave {waveIndex + 1}{concurrencyNote}:");

            foreach (var targetName in wave)
            {
                var target = _targets[targetName];

                try
                {
                    if (target.Condition is not null && !target.Condition(evaluationContext))
                    {
                        Console.WriteLine($"  [{targetName}] (skipped: condition not met)");
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    // May depend on a variable only set at runtime, so report it but keep planning.
                    Console.WriteLine($"  [{targetName}] (condition could not be evaluated: {redactor.Redact(ex.Message)})");
                }

                var steps = target.Steps.Where(step => options.OnlyStep is null || StepMatches(step, options.OnlyStep)).ToList();
                var parallelNote = target.RunStepsConcurrently ? " (steps run in parallel)" : "";

                if (steps.Count == 0)
                {
                    Console.WriteLine($"  [{targetName}]{parallelNote} (no steps)");
                    continue;
                }

                foreach (var step in steps)
                {
                    var displayName = redactor.Redact(VariableExpander.ExpandOrDefault(step.DisplayName, variables));
                    var retrySuffix = RetryBackoff.DescribePlan(step.Retries, step.RetryDelay);
                    var timeoutSuffix = step.Timeout is { } timeout ? $" (timeout {timeout})" : "";
                    Console.WriteLine($"  [{targetName}]{parallelNote} {displayName}{retrySuffix}{timeoutSuffix}");
                }
            }

            Console.WriteLine();
        }
    }

    private TargetBuilder GetOrAddDefaultTarget()
    {
        if (!_targets.TryGetValue(DefaultTargetName, out var builder))
        {
            builder = new TargetBuilder(DefaultTargetName);
            _targets[DefaultTargetName] = builder;
        }

        return builder;
    }

    /// <summary>
    /// Resolves which target to run, then groups it and its dependencies into "waves": each
    /// wave's targets have no dependency relationship between them (every dependency is in an
    /// earlier wave). Waves give a valid start order and a readable dry-run plan; a real run
    /// doesn't wait for a whole wave, only for each target's own dependencies.
    /// </summary>
    private List<List<string>> ResolveWaves(string? requestedTarget)
    {
        var targetName = requestedTarget ?? _defaultTargetName ?? SoleTargetOrThrow();

        var order = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Visit(targetName, requiredBy: null);

        var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var current in order)
        {
            var dependencies = _targets[current].Dependencies;
            levels[current] = dependencies.Count == 0 ? 0 : dependencies.Max(d => levels[d]) + 1;
        }

        var waveCount = levels.Count == 0 ? 0 : levels.Values.Max() + 1;
        var waves = new List<List<string>>(waveCount);
        for (var level = 0; level < waveCount; level++)
        {
            waves.Add(order.Where(t => levels[t] == level).ToList());
        }

        return waves;

        void Visit(string current, string? requiredBy)
        {
            if (visited.Contains(current))
            {
                return;
            }

            if (!_targets.TryGetValue(current, out var target))
            {
                var suffix = requiredBy is null ? "" : $" (required by target '{requiredBy}')";
                throw new LoomException(
                    $"Unknown target '{current}'{suffix}. Available targets: {string.Join(", ", _targets.Keys.Order())}");
            }

            if (!visiting.Add(current))
            {
                throw new LoomException($"Target dependency cycle detected: '{current}' depends on itself, directly or indirectly.");
            }

            foreach (var dependency in target.Dependencies)
            {
                Visit(dependency, current);
            }

            visiting.Remove(current);
            visited.Add(current);
            order.Add(current);
        }
    }

    private string SoleTargetOrThrow() => _targets.Count switch
    {
        0 => throw new LoomException("This workflow defines no steps or targets."),
        1 => _targets.Keys.Single(),
        _ => throw new LoomException(
            $"Specify --target <name>, or call .DefaultTarget(...) in the workflow. Available targets: {string.Join(", ", _targets.Keys.Order())}"),
    };

    private static ConcurrentDictionary<string, string> MergeVariables(
        IReadOnlyDictionary<string, string> defaults,
        IReadOnlyDictionary<string, string> overrides)
    {
        var merged = new ConcurrentDictionary<string, string>(defaults, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in overrides)
        {
            merged[key] = value;
        }

        return merged;
    }

    private sealed record StepFailure(string Target, string Step, Exception Error);
}
