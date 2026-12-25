using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>
/// State shared across every step in a single workflow run: where it's running from,
/// the logger tasks should write through, and the variable overrides supplied on the
/// command line (e.g. via <c>--environment</c> or <c>--set</c>), which take precedence
/// over the project file's own variable defaults.
/// </summary>
public sealed class WorkflowContext
{
    public required string WorkingDirectory { get; init; }

    public required ILogger Logger { get; init; }

    public IReadOnlyDictionary<string, string> VariableOverrides { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every variable available to this run: project/workflow defaults merged with <see cref="VariableOverrides"/>.
    /// Populated by the runner before the first step executes; tasks that need more than their own
    /// expanded <see cref="StepContext.Inputs"/> (e.g. a template renderer) read the full set from here.
    /// A step can also write to it directly (<c>context.Workflow.Variables["key"] = value;</c>) to make a
    /// runtime-computed value (a version number, a git SHA) available to later steps' <c>$(name)</c>
    /// expansion - a <see cref="ConcurrentDictionary{TKey,TValue}"/> because steps can run concurrently
    /// (parallel targets, <c>.Parallel()</c>, <c>ForEach</c>).
    /// </summary>
    public ConcurrentDictionary<string, string> Variables { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Starts the processes tasks run (<see cref="ProcessRunner.RunCheckedAsync"/> and the
    /// <see cref="ProcessRunner"/> overloads that take a <see cref="StepContext"/> go through it).
    /// Real processes unless a test sets a fake here, or on the workflow with
    /// <see cref="Workflow.WithProcessRunner"/>.
    /// </summary>
    public IProcessRunner Processes { get; init; } = SystemProcessRunner.Instance;

    internal SecretRedactor Redactor { get; init; } = new([]);

    /// <summary>The CI system's logging commands for this run; none in a dry run or a test harness.</summary>
    internal CiReporter Ci { get; init; } = CiReporter.For(CiSystem.None);

    /// <summary>The CI system this run reports to (<c>--ci</c>, else detected), or <see cref="CiSystem.None"/>.</summary>
    public CiSystem CiSystem => Ci.System;

    /// <summary>
    /// Sets the CI run's build number: in Azure Pipelines the run's name and <c>$(Build.BuildNumber)</c>.
    /// Returns false when the run isn't under a CI system that has one to set; GitHub Actions doesn't.
    /// </summary>
    public bool SetCiBuildNumber(string number) => Ci.SetBuildNumber(number);

    /// <summary>
    /// Tags the CI run: in Azure Pipelines a tag shown on the run, for filtering runs and triggering
    /// release pipelines. Returns false when the run isn't under a CI system that has tags; GitHub Actions doesn't.
    /// </summary>
    public bool AddCiBuildTag(string tag) => Ci.AddBuildTag(tag);

    /// <summary>
    /// Publishes VSTest (<c>.trx</c>) result files, given as full paths, to the CI system's test
    /// reporting: in Azure Pipelines the run's Tests tab, as a test run titled <paramref name="title"/>.
    /// Returns false when there is none to publish to; GitHub Actions has none (see <see cref="AppendCiSummary"/>).
    /// </summary>
    public bool PublishCiTestResults(IReadOnlyList<string> resultFiles, string title) => Ci.PublishTestResults(resultFiles, title);

    /// <summary>
    /// Publishes a Cobertura coverage report, given as a full path, to the CI system's coverage
    /// reporting: in Azure Pipelines the run's Code Coverage tab and summary. A job there shows only
    /// the last report published, so publishing a second one logs a warning. Returns false when
    /// there is none to publish to; GitHub Actions has none (see <see cref="AppendCiSummary"/>).
    /// </summary>
    public bool PublishCiCoverage(string coberturaFile) =>
        Ci.PublishCoverage(coberturaFile, message => Logger.LogWarning("{Message}", message));

    /// <summary>
    /// Adds markdown to the CI run's summary page, with secret values redacted: in GitHub Actions
    /// the job summary, at once; in Azure Pipelines a Loom.md on the run's Extensions tab, uploaded
    /// when the run finishes. Returns false when there is none.
    /// </summary>
    public bool AppendCiSummary(string markdown) => Ci.AppendSummary(Redactor.Redact(markdown));

    /// <summary>
    /// Whether a variable was declared secret, so its value is redacted from logs. A task about to
    /// produce such a value should check this and not log it: redaction only starts once the value
    /// is in <see cref="Variables"/>.
    /// </summary>
    public bool IsSecret(string variableName) => Redactor.IsSecret(variableName);

    /// <summary>
    /// Sets a variable to a secret value and makes it a secret, whether or not the workflow declared
    /// it one: the value is redacted wherever Loom logs from before the variable is set. For a task
    /// that fetches a secret, such as from a key vault. A value the run was given for it wins, as in
    /// <see cref="SetVariable"/>, and is redacted too.
    /// </summary>
    public void SetSecret(string variableName, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variableName);
        ArgumentNullException.ThrowIfNull(value);
        Redactor.MarkSecret(variableName, value);
        SetVariable(variableName, value);
    }

    /// <summary>
    /// Sets a variable for later steps, unless the run was given a value for it (<c>--set</c>, or a
    /// variables file or user secret), which wins. For a task that sets variables; writing to
    /// <see cref="Variables"/> directly replaces the given value.
    /// </summary>
    public void SetVariable(string variableName, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variableName);
        ArgumentNullException.ThrowIfNull(value);
        if (!VariableOverrides.ContainsKey(variableName))
        {
            Variables[variableName] = value;
        }
    }

    /// <summary>The same context (sharing its variables) with another logger, e.g. one that labels a step's lines.</summary>
    internal WorkflowContext WithLogger(ILogger logger) => new()
    {
        WorkingDirectory = WorkingDirectory,
        Logger = logger,
        VariableOverrides = VariableOverrides,
        Variables = Variables,
        Redactor = Redactor,
        Ci = Ci,
        Processes = Processes,
    };
}
