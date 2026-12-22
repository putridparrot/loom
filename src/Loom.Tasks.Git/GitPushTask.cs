using Loom.Core;

namespace Loom.Tasks.Git;

/// <summary>
/// Runs <c>git push</c>. Credentials come from git's own configuration (a credential helper, or
/// the token CI checks out with); to pass a token yourself, use an <c>http.extraHeader</c> in
/// <see cref="EnvironmentVariables"/> (<c>GIT_CONFIG_*</c>) rather than putting it in a URL.
/// </summary>
public sealed class GitPushTask : ITask
{
    public string Name => "git-push";

    /// <summary>The repository, relative to the workflow's working directory. Defaults to <c>.</c>.</summary>
    public InputString Directory { get; init; }

    /// <summary>Defaults to <c>origin</c>.</summary>
    public InputString Remote { get; init; }

    /// <summary>What to push: branches, tags or refspecs, e.g. <c>v1.2.3</c> or <c>main</c>. Defaults to git's own default (the current branch). The input is named <c>ref</c>.</summary>
    [TaskInput(Name = "ref")]
    public IReadOnlyList<InputString>? Refs { get; init; }

    /// <summary>Also push every tag (<c>--tags</c>). Defaults to false.</summary>
    public bool? Tags { get; init; }

    /// <summary>Overwrite the remote only if it hasn't moved since it was fetched (<c>--force-with-lease</c>). Defaults to false.</summary>
    public bool? ForceWithLease { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>git</c>.</summary>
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
