using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Sets the CI run's build number, typically to the version <c>git-version</c> worked out, so the
/// pipeline run and what it builds share a version. In Azure Pipelines it becomes the run's name
/// and <c>$(Build.BuildNumber)</c> for later steps and jobs (<c>##vso[build.updatebuildnumber]</c>).
/// Elsewhere it does nothing and says so: GitHub Actions has no build number to set, and a local
/// run has no CI system.
/// </summary>
/// <remarks>
/// The number is checked against Azure Pipelines' rules wherever it runs, so a workflow that
/// works locally doesn't fail in the pipeline: at most 255 characters, none of
/// <c>" / : &lt; &gt; \ | ? @ *</c>, and not ending with <c>.</c>.
/// </remarks>
[TaskDescription("Sets the CI run's build number, e.g. to $(build_version) from git-version: in Azure Pipelines the run's name and $(Build.BuildNumber). Does nothing outside Azure Pipelines.")]
public sealed class CiBuildNumberTask : ITask
{
    private const int MaxLength = 255;
    private static readonly char[] Disallowed = ['"', '/', ':', '<', '>', '\\', '|', '?', '@', '*'];

    public string Name => "ci-build-number";

    /// <summary>The build number, e.g. <c>$(build_version)</c>.</summary>
    [TaskInput(Required = true, Description = "The build number, e.g. $(build_version). At most 255 characters, no quotes, slashes, colons, angle brackets, pipes, question marks, @ or *, and not ending with '.'.")]
    public InputString Number { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "number");
        var number = options.GetRequired("number", Number).Trim();

        var problem = Check(number);
        if (problem is not null)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{number}' can't be a build number: {problem}.");
        }

        if (context.Workflow.SetCiBuildNumber(number))
        {
            context.Workflow.Logger.LogInformation("Set the build number to {Number}.", number);
        }
        else
        {
            context.Workflow.Logger.LogInformation(
                "Build number not set to {Number}: {Reason}.",
                number,
                context.Workflow.CiSystem == CiSystem.GitHubActions
                    ? "GitHub Actions has no build number (a run's name comes from run-name in the workflow file)"
                    : "not running in Azure Pipelines");
        }

        return Task.CompletedTask;
    }

    /// <summary>What's wrong with <paramref name="number"/> as an Azure Pipelines build number, or null.</summary>
    internal static string? Check(string number)
    {
        if (number.Length > MaxLength)
        {
            return $"it is {number.Length} characters long, and the most is {MaxLength}";
        }

        if (number.IndexOfAny(['\r', '\n']) >= 0)
        {
            return "it must be one line";
        }

        var index = number.IndexOfAny(Disallowed);
        if (index >= 0)
        {
            return $"it contains '{number[index]}'; none of \" / : < > \\ | ? @ * is allowed";
        }

        return number.EndsWith('.') ? "it can't end with '.'" : null;
    }
}
