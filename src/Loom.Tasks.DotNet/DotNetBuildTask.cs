using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>
/// Runs <c>dotnet build</c> against a project or solution. Set the options as properties in C#
/// (<c>new DotNetBuildTask { Project = "MyApp.csproj" }</c>) or as string inputs, not both.
/// </summary>
[TaskDescription("Runs dotnet build on a project or solution.")]
public sealed class DotNetBuildTask : ITask, IRunsPrograms
{
    public string Name => "dotnet-build";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["dotnet"];

    /// <summary>The project or solution to build. Required.</summary>
    [TaskInput(Required = true, Description = "The project or solution to build.")]
    public InputString Project { get; init; }

    /// <summary>Defaults to <c>Release</c>.</summary>
    [TaskInput(Description = "The build configuration. Defaults to Release.")]
    public InputString Configuration { get; init; }

    /// <summary>Skip the implicit restore. Defaults to false.</summary>
    [TaskInput(Description = "Skip the implicit restore, e.g. after a dotnet-restore step. Defaults to false.")]
    public bool? NoRestore { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for dotnet.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) =>
        DotNetCli.RunAsync(context, "build", BuildArguments(context), Options(context).GetEnvironment("environmentVariables", EnvironmentVariables), cancellationToken);

    private static TaskOptions Options(StepContext context) => new(context, "project", "configuration", "noRestore", "environmentVariables");

    internal List<string> BuildArguments(StepContext context)
    {
        var options = Options(context);

        var arguments = new List<string>
        {
            "build",
            options.GetRequired("project", Project),
            "--configuration",
            options.Get("configuration", Configuration, "Release"),
        };

        if (options.GetBool("noRestore", NoRestore))
        {
            arguments.Add("--no-restore");
        }

        return arguments;
    }
}
