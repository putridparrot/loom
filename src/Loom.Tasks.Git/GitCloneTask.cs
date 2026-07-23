using Loom.Core;

namespace Loom.Tasks.Git;

/// <summary>Runs <c>git clone</c>.</summary>
public sealed class GitCloneTask : ITask
{
    public string Name => "git-clone";

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var repository = context.GetRequiredInput("repository");

        var arguments = new List<string> { "clone" };

        var branch = context.GetInputOrDefault("branch");
        if (!string.IsNullOrWhiteSpace(branch))
        {
            arguments.Add("--branch");
            arguments.Add(branch);
        }

        var depth = context.GetInputOrDefault("depth");
        if (!string.IsNullOrWhiteSpace(depth))
        {
            arguments.Add("--depth");
            arguments.Add(depth);
        }

        if (context.GetInput("submodules", "false") == "true")
        {
            arguments.Add("--recurse-submodules");
        }

        arguments.Add(repository);

        var destination = context.GetInputOrDefault("destination");
        if (!string.IsNullOrWhiteSpace(destination))
        {
            arguments.Add(destination);
        }

        var exitCode = await ProcessRunner.RunAsync(
            "git",
            arguments,
            context.Workflow.WorkingDirectory,
            context.Workflow.Logger,
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': 'git clone' exited with code {exitCode}.");
        }
    }
}
