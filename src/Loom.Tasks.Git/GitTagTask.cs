using Loom.Core;

namespace Loom.Tasks.Git;

/// <summary>
/// Runs <c>git tag</c> to tag a commit. With a <see cref="Message"/> the tag is annotated, which
/// needs <c>user.name</c> and <c>user.email</c> set in git. Push it with <see cref="GitPushTask"/>.
/// </summary>
[TaskDescription("Runs git tag to tag a commit; annotated when a message is given. Push it with git-push.")]
public sealed class GitTagTask : ITask, IRunsPrograms
{
    public string Name => "git-tag";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["git"];

    /// <summary>The repository, relative to the workflow's working directory. Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The repository, relative to the working directory. Defaults to the working directory.")]
    public InputString Directory { get; init; }

    /// <summary>The tag's name, e.g. <c>v$(version)</c>. Required.</summary>
    [TaskInput(Required = true, Description = "The tag's name, e.g. v$(version).")]
    public InputString Tag { get; init; }

    /// <summary>Makes an annotated tag with this message. Without it, the tag is lightweight.</summary>
    [TaskInput(Description = "Make an annotated tag with this message. Without it, the tag is lightweight.")]
    public InputString Message { get; init; }

    /// <summary>The commit to tag. Defaults to <c>HEAD</c>.</summary>
    [TaskInput(Description = "The commit to tag. Defaults to HEAD.")]
    public InputString Commit { get; init; }

    /// <summary>Move the tag if it already exists. Defaults to false, which makes an existing tag an error.</summary>
    [TaskInput(Description = "Move the tag if it already exists. Defaults to false, which makes an existing tag an error.")]
    public bool? Force { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>git</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for git.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = Options(context);
        await ProcessRunner.RunCheckedAsync(
            context,
            "git tag",
            "git",
            BuildArguments(options),
            new ProcessRunOptions { EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables) },
            cancellationToken,
            Path.Combine(context.Workflow.WorkingDirectory, options.Get("directory", Directory, "."))).ConfigureAwait(false);
    }

    internal List<string> BuildArguments(StepContext context) => BuildArguments(Options(context));

    private List<string> BuildArguments(TaskOptions options)
    {
        var arguments = new List<string> { "tag" };
        if (options.GetOptional("message", Message) is { } message)
        {
            arguments.AddRange(["--annotate", "--message", message]);
        }

        if (options.GetBool("force", Force))
        {
            arguments.Add("--force");
        }

        arguments.Add(options.GetRequired("tag", Tag));
        if (options.GetOptional("commit", Commit) is { } commit)
        {
            arguments.Add(commit);
        }

        return arguments;
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "directory", "tag", "message", "commit", "force", "environmentVariables");
}
