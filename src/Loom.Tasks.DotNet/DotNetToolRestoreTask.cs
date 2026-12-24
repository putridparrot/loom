using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>
/// Runs <c>dotnet tool restore</c>, installing the local tools listed in the repository's tool
/// manifest (<c>.config/dotnet-tools.json</c>), usually as a build's first step.
/// </summary>
[TaskDescription("Runs dotnet tool restore, installing the local tools in the repository's tool manifest; usually a build's first step.")]
public sealed class DotNetToolRestoreTask : ITask, IRunsPrograms
{
    public string Name => "dotnet-tool-restore";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["dotnet"];

    /// <summary>The tool manifest, relative to the working directory. Defaults to the one <c>dotnet</c> finds.</summary>
    [TaskInput(Description = "The tool manifest, relative to the working directory. Defaults to the one dotnet finds (.config/dotnet-tools.json).")]
    public InputString ToolManifest { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for dotnet.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) =>
        DotNetCli.RunAsync(context, "tool restore", BuildArguments(context), Options(context).GetEnvironment("environmentVariables", EnvironmentVariables), cancellationToken);

    internal List<string> BuildArguments(StepContext context)
    {
        var arguments = new List<string> { "tool", "restore" };
        DotNetCli.AddOption(arguments, "--tool-manifest", Options(context).GetOptional("toolManifest", ToolManifest));
        return arguments;
    }

    private static TaskOptions Options(StepContext context) => new(context, "toolManifest", "environmentVariables");
}
