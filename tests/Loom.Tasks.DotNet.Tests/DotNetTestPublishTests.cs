using Loom.Core;
using Loom.Testing;

namespace Loom.Tasks.DotNet.Tests;

/// <summary><c>dotnet-test</c>'s <c>publishResults</c>: count each project's results and publish them to the CI system.</summary>
[Collection(CiEnvironmentCollection.Name)]
public sealed class DotNetTestPublishTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-test-results-").FullName;

    public DotNetTestPublishTests() => Environment.SetEnvironmentVariable("AGENT_TEMPDIRECTORY", _root);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AGENT_TEMPDIRECTORY", null);
        Directory.Delete(_root, recursive: true);
    }

    private static string Trx(int passed, int failed, int skipped, params string[] failedTests) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun id="1" name="run" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
            {string.Join("\n    ", failedTests.Select(name => $"<UnitTestResult testName=\"{name}\" outcome=\"Failed\" />"))}
            <UnitTestResult testName="Passes" outcome="Passed" />
          </Results>
          <ResultSummary outcome="{(failed > 0 ? "Failed" : "Completed")}">
            <Counters total="{passed + failed + skipped}" executed="{passed + failed}" passed="{passed}" failed="{failed}" error="0" timeout="0" aborted="0" inconclusive="0" notExecuted="{skipped}" />
          </ResultSummary>
        </TestRun>
        """;

    /// <summary>A fake <c>dotnet test</c> that writes a <c>.trx</c> file for each project into the results directory, as the trx logger does.</summary>
    private FakeProcessRunner FakeDotnetTest(Dictionary<string, (string Trx, int ExitCode)> byProject)
    {
        var processes = new FakeProcessRunner();
        foreach (var (project, (trx, exitCode)) in byProject)
        {
            processes.Respond(
                request =>
                {
                    if (!request.Arguments.Contains(project))
                    {
                        return false;
                    }

                    var directory = Path.Combine(request.WorkingDirectory, request.Arguments[request.Arguments.ToList().IndexOf("--results-directory") + 1]);
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(project)}_{Guid.NewGuid():N}.trx"), trx);
                    return true;
                },
                exitCode: exitCode);
        }

        return processes;
    }

    [Fact]
    public void PublishResults_AddsATrxLoggerAndTheResultsDirectory()
    {
        var harness = new TaskHarness().InDirectory(_root);

        var (_, arguments) = Assert.Single(new DotNetTestTask { Projects = ["a.csproj"], PublishResults = true }.BuildCommands(harness.CreateContext()));

        Assert.Equal(["test", "a.csproj", "--configuration", "Release", "--logger", "trx", "--results-directory", Path.Combine("TestResults", "a")], arguments);
    }

    [Theory]
    [InlineData("trx")]
    [InlineData("TRX;LogFileName=mine.trx")]
    public void PublishResults_KeepsATrxLoggerAlreadyGiven(string logger)
    {
        var task = new DotNetTestTask { Projects = ["a.csproj"], PublishResults = true, Loggers = ["console;verbosity=normal", logger], ResultsDirectory = "out" };

        var (_, arguments) = Assert.Single(task.BuildCommands(new TaskHarness().InDirectory(_root).CreateContext()));

        Assert.Equal(["test", "a.csproj", "--configuration", "Release", "--logger", "console;verbosity=normal", "--logger", logger, "--results-directory", "out"], arguments);
    }

    [Fact]
    public void WithoutPublishResults_NothingIsAdded()
    {
        var (_, arguments) = Assert.Single(new DotNetTestTask { Projects = ["a.csproj"] }.BuildCommands(new TaskHarness().InDirectory(_root).CreateContext()));

        Assert.Equal(["test", "a.csproj", "--configuration", "Release"], arguments);
    }

    [Fact]
    public async Task EachProjectsResults_AreCountedInTheLog_EvenWhenTestsFail()
    {
        var processes = FakeDotnetTest(new()
        {
            ["a.csproj"] = (Trx(10, 0, 1), 0),
            ["b.csproj"] = (Trx(4, 2, 0, "B.Fails", "B.AlsoFails"), 1),
        });
        var workflow = new Workflow("test")
            .WithProcessRunner(processes)
            .Step("Unit tests", new DotNetTestTask { Projects = ["a.csproj", "b.csproj"], PublishResults = true });
        var logger = new RecordingLogger();

        Assert.Equal(1, await workflow.RunAsync(new RunArguments { WorkingDirectory = _root, Ci = CiSystem.None }, logger));

        Assert.Contains(logger.Messages, m => m.Contains("Tests in 'a.csproj': 10 passed, 0 failed, 1 skipped (11 in all)."));
        Assert.Contains(logger.Messages, m => m.Contains("Tests in 'b.csproj': 4 passed, 2 failed, 0 skipped (6 in all)."));
        Assert.Contains(logger.Messages, m => m.Contains("'b.csproj' exited with code 1"));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("Published"));
    }

    [Fact]
    public async Task InAzurePipelines_EachProjectIsPublishedToTheTestsTab()
    {
        var processes = FakeDotnetTest(new()
        {
            ["a.csproj"] = (Trx(3, 0, 0), 0),
            ["b.csproj"] = (Trx(2, 0, 0), 0),
        });
        var workflow = new Workflow("test")
            .WithProcessRunner(processes)
            .Step("Unit tests", new DotNetTestTask { Projects = ["a.csproj", "b.csproj"], PublishResults = true });
        var logger = new RecordingLogger();

        Assert.Equal(0, await workflow.RunAsync(new RunArguments { WorkingDirectory = _root, Ci = CiSystem.AzurePipelines }, logger));

        Assert.Equal(2, logger.Messages.Count(m => m.Contains("Published 1 result file(s) to the Tests tab and the run summary.")));
    }

    [Fact]
    public async Task InGitHubActions_TheJobSummaryGetsATablePerProject_WithTheFailedTests()
    {
        var summary = Path.Combine(_root, "summary.md");
        Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", summary);
        try
        {
            var processes = FakeDotnetTest(new() { ["App.Tests.csproj"] = (Trx(7, 1, 2, "App.Tests.Breaks"), 1) });
            var workflow = new Workflow("test")
                .WithProcessRunner(processes)
                .Step("Unit tests", new DotNetTestTask { Projects = ["App.Tests.csproj"], PublishResults = true });
            var logger = new RecordingLogger();

            Assert.Equal(1, await workflow.RunAsync(new RunArguments { WorkingDirectory = _root, Ci = CiSystem.GitHubActions, CiSummary = false }, logger));

            Assert.Equal(
                """
                ### ❌ Unit tests

                | Passed | Failed | Skipped | Total |
                | ---: | ---: | ---: | ---: |
                | 7 | 1 | 2 | 10 |

                Failed:

                - `App.Tests.Breaks`


                """.ReplaceLineEndings("\n"),
                File.ReadAllText(summary));
            Assert.Contains(logger.Messages, m => m.Contains("Published 1 result file(s) to the run summary."));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", null);
        }
    }

    [Fact]
    public async Task OnlyFilesWrittenByThisRun_ArePublished()
    {
        var results = Directory.CreateDirectory(Path.Combine(_root, "TestResults", "a")).FullName;
        File.WriteAllText(Path.Combine(results, "old.trx"), Trx(100, 0, 0));
        File.SetLastWriteTimeUtc(Path.Combine(results, "old.trx"), DateTime.UtcNow.AddDays(-1));
        var processes = FakeDotnetTest(new() { ["a.csproj"] = (Trx(1, 0, 0), 0) });
        var workflow = new Workflow("test")
            .WithProcessRunner(processes)
            .Step("Unit tests", new DotNetTestTask { Projects = ["a.csproj"], PublishResults = true });
        var logger = new RecordingLogger();

        Assert.Equal(0, await workflow.RunAsync(new RunArguments { WorkingDirectory = _root, Ci = CiSystem.None }, logger));

        Assert.Contains(logger.Messages, m => m.Contains("Tests in 'a.csproj': 1 passed, 0 failed, 0 skipped (1 in all)."));
    }

    [Fact]
    public async Task NoResultFiles_IsAWarning_NotAFailure()
    {
        var harness = new TaskHarness().InDirectory(_root);

        await harness.RunAsync(new DotNetTestTask { Projects = ["a.csproj"], PublishResults = true });

        Assert.Contains(harness.Logger.MessagesAt(Microsoft.Extensions.Logging.LogLevel.Warning), m => m.Contains("No test results from 'a.csproj'"));
    }

    [Fact]
    public async Task AnUnreadableResultFile_IsAWarning()
    {
        var processes = FakeDotnetTest(new() { ["a.csproj"] = ("<not xml", 0) });
        var workflow = new Workflow("test")
            .WithProcessRunner(processes)
            .Step("Unit tests", new DotNetTestTask { Projects = ["a.csproj"], PublishResults = true });
        var logger = new RecordingLogger();

        Assert.Equal(0, await workflow.RunAsync(new RunArguments { WorkingDirectory = _root, Ci = CiSystem.None }, logger));

        Assert.Contains(logger.Messages, m => m.Contains("Couldn't read the test results"));
    }

    [Fact]
    public void Summary_NamesAtMostTwentyFailures()
    {
        var results = new TrxResults(30, 5, 25, 0, [.. Enumerable.Range(1, 25).Select(i => $"T{i}")]);

        var markdown = results.ToMarkdown("Tests | all");

        Assert.Contains("### ❌ Tests \\| all", markdown);
        Assert.Contains("- `T20`", markdown);
        Assert.DoesNotContain("- `T21`", markdown);
        Assert.Contains("- ...and 5 more", markdown);
    }
}
