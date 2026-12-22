using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet publish</c> to produce a deployable app.</summary>
public sealed class DotNetPublishTask : ITask
{
    public string Name => "dotnet-publish";

    /// <summary>The project to publish. Required.</summary>
    [TaskInput(Required = true)]
    public InputString Project { get; init; }

    /// <summary>Defaults to <c>Release</c>.</summary>
    public InputString Configuration { get; init; }

    /// <summary>Where to put the published app (<c>--output</c>).</summary>
    public InputString Output { get; init; }

    /// <summary>A runtime identifier, e.g. <c>linux-x64</c>.</summary>
    public InputString Runtime { get; init; }

    /// <summary>A target framework, for a project with several.</summary>
    public InputString Framework { get; init; }

    /// <summary>True or false to choose; unset leaves it to the project.</summary>
    public bool? SelfContained { get; init; }

    /// <summary>Skip building first. Defaults to false.</summary>
    public bool? NoBuild { get; init; }

    /// <summary>Skip the implicit restore. Defaults to false.</summary>
    public bool? NoRestore { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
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
