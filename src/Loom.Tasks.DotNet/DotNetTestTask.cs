using System.Globalization;
using System.Xml;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.DotNet;

/// <summary>
/// Runs <c>dotnet test</c> against one or more projects or solutions, one after another, reporting
/// every failure together. With <see cref="PublishResults"/>, each project's results are counted in
/// the log and published to the CI system, failed or not: the Tests tab in Azure Pipelines, and a
/// table on the run summary in Azure Pipelines and GitHub Actions. With <see cref="PublishCoverage"/>, the code coverage is collected,
/// merged into one Cobertura report and published the same way.
/// </summary>
[TaskDescription("Runs dotnet test on one or more projects or solutions, one after another, and reports every failure together; with publishResults, publishes the results to the CI system (the Tests tab in Azure Pipelines, and a table on the run summary in both Azure Pipelines and GitHub Actions); with publishCoverage, merges the code coverage into one Cobertura report and publishes that too.")]
public sealed class DotNetTestTask : ITask, IRunsPrograms
{
    private const string DefaultResultsDirectory = "TestResults";

    public string Name => "dotnet-test";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["dotnet"];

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
    /// the Tests tab in Azure Pipelines, and a table on the run summary in Azure Pipelines and
    /// GitHub Actions. Adds a <c>trx</c> logger
    /// unless one is given, and writes results to <see cref="ResultsDirectory"/>, by default a folder
    /// per project, <c>TestResults/&lt;project name&gt;</c>, so steps running at once keep theirs
    /// apart. Defaults to false.
    /// </summary>
    [TaskInput(Description = "Count each project's results in the log and publish them to the CI system, failed or not: the Tests tab in Azure Pipelines, and a table on the run summary in Azure Pipelines and GitHub Actions. Adds a trx logger unless one is given; results go to resultsDirectory, by default a folder per project under TestResults, so steps running at once keep theirs apart. Defaults to false.")]
    public bool? PublishResults { get; init; }

    /// <summary>
    /// Collect code coverage, merge every project's into one Cobertura report,
    /// <see cref="CoverageReport"/>, and publish it to the CI system, failed or not: the Code
    /// Coverage tab in Azure Pipelines, and a table on the run summary in Azure Pipelines and
    /// GitHub Actions. Adds Coverlet's
    /// <c>XPlat Code Coverage</c> collector, which needs the <c>coverlet.collector</c> package in
    /// the test project, unless a coverage collector is given in <see cref="Collect"/>, such as
    /// Microsoft's <c>Code Coverage;Format=cobertura</c>. Defaults to false.
    /// </summary>
    [TaskInput(Description = "Collect code coverage, merge every project's into one Cobertura report, coverageReport, and publish it to the CI system, failed or not: the Code Coverage tab in Azure Pipelines, and a table on the run summary in Azure Pipelines and GitHub Actions. Adds Coverlet's XPlat Code Coverage collector, which needs the coverlet.collector package, unless collect names a coverage collector, such as Code Coverage;Format=cobertura. Defaults to false.")]
    public bool? PublishCoverage { get; init; }

    /// <summary>
    /// Where to write the merged Cobertura report, relative to the working directory. Defaults to
    /// <c>coverage.cobertura.xml</c> in <see cref="ResultsDirectory"/>, or for one project in its
    /// own results folder, so steps running at once keep theirs apart.
    /// </summary>
    [TaskInput(Description = "Where to write the merged Cobertura coverage report, relative to the working directory. Defaults to coverage.cobertura.xml in resultsDirectory, or for one project in its own results folder.")]
    public InputString CoverageReport { get; init; }

    /// <summary>
    /// The lowest line coverage the step accepts, as a percentage, e.g. <c>80</c>. Below it, or with
    /// no coverage collected, the step fails, after publishing. Implies <see cref="PublishCoverage"/>.
    /// </summary>
    [TaskInput(Description = "The lowest line coverage the step accepts, as a percentage, e.g. 80. Below it, or with no coverage collected, the step fails, after publishing. Implies publishCoverage.")]
    public InputString MinimumCoverage { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        var options = Options(context);
        var runOptions = new ProcessRunOptions { EnvironmentVariables = DotNetCli.WithDefaults(options.GetEnvironment("environmentVariables", EnvironmentVariables)) };
        var publish = options.GetBool("publishResults", PublishResults);
        var minimumCoverage = MinimumLineCoverage(context, options);
        var coverage = options.GetBool("publishCoverage", PublishCoverage) || minimumCoverage is not null;
        var reportPath = coverage ? CoverageReportPath(context, options) : null;
        var coverageFiles = new List<string>();

        var commands = BuildCommands(context);
        foreach (var (project, arguments) in commands)
        {
            var resultsPath = ResultsPath(context, arguments);
            var before = publish ? TrxFiles(resultsPath) : null;
            var coverageBefore = coverage ? CoverageFiles(resultsPath, reportPath!) : null;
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

            if (coverageBefore is not null)
            {
                var files = NewFiles(coverageBefore, CoverageFiles(resultsPath, reportPath!));
                if (files.Count == 0)
                {
                    context.Workflow.Logger.LogWarning(
                        "No Cobertura coverage from '{Project}' in {Directory}. Coverlet's collector needs the coverlet.collector package in the test project; Microsoft's needs Format=cobertura, as in collect: 'Code Coverage;Format=cobertura'.",
                        project,
                        resultsPath);
                }

                coverageFiles.AddRange(files);
            }
        }

        var coverageProblem = coverage ? PublishCoverageReport(context, coverageFiles, reportPath!, minimumCoverage) : null;

        if (failures.Count > 0)
        {
            throw new LoomTaskException(
                $"Step '{context.DisplayName}': 'dotnet test' failed for {failures.Count} project(s): {string.Join("; ", failures)}");
        }

        if (coverageProblem is not null)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': {coverageProblem}");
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

        var coverage = options.GetBool("publishCoverage", PublishCoverage) || options.GetOptional("minimumCoverage", MinimumCoverage) is not null;
        if (coverage && !collectors.Any(IsCoverageCollector))
        {
            collectors = [.. collectors, "XPlat Code Coverage"];
        }

        return projects.Select(project =>
        {
            // Publishing finds a project's results as the files that are new in its folder, so by
            // default each project gets a folder of its own: steps running at once then don't mix them.
            var projectResults = resultsDirectory
                ?? (publish || coverage ? ProjectResultsDirectory(project) : null);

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
        new(context, "project", "configuration", "noBuild", "filter", "noRestore", "framework", "logger", "resultsDirectory", "collect", "environmentVariables", "publishResults", "publishCoverage", "coverageReport", "minimumCoverage");

    private static string ProjectResultsDirectory(string project) =>
        Path.Combine(DefaultResultsDirectory, Path.GetFileNameWithoutExtension(project));

    /// <summary>
    /// The full path of the merged coverage report: <see cref="CoverageReport"/>, else
    /// <c>coverage.cobertura.xml</c> in the results directory, which for one project is its own.
    /// </summary>
    private string CoverageReportPath(StepContext context, TaskOptions options)
    {
        var report = options.GetOptional("coverageReport", CoverageReport);
        if (report is null)
        {
            var projects = options.GetRequiredList("project", Projects);
            var directory = options.GetOptional("resultsDirectory", ResultsDirectory)
                ?? (projects.Count == 1 ? ProjectResultsDirectory(projects[0]) : DefaultResultsDirectory);
            report = Path.Combine(directory, "coverage.cobertura.xml");
        }

        return Path.GetFullPath(Path.Combine(context.Workflow.WorkingDirectory, report));
    }

    private double? MinimumLineCoverage(StepContext context, TaskOptions options)
    {
        var text = options.GetOptional("minimumCoverage", MinimumCoverage);
        if (text is null)
        {
            return null;
        }

        if (!double.TryParse(text.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var minimum) || minimum is < 0 or > 100)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': minimumCoverage '{text}' isn't a percentage from 0 to 100.");
        }

        return minimum;
    }

    /// <summary><c>XPlat Code Coverage</c> (Coverlet) or <c>Code Coverage</c> (Microsoft), with or without settings after a ';', ignoring case.</summary>
    private static bool IsCoverageCollector(string collector)
    {
        var name = collector.Split(';', 2)[0].Trim();
        return name.Equals("XPlat Code Coverage", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Code Coverage", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The Cobertura files anywhere under <paramref name="directory"/>, as collectors write each run's into a new folder, but not the merged report.</summary>
    private static Dictionary<string, DateTime> CoverageFiles(string directory, string reportPath) =>
        Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFiles("*.cobertura.xml", SearchOption.AllDirectories)
                .Where(file => !string.Equals(file.FullName, reportPath, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(file => file.FullName, file => file.LastWriteTimeUtc)
            : [];

    /// <summary>
    /// Merges <paramref name="files"/> into the report at <paramref name="reportPath"/>, logs and
    /// publishes it, and checks it against <paramref name="minimumCoverage"/>. Returns why the step
    /// should fail, if it should.
    /// </summary>
    private static string? PublishCoverageReport(StepContext context, List<string> files, string reportPath, double? minimumCoverage)
    {
        var logger = context.Workflow.Logger;
        var report = new CoberturaReport();
        foreach (var file in files)
        {
            try
            {
                report.Merge(file);
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Couldn't read the coverage '{File}': {Message}", file, ex.Message);
            }
        }

        if (report.IsEmpty)
        {
            logger.LogWarning("No coverage to publish.");
            return minimumCoverage is null ? null : $"no coverage was collected, so it can't be checked against minimumCoverage {minimumCoverage}%.";
        }

        report.Write(reportPath);
        var counts = report.Counts;
        logger.LogInformation("Coverage: {Coverage}. Merged from {Count} file(s) into {Report}.", counts.Describe(), files.Count, reportPath);

        var published = new List<string>();
        if (context.Workflow.PublishCiCoverage(reportPath))
        {
            published.Add("the Code Coverage tab");
        }

        if (context.Workflow.AppendCiSummary(report.ToMarkdown(context.DisplayName)))
        {
            published.Add("the run summary");
        }

        if (published.Count > 0)
        {
            logger.LogInformation("Published coverage to {Where}.", string.Join(" and ", published));
        }

        return minimumCoverage is { } minimum && counts.LinePercent < minimum
            ? $"line coverage {CoverageCounts.Percent(counts.LinesCovered, counts.LinesValid)} is below the minimum of {minimum.ToString(CultureInfo.InvariantCulture)}%."
            : null;
    }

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
            published.Add("the run summary");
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
