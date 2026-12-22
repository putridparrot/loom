using Loom.Core;

namespace Loom.Tasks.Git;

/// <summary>Runs <c>git checkout</c> in an existing repository.</summary>
public sealed class GitCheckoutTask : ITask
{
    public string Name => "git-checkout";

    /// <summary>The repository, relative to the workflow's working directory. Defaults to <c>.</c>.</summary>
    public InputString Directory { get; init; }

    /// <summary>A branch, tag or commit. Required.</summary>
    [TaskInput(Required = true)]
    public InputString Ref { get; init; }

    /// <summary>Create <see cref="Ref"/> as a new branch (<c>git checkout -b</c>). Defaults to false.</summary>
    public bool? CreateBranch { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>git</c>.</summary>
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "directory", "ref", "createBranch", "environmentVariables");
        var reference = options.GetRequired("ref", Ref);
        var repositoryDirectory = Path.Combine(context.Workflow.WorkingDirectory, options.Get("directory", Directory, "."));

        var arguments = new List<string> { "checkout" };
        if (options.GetBool("createBranch", CreateBranch))
        {
            arguments.Add("-b");
        }

        arguments.Add(reference);

        await ProcessRunner.RunCheckedAsync(
            context,
            "git checkout",
            "git",
            arguments,
            new ProcessRunOptions { EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables) },
            cancellationToken,
            repositoryDirectory).ConfigureAwait(false);
    }
}
