using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet publish</c> to produce a deployable app.</summary>
[TaskDescription("Runs dotnet publish to produce an app ready to deploy.")]
public sealed class DotNetPublishTask : ITask, IRunsPrograms
{
    public string Name => "dotnet-publish";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["dotnet"];

    /// <summary>The project to publish. Required.</summary>
    [TaskInput(Required = true, Description = "The project to publish.")]
    public InputString Project { get; init; }

    /// <summary>Defaults to <c>Release</c>.</summary>
    [TaskInput(Description = "The build configuration. Defaults to Release.")]
    public InputString Configuration { get; init; }

    /// <summary>Where to put the published app (<c>--output</c>).</summary>
    [TaskInput(Description = "The directory to put the published app in.")]
    public InputString Output { get; init; }

    /// <summary>A runtime identifier, e.g. <c>linux-x64</c>.</summary>
    [TaskInput(Description = "A runtime identifier, e.g. linux-x64.")]
    public InputString Runtime { get; init; }

    /// <summary>A target framework, for a project with several.</summary>
    [TaskInput(Description = "The target framework, for a project with several.")]
    public InputString Framework { get; init; }

    /// <summary>True or false to choose; unset leaves it to the project.</summary>
    [TaskInput(Description = "Include the .NET runtime (true) or not (false). Defaults to what the project says.")]
    public bool? SelfContained { get; init; }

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
        DotNetCli.RunAsync(context, "publish", BuildArguments(context), Options(context).GetEnvironment("environmentVariables", EnvironmentVariables), cancellationToken);

    private static TaskOptions Options(StepContext context) =>
        new(context, "project", "configuration", "output", "runtime", "framework", "selfContained", "noBuild", "noRestore", "environmentVariables");

    internal List<string> BuildArguments(StepContext context)
    {
        var options = Options(context);
        var arguments = new List<string>
        {
            "publish",
            options.GetRequired("project", Project),
            "--configuration",
            options.Get("configuration", Configuration, "Release"),
        };

        DotNetCli.AddOption(arguments, "--output", options.GetOptional("output", Output));
        DotNetCli.AddOption(arguments, "--runtime", options.GetOptional("runtime", Runtime));
        DotNetCli.AddOption(arguments, "--framework", options.GetOptional("framework", Framework));

        switch (options.GetOptionalBool("selfContained", SelfContained))
        {
            case true:
                arguments.Add("--self-contained");
                break;
            case false:
                arguments.Add("--no-self-contained");
                break;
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
