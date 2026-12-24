using Loom.Core;

namespace Loom.Tasks.Git;

/// <summary>Runs <c>git clone</c>.</summary>
[TaskDescription("Runs git clone.")]
public sealed class GitCloneTask : ITask, IRunsPrograms
{
    public string Name => "git-clone";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["git"];

    /// <summary>The URL or path to clone. Required.</summary>
    [TaskInput(Required = true, Description = "The URL or path to clone.")]
    public InputString Repository { get; init; }

    /// <summary>Where to clone to. git names it after the repository when not set.</summary>
    [TaskInput(Description = "The directory to clone into. Defaults to one named after the repository.")]
    public InputString Destination { get; init; }

    /// <summary>The branch to check out.</summary>
    [TaskInput(Description = "The branch to check out. Defaults to the remote's default branch.")]
    public InputString Branch { get; init; }

    /// <summary>Shallow clone with this many commits.</summary>
    [TaskInput(Description = "Make a shallow clone with this many commits.")]
    public int? Depth { get; init; }

    /// <summary>Clone submodules too. Defaults to false.</summary>
    [TaskInput(Description = "Clone submodules too. Defaults to false.")]
    public bool? Submodules { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>git</c>, e.g. <c>GIT_TERMINAL_PROMPT=0</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for git, e.g. GIT_TERMINAL_PROMPT=0.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) =>
        ProcessRunner.RunCheckedAsync(
            context,
            "git clone",
            "git",
            BuildArguments(context),
            new ProcessRunOptions { EnvironmentVariables = Options(context).GetEnvironment("environmentVariables", EnvironmentVariables) },
            cancellationToken);

    private static TaskOptions Options(StepContext context) =>
        new(context, "repository", "destination", "branch", "depth", "submodules", "environmentVariables");

    internal List<string> BuildArguments(StepContext context)
    {
        var options = Options(context);
        var arguments = new List<string> { "clone" };

        if (options.GetOptional("branch", Branch) is { } branch)
        {
            arguments.Add("--branch");
            arguments.Add(branch);
        }

        if (options.GetInt("depth", Depth) is { } depth)
        {
            if (depth < 1)
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': depth must be at least 1, got {depth}.");
            }

            arguments.Add("--depth");
            arguments.Add(depth.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (options.GetBool("submodules", Submodules))
        {
            arguments.Add("--recurse-submodules");
        }

        arguments.Add(options.GetRequired("repository", Repository));

        if (options.GetOptional("destination", Destination) is { } destination)
        {
            arguments.Add(destination);
        }

        return arguments;
    }
}
