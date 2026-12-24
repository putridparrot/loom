using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet pack</c> to produce NuGet packages.</summary>
[TaskDescription("Runs dotnet pack to produce NuGet packages.")]
public sealed class DotNetPackTask : ITask, IRunsPrograms
{
    public string Name => "dotnet-pack";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["dotnet"];

    /// <summary>The project or solution to pack. Required.</summary>
    [TaskInput(Required = true, Description = "The project or solution to pack.")]
    public InputString Project { get; init; }

    /// <summary>Defaults to <c>Release</c>.</summary>
    [TaskInput(Description = "The build configuration. Defaults to Release.")]
    public InputString Configuration { get; init; }

    /// <summary>Where to put the packages (<c>--output</c>).</summary>
    [TaskInput(Description = "The directory to put the packages in.")]
    public InputString Output { get; init; }

    /// <summary>The package version, overriding the project's (<c>-p:Version=...</c>).</summary>
    [TaskInput(Description = "The package version, overriding the project's.")]
    public InputString Version { get; init; }

    /// <summary>Also produce symbol packages. Defaults to false.</summary>
    [TaskInput(Description = "Also produce symbol packages. Defaults to false.")]
    public bool? IncludeSymbols { get; init; }

    /// <summary>Skip building first. Defaults to false.</summary>
    [TaskInput(Description = "Skip building first, e.g. after a dotnet-build step. Defaults to false.")]
    public bool? NoBuild { get; init; }

    /// <summary>Skip the implicit restore. Defaults to false.</summary>
    [TaskInput(Description = "Skip the implicit restore, e.g. after a dotnet-restore step. Defaults to false.")]
    public bool? NoRestore { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for dotnet.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) =>
        DotNetCli.RunAsync(context, "pack", BuildArguments(context), Options(context).GetEnvironment("environmentVariables", EnvironmentVariables), cancellationToken);

    private static TaskOptions Options(StepContext context) =>
        new(context, "project", "configuration", "output", "version", "includeSymbols", "noBuild", "noRestore", "environmentVariables");

    internal List<string> BuildArguments(StepContext context)
    {
        var options = Options(context);
        var arguments = new List<string>
        {
            "pack",
            options.GetRequired("project", Project),
            "--configuration",
            options.Get("configuration", Configuration, "Release"),
        };

        DotNetCli.AddOption(arguments, "--output", options.GetOptional("output", Output));

        if (options.GetOptional("version", Version) is { } version)
        {
            arguments.Add($"-p:Version={version}");
        }

        if (options.GetBool("includeSymbols", IncludeSymbols))
        {
            arguments.Add("--include-symbols");
        }

        if (options.GetBool("noBuild", NoBuild))
        {
            arguments.Add("--no-build");
        }

        if (options.GetBool("noRestore", NoRestore))
        {
            arguments.Add("--no-restore");
        }

        return arguments;
    }
}
