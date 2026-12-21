using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet test</c> against one or more projects or solutions, one after another, reporting every failure together.</summary>
public sealed class DotNetTestTask : ITask
{
    public string Name => "dotnet-test";

    /// <summary>The projects or solutions to test. Required. The input is named <c>project</c>.</summary>
    public IReadOnlyList<InputString>? Projects { get; init; }

    /// <summary>Defaults to <c>Release</c>.</summary>
    public InputString Configuration { get; init; }

    /// <summary>Skip building first. Defaults to false.</summary>
    public bool? NoBuild { get; init; }

    /// <summary>A <c>dotnet test --filter</c> expression.</summary>
    public InputString Filter { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        var runOptions = new ProcessRunOptions { EnvironmentVariables = Options(context).GetEnvironment("environmentVariables", EnvironmentVariables) };

        foreach (var (project, arguments) in BuildCommands(context))
        {
            var exitCode = await ProcessRunner.RunAsync(
                "dotnet",
                arguments,
                context.Workflow.WorkingDirectory,
                context.Workflow.Logger,
                runOptions,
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

    /// <summary>The arguments for each project. Separated from <see cref="ExecuteAsync"/> so it can be unit tested without running the real CLI.</summary>
    internal List<(string Project, List<string> Arguments)> BuildCommands(StepContext context)
    {
        var options = Options(context);
        var projects = options.GetRequiredList("project", Projects);
        var configuration = options.Get("configuration", Configuration, "Release");
        var noBuild = options.GetBool("noBuild", NoBuild);
        var filter = options.GetOptional("filter", Filter);

        return projects.Select(project =>
        {
            var arguments = new List<string> { "test", project, "--configuration", configuration };

            if (noBuild)
            {
                arguments.Add("--no-build");
            }

            if (filter is not null)
            {
                arguments.Add("--filter");
                arguments.Add(filter);
            }

            return (project, arguments);
        }).ToList();
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "project", "configuration", "noBuild", "filter", "environmentVariables");
}
