using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet test</c> against one or more projects or solutions, one after another, reporting every failure together.</summary>
[TaskDescription("Runs dotnet test on one or more projects or solutions, one after another, and reports every failure together.")]
public sealed class DotNetTestTask : ITask
{
    public string Name => "dotnet-test";

    /// <summary>The projects or solutions to test. Required. The input is named <c>project</c>.</summary>
    [TaskInput(Name = "project", Required = true, Description = "The projects or solutions to test.")]
    public IReadOnlyList<InputString>? Projects { get; init; }

    /// <summary>Defaults to <c>Release</c>.</summary>
    [TaskInput(Description = "The build configuration. Defaults to Release.")]
    public InputString Configuration { get; init; }

    /// <summary>Skip building first. Defaults to false.</summary>
    [TaskInput(Description = "Skip building first, e.g. after a dotnet-build step. Defaults to false.")]
    public bool? NoBuild { get; init; }

    /// <summary>A <c>dotnet test --filter</c> expression.</summary>
    [TaskInput(Description = "A dotnet test --filter expression, to run only some tests.")]
    public InputString Filter { get; init; }

    /// <summary>Skip restoring first. Defaults to false.</summary>
    [TaskInput(Description = "Skip the implicit restore, e.g. after a dotnet-restore step. Defaults to false.")]
    public bool? NoRestore { get; init; }

    /// <summary>The target framework to test, e.g. <c>net10.0</c>, for a project with several.</summary>
    [TaskInput(Description = "The target framework to test, e.g. net10.0, for a project with several.")]
    public InputString Framework { get; init; }

    /// <summary>Test loggers, one <c>--logger</c> each, e.g. <c>trx</c> or <c>trx;LogFileName=results.trx</c>. The input is named <c>logger</c>.</summary>
    [TaskInput(Name = "logger", Description = "Test loggers, one --logger each, e.g. trx or trx;LogFileName=results.trx.")]
    public IReadOnlyList<InputString>? Loggers { get; init; }

    /// <summary>Where to write test results and coverage, relative to the working directory (<c>--results-directory</c>).</summary>
    [TaskInput(Description = "Where to write test results and coverage, relative to the working directory.")]
    public InputString ResultsDirectory { get; init; }

    /// <summary>Data collectors, one <c>--collect</c> each, e.g. <c>XPlat Code Coverage</c> for Coverlet coverage. The input is named <c>collect</c>.</summary>
    [TaskInput(Description = "Data collectors, one --collect each, e.g. XPlat Code Coverage.")]
    public IReadOnlyList<InputString>? Collect { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for dotnet.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        var runOptions = new ProcessRunOptions { EnvironmentVariables = DotNetCli.WithDefaults(Options(context).GetEnvironment("environmentVariables", EnvironmentVariables)) };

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
        var noRestore = options.GetBool("noRestore", NoRestore);
        var framework = options.GetOptional("framework", Framework);
        var loggers = options.GetList("logger", Loggers);
        var resultsDirectory = options.GetOptional("resultsDirectory", ResultsDirectory);
        var collectors = options.GetList("collect", Collect);

        return projects.Select(project =>
        {
            var arguments = new List<string> { "test", project, "--configuration", configuration };

            if (noBuild)
            {
                arguments.Add("--no-build");
            }

            if (noRestore)
            {
                arguments.Add("--no-restore");
            }

            DotNetCli.AddOption(arguments, "--framework", framework);
            DotNetCli.AddOption(arguments, "--filter", filter);
            DotNetCli.AddEach(arguments, "--logger", loggers);
            DotNetCli.AddOption(arguments, "--results-directory", resultsDirectory);
            DotNetCli.AddEach(arguments, "--collect", collectors);

            return (project, arguments);
        }).ToList();
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "project", "configuration", "noBuild", "filter", "noRestore", "framework", "logger", "resultsDirectory", "collect", "environmentVariables");
}
