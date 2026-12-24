using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet restore</c>, typically once before builds and tests that pass <c>NoRestore</c>.</summary>
[TaskDescription("Runs dotnet restore, typically once before builds and tests that set noRestore.")]
public sealed class DotNetRestoreTask : ITask, IRunsPrograms
{
    public string Name => "dotnet-restore";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["dotnet"];

    /// <summary>The project or solution. Defaults to the one in the working directory.</summary>
    [TaskInput(Description = "The project or solution. Defaults to the one in the working directory.")]
    public InputString Project { get; init; }

    /// <summary>Fail if a lock file (<c>packages.lock.json</c>) would change. Defaults to false.</summary>
    [TaskInput(Description = "Fail if the lock file (packages.lock.json) would change. Defaults to false.")]
    public bool? LockedMode { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for dotnet.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) =>
        DotNetCli.RunAsync(context, "restore", BuildArguments(context), Options(context).GetEnvironment("environmentVariables", EnvironmentVariables), cancellationToken);

    private static TaskOptions Options(StepContext context) => new(context, "project", "lockedMode", "environmentVariables");

    internal List<string> BuildArguments(StepContext context)
    {
        var options = Options(context);
        var arguments = new List<string> { "restore" };

        if (options.GetOptional("project", Project) is { } project)
        {
            arguments.Add(project);
        }

        if (options.GetBool("lockedMode", LockedMode))
        {
            arguments.Add("--locked-mode");
        }

        return arguments;
    }
}
