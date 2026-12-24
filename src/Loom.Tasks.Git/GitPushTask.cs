using Loom.Core;

namespace Loom.Tasks.Git;

/// <summary>
/// Runs <c>git push</c>. Credentials come from git's own configuration (a credential helper, or
/// the token CI checks out with); to pass a token yourself, use an <c>http.extraHeader</c> in
/// <see cref="EnvironmentVariables"/> (<c>GIT_CONFIG_*</c>) rather than putting it in a URL.
/// </summary>
[TaskDescription("Runs git push, using the credentials git is already configured with.")]
public sealed class GitPushTask : ITask, IRunsPrograms
{
    public string Name => "git-push";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["git"];

    /// <summary>The repository, relative to the workflow's working directory. Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The repository, relative to the working directory. Defaults to the working directory.")]
    public InputString Directory { get; init; }

    /// <summary>Defaults to <c>origin</c>.</summary>
    [TaskInput(Description = "The remote to push to. Defaults to origin.")]
    public InputString Remote { get; init; }

    /// <summary>What to push: branches, tags or refspecs, e.g. <c>v1.2.3</c> or <c>main</c>. Defaults to git's own default (the current branch). The input is named <c>ref</c>.</summary>
    [TaskInput(Name = "ref", Description = "What to push: branches, tags or refspecs, e.g. main or v1.2.3. Defaults to the current branch.")]
    public IReadOnlyList<InputString>? Refs { get; init; }

    /// <summary>Also push every tag (<c>--tags</c>). Defaults to false.</summary>
    [TaskInput(Description = "Also push every tag. Defaults to false.")]
    public bool? Tags { get; init; }

    /// <summary>Overwrite the remote only if it hasn't moved since it was fetched (<c>--force-with-lease</c>). Defaults to false.</summary>
    [TaskInput(Description = "Overwrite the remote only if it hasn't moved since it was fetched (--force-with-lease). Defaults to false.")]
    public bool? ForceWithLease { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>git</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for git.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = Options(context);
        await ProcessRunner.RunCheckedAsync(
            context,
            "git push",
            "git",
            BuildArguments(options),
            new ProcessRunOptions { EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables) },
            cancellationToken,
            Path.Combine(context.Workflow.WorkingDirectory, options.Get("directory", Directory, "."))).ConfigureAwait(false);
    }

    internal List<string> BuildArguments(StepContext context) => BuildArguments(Options(context));

    private List<string> BuildArguments(TaskOptions options)
    {
        var arguments = new List<string> { "push" };
        if (options.GetBool("tags", Tags))
        {
            arguments.Add("--tags");
        }

        if (options.GetBool("forceWithLease", ForceWithLease))
        {
            arguments.Add("--force-with-lease");
        }

        arguments.Add(options.Get("remote", Remote, "origin"));
        arguments.AddRange(options.GetList("ref", Refs));
        return arguments;
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "directory", "remote", "ref", "tags", "forceWithLease", "environmentVariables");
}
