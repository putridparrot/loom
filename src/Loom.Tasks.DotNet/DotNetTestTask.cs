using System.Xml;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.DotNet;

/// <summary>
/// Runs <c>dotnet test</c> against one or more projects or solutions, one after another, reporting
/// every failure together. With <see cref="PublishResults"/>, each project's results are counted in
/// the log and published to the CI system, failed or not: the Tests tab in Azure Pipelines, the job
/// summary in GitHub Actions.
/// </summary>
[TaskDescription("Runs dotnet test on one or more projects or solutions, one after another, and reports every failure together; with publishResults, publishes the results to the CI system (the Tests tab in Azure Pipelines, the job summary in GitHub Actions).")]
public sealed class DotNetTestTask : ITask
{
    private const string DefaultResultsDirectory = "TestResults";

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

    /// <summary>
    /// Count each project's results in the log and publish them to the CI system, failed or not:
    /// the Tests tab in Azure Pipelines, the job summary in GitHub Actions. Adds a <c>trx</c> logger
    /// unless one is given, and writes results to <see cref="ResultsDirectory"/>, by default a folder
    /// per project, <c>TestResults/&lt;project name&gt;</c>, so steps running at once keep theirs
    /// apart. Defaults to false.
    /// </summary>
    [TaskInput(Description = "Count each project's results in the log and publish them to the CI system, failed or not: the Tests tab in Azure Pipelines, the job summary in GitHub Actions. Adds a trx logger unless one is given; results go to resultsDirectory, by default a folder per project under TestResults, so steps running at once keep theirs apart. Defaults to false.")]
    public bool? PublishResults { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        var options = Options(context);
        var runOptions = new ProcessRunOptions { EnvironmentVariables = DotNetCli.WithDefaults(options.GetEnvironment("environmentVariables", EnvironmentVariables)) };
        var publish = options.GetBool("publishResults", PublishResults);

        var commands = BuildCommands(context);
        foreach (var (project, arguments) in commands)
        {
            var resultsPath = ResultsPath(context, arguments);
            var before = publish ? TrxFiles(resultsPath) : null;
            var exitCode = await ProcessRunner.RunAsync(
                context,
                "dotnet",
                arguments,
                runOptions,
                cancellationToken).ConfigureAwait(false);

            if (exitCode != 0)
            {
                failures.Add($"'{project}' exited with code {exitCode}");
            }

            if (before is not null)
            {
                var title = commands.Count > 1 ? $"{context.DisplayName}: {Path.GetFileName(project)}" : context.DisplayName;
                Publish(context, project, title, resultsPath, NewFiles(before, TrxFiles(resultsPath)));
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

        var publish = options.GetBool("publishResults", PublishResults);
        if (publish && !loggers.Any(IsTrxLogger))
        {
            loggers = [.. loggers, "trx"];
        }

        return projects.Select(project =>
        {
            // Publishing finds a project's results as the .trx files that are new in its folder, so by
            // default each project gets a folder of its own: steps running at once then don't mix them.
            var projectResults = resultsDirectory
                ?? (publish ? Path.Combine(DefaultResultsDirectory, Path.GetFileNameWithoutExtension(project)) : null);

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
            DotNetCli.AddOption(arguments, "--results-directory", projectResults);
            DotNetCli.AddEach(arguments, "--collect", collectors);

            return (project, arguments);
        }).ToList();
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "project", "configuration", "noBuild", "filter", "noRestore", "framework", "logger", "resultsDirectory", "collect", "environmentVariables", "publishResults");

    /// <summary>The full path of the <c>--results-directory</c> in <paramref name="arguments"/>.</summary>
    private static string ResultsPath(StepContext context, List<string> arguments)
    {
        var index = arguments.IndexOf("--results-directory");
        return Path.GetFullPath(Path.Combine(context.Workflow.WorkingDirectory, index >= 0 ? arguments[index + 1] : DefaultResultsDirectory));
    }

    /// <summary><c>trx</c>, or <c>trx;LogFileName=...</c>, ignoring case.</summary>
    private static bool IsTrxLogger(string logger) =>
        logger.StartsWith("trx", StringComparison.OrdinalIgnoreCase) && (logger.Length == 3 || logger[3] == ';');

    /// <summary>The <c>.trx</c> files in <paramref name="directory"/> and when each was last written.</summary>
    private static Dictionary<string, DateTime> TrxFiles(string directory) =>
        Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFiles("*.trx").ToDictionary(file => file.FullName, file => file.LastWriteTimeUtc)
            : [];

    /// <summary>The files that are new, or were written again, since <paramref name="before"/>.</summary>
    private static List<string> NewFiles(Dictionary<string, DateTime> before, Dictionary<string, DateTime> after) =>
        after.Where(file => !before.TryGetValue(file.Key, out var written) || written != file.Value)
            .Select(file => file.Key)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static void Publish(StepContext context, string project, string title, string resultsPath, List<string> files)
    {
        var logger = context.Workflow.Logger;
        if (files.Count == 0)
        {
            logger.LogWarning("No test results from '{Project}' in {Directory}, so none were published.", project, resultsPath);
            return;
        }

        var results = TrxResults.Empty;
        foreach (var file in files)
        {
            try
            {
                results = results.Add(TrxResults.Read(file));
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Couldn't read the test results '{File}': {Message}", file, ex.Message);
            }
        }

        logger.LogInformation("Tests in '{Project}': {Results}.", project, results.Describe());

        var published = new List<string>();
        if (context.Workflow.PublishCiTestResults(files, title))
        {
            published.Add("the Tests tab");
        }

        if (context.Workflow.AppendCiSummary(results.ToMarkdown(title)))
        {
            published.Add("the job summary");
        }

        if (published.Count > 0)
        {
            logger.LogInformation("Published {Count} result file(s) to {Where}.", files.Count, string.Join(" and ", published));
        }
        else
        {
            logger.LogDebug("Not published: no CI system to publish to ({Files}).", string.Join(", ", files));
        }
    }
}
