using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Tags the CI run, e.g. with the version or <c>release</c>. In Azure Pipelines each tag is shown on
/// the run, and can filter the list of runs and trigger release pipelines
/// (<c>##vso[build.addbuildtag]</c>). Elsewhere it does nothing and says so: GitHub Actions has no
/// run tags, and a local run has no CI system.
/// </summary>
[TaskDescription("Tags the CI run, e.g. with $(build_version) or release: in Azure Pipelines, tags shown on the run that can filter runs and trigger release pipelines. Does nothing outside Azure Pipelines.")]
public sealed class CiBuildTagTask : ITask
{
    public string Name => "ci-build-tag";

    /// <summary>The tags, e.g. <c>$(build_version)</c> or <c>release</c>, each on one line. The input is named <c>tag</c>.</summary>
    [TaskInput(Name = "tag", Required = true, Description = "The tags, e.g. $(build_version) or release, each on one line.")]
    public IReadOnlyList<InputString>? Tags { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "tag");
        var tags = options.GetRequiredList("tag", Tags).Select(tag => tag.Trim()).Distinct(StringComparer.Ordinal).ToList();

        foreach (var tag in tags)
        {
            if (tag.Length == 0)
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': a tag can't be empty.");
            }

            if (tag.IndexOfAny(['\r', '\n']) >= 0)
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': a tag must be one line.");
            }
        }

        var logger = context.Workflow.Logger;
        var added = tags.Where(context.Workflow.AddCiBuildTag).ToList();
        if (added.Count > 0)
        {
            logger.LogInformation("Tagged the run: {Tags}.", string.Join(", ", added));
        }
        else
        {
            logger.LogInformation(
                "Run not tagged with {Tags}: {Reason}.",
                string.Join(", ", tags),
                context.Workflow.CiSystem == CiSystem.GitHubActions
                    ? "GitHub Actions has no run tags"
                    : "not running in Azure Pipelines");
        }

        return Task.CompletedTask;
    }
}
