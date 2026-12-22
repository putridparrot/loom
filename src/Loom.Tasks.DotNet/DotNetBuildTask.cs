using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>
/// Runs <c>dotnet build</c> against a project or solution. Set the options as properties in C#
/// (<c>new DotNetBuildTask { Project = "MyApp.csproj" }</c>) or as string inputs, not both.
/// </summary>
public sealed class DotNetBuildTask : ITask
{
    public string Name => "dotnet-build";

    /// <summary>The project or solution to build. Required.</summary>
    [TaskInput(Required = true)]
    public InputString Project { get; init; }

    /// <summary>Defaults to <c>Release</c>.</summary>
    public InputString Configuration { get; init; }

    /// <summary>Skip the implicit restore. Defaults to false.</summary>
    public bool? NoRestore { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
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
