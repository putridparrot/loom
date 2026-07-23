using Loom.Core;

namespace Loom.Tasks.Git;

/// <summary>Runs <c>git checkout</c> in an existing repository.</summary>
public sealed class GitCheckoutTask : ITask
{
    public string Name => "git-checkout";

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var reference = context.GetRequiredInput("ref");
        var repositoryDirectory = Path.Combine(context.Workflow.WorkingDirectory, context.GetInput("directory", "."));

        var arguments = new List<string> { "checkout" };
        if (context.GetInput("createBranch", "false") == "true")
        {
            arguments.Add("-b");
        }

        arguments.Add(reference);

        var exitCode = await ProcessRunner.RunAsync(
            "git",
            arguments,
            repositoryDirectory,
            context.Workflow.Logger,
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': 'git checkout' exited with code {exitCode}.");
        }
    }
}
