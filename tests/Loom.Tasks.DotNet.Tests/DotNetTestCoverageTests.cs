using System.Xml.Linq;
using Loom.Core;
using Loom.Testing;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.DotNet.Tests;

/// <summary><c>dotnet-test</c>'s <c>publishCoverage</c> and <c>minimumCoverage</c>, and the Cobertura merging behind them.</summary>
[Collection(CiEnvironmentCollection.Name)]
public sealed class DotNetTestCoverageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-test-coverage-").FullName;

    public DotNetTestCoverageTests() => Environment.SetEnvironmentVariable("AGENT_TEMPDIRECTORY", _root);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AGENT_TEMPDIRECTORY", null);
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>A Cobertura report with one class in <c>App.cs</c>: each line's hits, and a branch's conditions as <c>"covered/total"</c>.</summary>
    private static string Cobertura(string package, params (int Line, int Hits, string? Conditions)[] lines) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <coverage line-rate="0" branch-rate="0" version="1.9" timestamp="1">
          <sources><source>/src/</source></sources>
          <packages>
            <package name="{package}" line-rate="0" branch-rate="0" complexity="2">
              <classes>
                <class name="{package}.App" filename="{package}/App.cs" line-rate="0" branch-rate="0" complexity="2">
                  <methods>
                    <method name="Run" signature="()" line-rate="0" branch-rate="0" complexity="2">
                      <lines>{string.Concat(lines.Select(Line))}</lines>
                    </method>
                  </methods>
                  <lines>{string.Concat(lines.Select(Line))}</lines>
                </class>
              </classes>
            </package>
          </packages>
        </coverage>
        """;

    private static string Line((int Line, int Hits, string? Conditions) line) =>
        line.Conditions is null
            ? $"<line number=\"{line.Line}\" hits=\"{line.Hits}\" branch=\"False\" />"
            : $"<line number=\"{line.Line}\" hits=\"{line.Hits}\" branch=\"True\" condition-coverage=\"50% ({line.Conditions})\" />";

    /// <summary>A fake <c>dotnet test</c> that writes a Cobertura file for each project into a new folder of the results directory, as Coverlet does.</summary>
    private static FakeProcessRunner FakeDotnetTest(Dictionary<string, (string? Cobertura, int ExitCode)> byProject)
    {
        var processes = new FakeProcessRunner();
        foreach (var (project, (cobertura, exitCode)) in byProject)
        {
            processes.Respond(
                request =>
                {
                    if (!request.Arguments.Contains(project))
                    {
                        return false;
                    }

                    if (cobertura is not null)
                    {
                        var arguments = request.Arguments.ToList();
                        var directory = Path.Combine(request.WorkingDirectory, arguments[arguments.IndexOf("--results-directory") + 1], Guid.NewGuid().ToString());
                        Directory.CreateDirectory(directory);
                        File.WriteAllText(Path.Combine(directory, "coverage.cobertura.xml"), cobertura);
                    }

                    return true;
                },
                exitCode: exitCode);
        }

        return processes;
    }

    private async Task<(int ExitCode, RecordingLogger Logger)> RunAsync(DotNetTestTask task, FakeProcessRunner processes, CiSystem ci = CiSystem.None)
    {
        var workflow = new Workflow("test").WithProcessRunner(processes).Step("Unit tests", task);
        var logger = new RecordingLogger();
        var exitCode = await workflow.RunAsync(new RunArguments { WorkingDirectory = _root, Ci = ci, CiSummary = false }, logger);
        return (exitCode, logger);
    }

    [Fact]
    public void PublishCoverage_AddsCoverletsCollectorAndAFolderPerProject()
    {
        var task = new DotNetTestTask { Projects = ["a.csproj", "b.csproj"], PublishCoverage = true };

        var commands = task.BuildCommands(new TaskHarness().InDirectory(_root).CreateContext());

        Assert.Equal(["test", "a.csproj", "--configuration", "Release", "--results-directory", Path.Combine("TestResults", "a"), "--collect", "XPlat Code Coverage"], commands[0].Arguments);
        Assert.Equal(Path.Combine("TestResults", "b"), commands[1].Arguments[5]);
    }

    [Theory]
    [InlineData("XPlat Code Coverage")]
    [InlineData("xplat code coverage;Format=opencover,cobertura")]
    [InlineData("Code Coverage;Format=cobertura")]
    public void PublishCoverage_KeepsACoverageCollectorAlreadyGiven(string collector)
    {
        var task = new DotNetTestTask { Projects = ["a.csproj"], PublishCoverage = true, Collect = ["blame", collector] };

        var (_, arguments) = Assert.Single(task.BuildCommands(new TaskHarness().InDirectory(_root).CreateContext()));

        Assert.Equal(["blame", collector], arguments.Select((argument, i) => (argument, i)).Where(a => a.i > 0 && arguments[a.i - 1] == "--collect").Select(a => a.argument));
    }

    [Fact]
    public void MinimumCoverage_ImpliesPublishCoverage()
    {
        var (_, arguments) = Assert.Single(new DotNetTestTask { Projects = ["a.csproj"], MinimumCoverage = "80" }.BuildCommands(new TaskHarness().InDirectory(_root).CreateContext()));

        Assert.Contains("XPlat Code Coverage", arguments);
    }

    [Fact]
    public async Task EveryProjectsCoverage_IsMergedLineByLine_IntoOneReport()
    {
        var processes = FakeDotnetTest(new()
        {
            // Both run App.cs: line 1 by both, line 2 only by a, line 3 only by b, line 4 by neither.
            ["a.csproj"] = (Cobertura("App", (1, 2, null), (2, 1, null), (3, 0, null), (4, 0, null), (5, 1, "1/2")), 0),
            ["b.csproj"] = (Cobertura("App", (1, 3, null), (2, 0, null), (3, 1, null), (4, 0, null), (5, 1, "2/2")), 0),
        });

        var (exitCode, logger) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj", "b.csproj"], PublishCoverage = true }, processes);

        Assert.Equal(0, exitCode);
        Assert.Contains(logger.Messages, m => m.Contains("Coverage: 80.0% of lines (4 of 5), 100.0% of branches (2 of 2). Merged from 2 file(s)"));

        var report = XDocument.Load(Path.Combine(_root, "TestResults", "coverage.cobertura.xml")).Root!;
        Assert.Equal("4", (string?)report.Attribute("lines-covered"));
        Assert.Equal("5", (string?)report.Attribute("lines-valid"));
        Assert.Equal("0.8", (string?)report.Attribute("line-rate"));
        Assert.Equal("/src/", Assert.Single(report.Elements("sources").Elements("source")).Value);
        var lines = report.Descendants("class").Single().Element("lines")!.Elements("line").ToList();
        Assert.Equal(["5", "1", "1", "0", "2"], lines.Select(line => (string?)line.Attribute("hits")));
        Assert.Equal("100.0% (2/2)", (string?)lines[4].Attribute("condition-coverage"));
        Assert.Single(report.Descendants("method"));
    }

    [Fact]
    public async Task OneProject_WritesTheReportInItsOwnFolder_AndAReportWrittenBefore_IsNotMergedIn()
    {
        var processes = FakeDotnetTest(new() { ["a.csproj"] = (Cobertura("App", (1, 1, null)), 0) });
        var task = new DotNetTestTask { Projects = ["a.csproj"], PublishCoverage = true };

        await RunAsync(task, processes);
        var (_, logger) = await RunAsync(task, processes);

        Assert.True(File.Exists(Path.Combine(_root, "TestResults", "a", "coverage.cobertura.xml")));
        Assert.Contains(logger.Messages, m => m.Contains("Merged from 1 file(s)"));
    }

    [Fact]
    public async Task CoverageReport_ChoosesWhereTheReportGoes()
    {
        var processes = FakeDotnetTest(new() { ["a.csproj"] = (Cobertura("App", (1, 1, null)), 0) });

        await RunAsync(new DotNetTestTask { Projects = ["a.csproj"], PublishCoverage = true, CoverageReport = "out/merged.xml" }, processes);

        Assert.True(File.Exists(Path.Combine(_root, "out", "merged.xml")));
    }

    [Fact]
    public async Task InAzurePipelines_TheReportIsPublishedToTheCodeCoverageTab()
    {
        var processes = FakeDotnetTest(new() { ["a.csproj"] = (Cobertura("App", (1, 1, null)), 0) });

        var (_, logger) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj"], PublishCoverage = true }, processes, CiSystem.AzurePipelines);

        Assert.Contains(logger.Messages, m => m.Contains("Published coverage to the Code Coverage tab and the run summary."));
    }

    [Fact]
    public async Task InGitHubActions_TheJobSummaryGetsATablePerAssembly()
    {
        var summary = Path.Combine(_root, "summary.md");
        Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", summary);
        try
        {
            var processes = FakeDotnetTest(new()
            {
                ["a.csproj"] = (Cobertura("App", (1, 1, null), (2, 0, "0/2")), 0),
                ["b.csproj"] = (Cobertura("Lib", (1, 1, null), (2, 1, null), (3, 0, null)), 0),
            });

            var (_, logger) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj", "b.csproj"], PublishCoverage = true }, processes, CiSystem.GitHubActions);

            Assert.Equal(
                """
                ### Coverage: Unit tests

                | Assembly | Lines | Branches |
                | --- | ---: | ---: |
                | App | 50.0% (1 of 2) | 0.0% (0 of 2) |
                | Lib | 66.6% (2 of 3) | - |
                | **Total** | **60.0% (3 of 5)** | **0.0% (0 of 2)** |


                """.ReplaceLineEndings("\n"),
                File.ReadAllText(summary));
            Assert.Contains(logger.Messages, m => m.Contains("Published coverage to the run summary."));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", null);
        }
    }

    [Fact]
    public async Task CoverageBelowTheMinimum_FailsTheStep_AfterPublishing()
    {
        var processes = FakeDotnetTest(new() { ["a.csproj"] = (Cobertura("App", (1, 1, null), (2, 0, null), (3, 0, null)), 0) });

        var (exitCode, logger) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj"], MinimumCoverage = "50%" }, processes);

        Assert.Equal(1, exitCode);
        Assert.Contains(logger.Messages, m => m.Contains("Coverage: 33.3% of lines"));
        Assert.Contains(logger.Messages, m => m.Contains("line coverage 33.3% is below the minimum of 50%."));
    }

    [Fact]
    public async Task CoverageAtTheMinimum_Passes()
    {
        var processes = FakeDotnetTest(new() { ["a.csproj"] = (Cobertura("App", (1, 1, null), (2, 0, null)), 0) });

        var (exitCode, _) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj"], MinimumCoverage = "50" }, processes);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task FailingTests_AreTheFailure_AndTheCoverageIsStillPublished()
    {
        var processes = FakeDotnetTest(new() { ["a.csproj"] = (Cobertura("App", (1, 0, null)), 1) });

        var (exitCode, logger) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj"], MinimumCoverage = "50" }, processes);

        Assert.Equal(1, exitCode);
        Assert.Contains(logger.Messages, m => m.Contains("Coverage: 0.0% of lines"));
        Assert.Contains(logger.Messages, m => m.Contains("'a.csproj' exited with code 1"));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("below the minimum"));
    }

    [Fact]
    public async Task NoCoverage_IsAWarning_WithAHint()
    {
        var processes = FakeDotnetTest(new() { ["a.csproj"] = (null, 0) });

        var (exitCode, logger) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj"], PublishCoverage = true }, processes);

        Assert.Equal(0, exitCode);
        Assert.Contains(logger.MessagesAt(LogLevel.Warning), m => m.Contains("No Cobertura coverage from 'a.csproj'") && m.Contains("coverlet.collector"));
        Assert.Contains(logger.MessagesAt(LogLevel.Warning), m => m.Contains("No coverage to publish."));
    }

    [Fact]
    public async Task NoCoverage_WithAMinimum_FailsTheStep()
    {
        var processes = FakeDotnetTest(new() { ["a.csproj"] = (null, 0) });

        var (exitCode, logger) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj"], MinimumCoverage = "80" }, processes);

        Assert.Equal(1, exitCode);
        Assert.Contains(logger.Messages, m => m.Contains("no coverage was collected"));
    }

    [Fact]
    public async Task AnUnreadableCoverageFile_IsAWarning()
    {
        var processes = FakeDotnetTest(new()
        {
            ["a.csproj"] = ("<not xml", 0),
            ["b.csproj"] = (Cobertura("App", (1, 1, null)), 0),
        });

        var (exitCode, logger) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj", "b.csproj"], PublishCoverage = true }, processes);

        Assert.Equal(0, exitCode);
        Assert.Contains(logger.MessagesAt(LogLevel.Warning), m => m.Contains("Couldn't read the coverage"));
        Assert.Contains(logger.Messages, m => m.Contains("Coverage: 100.0% of lines (1 of 1)"));
    }

    [Theory]
    [InlineData("eighty")]
    [InlineData("101")]
    [InlineData("-1")]
    public async Task AMinimumThatIsntAPercentage_FailsBeforeTesting(string minimum)
    {
        var processes = new FakeProcessRunner();

        var (exitCode, logger) = await RunAsync(new DotNetTestTask { Projects = ["a.csproj"], MinimumCoverage = minimum }, processes);

        Assert.Equal(1, exitCode);
        Assert.Empty(processes.Requests);
        Assert.Contains(logger.Messages, m => m.Contains($"minimumCoverage '{minimum}' isn't a percentage from 0 to 100."));
    }

    [Fact]
    public void Percentages_AreRoundedDown_SoOnlyEveryLineIs100()
    {
        Assert.Equal("99.9%", CoverageCounts.Percent(1447, 1448));
        Assert.Equal("100.0%", CoverageCounts.Percent(5, 5));
        Assert.Equal("100.0%", CoverageCounts.Percent(0, 0));
    }

    [Fact]
    public void ALineTwoClassesList_IsCountedOnce()
    {
        var path = Path.Combine(_root, "two-classes.xml");
        File.WriteAllText(path, """
            <coverage>
              <packages>
                <package name="App">
                  <classes>
                    <class name="App.Outer" filename="App.cs"><lines><line number="1" hits="0" branch="False" /><line number="2" hits="1" branch="False" /></lines></class>
                    <class name="App.Outer/&lt;&gt;c" filename="App.cs"><lines><line number="1" hits="4" branch="False" /></lines></class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """);
        var report = new CoberturaReport();

        report.Merge(path);

        Assert.Equal(new CoverageCounts(2, 2, 0, 0), report.Counts);
    }

    [Fact]
    public void AFileThatIsntCobertura_IsRejected()
    {
        var path = Path.Combine(_root, "results.trx");
        File.WriteAllText(path, "<TestRun />");

        Assert.Throws<System.Xml.XmlException>(() => new CoberturaReport().Merge(path));
    }
}
