using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet restore</c>, typically once before builds and tests that pass <c>NoRestore</c>.</summary>
public sealed class DotNetRestoreTask : ITask
{
    public string Name => "dotnet-restore";

    /// <summary>The project or solution. Defaults to the one in the working directory.</summary>
    public InputString Project { get; init; }

    /// <summary>Fail if a lock file (<c>packages.lock.json</c>) would change. Defaults to false.</summary>
    public bool? LockedMode { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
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
