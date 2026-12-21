using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet test</c> against a project, a solution, or a comma-separated list of projects.</summary>
public sealed class DotNetTestTask : ITask
{
    public string Name => "dotnet-test";

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var projects = SplitCommaSeparated(context.GetRequiredInput("project"));
        var failures = new List<string>();

        foreach (var project in projects)
        {
            var exitCode = await ProcessRunner.RunAsync(
                "dotnet",
                BuildArguments(context, project),
                context.Workflow.WorkingDirectory,
                context.Workflow.Logger,
                cancellationToken).ConfigureAwait(false);

            if (exitCode != 0)
            {
                failures.Add($"'{project}' exited with code {exitCode}");
            }
        }

        if (failures.Count > 0)
        {
            throw new LoomTaskException(
                $"Step '{context.DisplayName}': 'dotnet test' failed for {failures.Count} project(s): {string.Join("; ", failures)}");
        }
    }

    /// <summary>Separated from <see cref="ExecuteAsync"/> so it can be unit tested without running the real CLI.</summary>
    internal static List<string> BuildArguments(StepContext context, string project)
    {
        var arguments = new List<string> { "test", project, "--configuration", context.GetInput("configuration", "Release") };

        if (context.GetBool("noBuild"))
        {
            arguments.Add("--no-build");
        }

        var filter = context.GetInputOrDefault("filter");
        if (!string.IsNullOrWhiteSpace(filter))
        {
            arguments.Add("--filter");
            arguments.Add(filter);
        }

        return arguments;
    }

    private static IReadOnlyList<string> SplitCommaSeparated(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
