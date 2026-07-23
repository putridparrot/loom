using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet build</c> against a project or solution.</summary>
public sealed class DotNetBuildTask : ITask
{
    public string Name => "dotnet-build";

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var project = context.GetRequiredInput("project");
        var configuration = context.GetInput("configuration", "Release");

        var arguments = new List<string> { "build", project, "--configuration", configuration };
        if (context.GetInputOrDefault("noRestore") is "true")
        {
            arguments.Add("--no-restore");
        }

        var exitCode = await ProcessRunner.RunAsync(
            "dotnet",
            arguments,
            context.Workflow.WorkingDirectory,
            context.Workflow.Logger,
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': 'dotnet build' exited with code {exitCode}.");
        }
    }
}
