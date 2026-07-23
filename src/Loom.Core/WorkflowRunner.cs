using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Loom.Core;

/// <summary>Executes a <see cref="LoomProject"/>'s steps in order against a given <see cref="WorkflowContext"/>.</summary>
public sealed class WorkflowRunner
{
    private readonly ITaskRegistry _taskRegistry;

    public WorkflowRunner(ITaskRegistry taskRegistry)
    {
        _taskRegistry = taskRegistry;
    }

    /// <param name="onlyTask">When set, run only steps whose <see cref="TaskStep.Task"/> matches this name (case-insensitive).</param>
    /// <param name="dryRun">When true, print the resolved step list without executing anything.</param>
    /// <param name="azureDevOps">Overrides auto-detection of whether to emit Azure Pipelines logging commands for failures; null follows <see cref="AzureDevOpsLogging.IsRunningInAzureDevOps"/>.</param>
    public async Task RunAsync(
        LoomProject project,
        WorkflowContext workflow,
        string? onlyTask = null,
        bool dryRun = false,
        bool? azureDevOps = null,
        CancellationToken cancellationToken = default)
    {
        var variables = MergeVariables(project.Variables, workflow.VariableOverrides);
        workflow.Variables = variables;

        var stepsToRun = project.Steps
            .Where(step => onlyTask is null || string.Equals(step.Task, onlyTask, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (stepsToRun.Count == 0)
        {
            throw new LoomException($"No step matches task '{onlyTask}'.");
        }

        if (dryRun)
        {
            Console.WriteLine($"Dry run for '{project.Name ?? "workflow"}' - nothing will be executed:");
            Console.WriteLine();
            foreach (var step in stepsToRun)
            {
                var stepDisplayName = string.IsNullOrWhiteSpace(step.DisplayName)
                    ? step.Task
                    : VariableExpander.ExpandOrDefault(step.DisplayName, variables);
                var retrySuffix = step.Retries > 0 ? $" (up to {step.Retries} retries)" : "";
                var timeoutSuffix = step.TimeoutSeconds is { } seconds ? $" (timeout {TimeSpan.FromSeconds(seconds)})" : "";
                Console.WriteLine($"  [{step.Task}] {stepDisplayName}{retrySuffix}{timeoutSuffix}");
            }

            return;
        }

        var secretValues = project.Secrets
            .Select(key => variables.GetValueOrDefault(key))
            .Where(value => !string.IsNullOrEmpty(value))
            .Select(value => value!)
            .ToList();
        var logger = secretValues.Count > 0 ? new RedactingLogger(workflow.Logger, secretValues) : workflow.Logger;
        var adoMode = azureDevOps ?? AzureDevOpsLogging.IsRunningInAzureDevOps;

        foreach (var step in stepsToRun)
        {
            var displayName = string.IsNullOrWhiteSpace(step.DisplayName)
                ? step.Task
                : VariableExpander.Expand(step.DisplayName, variables);

            var task = _taskRegistry.Resolve(step.Task);
            var attempts = Math.Max(1, step.Retries + 1);
            var timeout = step.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;

            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                logger.LogInformation("==> {DisplayName}{AttemptSuffix}", displayName, attempts > 1 ? $" (attempt {attempt}/{attempts})" : "");

                var stepContext = new StepContext
                {
                    Workflow = workflow,
                    DisplayName = displayName,
                    Inputs = VariableExpander.ExpandAll(step.Inputs, variables),
                };

                using var timeoutCts = timeout is not null
                    ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                    : null;
                if (timeoutCts is not null)
                {
                    timeoutCts.CancelAfter(timeout!.Value);
                }

                var stepToken = timeoutCts?.Token ?? cancellationToken;

                Exception failure;
                try
                {
                    await task.ExecuteAsync(stepContext, stepToken).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (timeoutCts is not null && timeoutCts.IsCancellationRequested)
                {
                    failure = new LoomTaskException($"Step '{displayName}' timed out after {timeout}.");
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                if (attempt < attempts)
                {
                    logger.LogWarning("Step '{DisplayName}' failed (attempt {Attempt}/{Attempts}): {Message} - retrying.", displayName, attempt, attempts, failure.Message);
                    continue;
                }

                if (adoMode)
                {
                    AzureDevOpsLogging.LogIssue("error", $"{displayName}: {failure.Message}");
                }

                throw failure;
            }
        }
    }

    private static ConcurrentDictionary<string, string> MergeVariables(
        IReadOnlyDictionary<string, string> projectDefaults,
        IReadOnlyDictionary<string, string> overrides)
    {
        var merged = new ConcurrentDictionary<string, string>(projectDefaults, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in overrides)
        {
            merged[key] = value;
        }

        return merged;
    }
}
