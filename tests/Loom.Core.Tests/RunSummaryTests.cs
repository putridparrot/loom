namespace Loom.Core.Tests;

/// <summary>The table of a run's targets that Loom adds to the CI run's summary page when the run finishes.</summary>
public sealed class RunSummaryTests : IDisposable
{
    private readonly string _summary = Path.GetTempFileName();

    public RunSummaryTests() => Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", _summary);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", null);
        File.Delete(_summary);
    }

    private static Task<string> CaptureAsync(Workflow workflow, params string[] args) =>
        ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--ci", "github", .. args]));

    /// <summary>The summary with each time, such as <c>0.0s</c> or <c>1m 02s</c>, replaced by <c>T</c>.</summary>
    private string Summary() =>
        System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(_summary), @"\d+\.\ds|\d+m \d\ds", "T");

    [Fact]
    public async Task ASuccessfulRun_GetsATableOfItsTargets()
    {
        var workflow = new Workflow("build")
            .Target("compile", t => t.Step("Compile", _ => { }))
            .Target("test", t => t.DependsOn("compile").Step("Test", _ => { }))
            .Finally(f => f.Step("Clean up", _ => { }));

        await CaptureAsync(workflow, "--target", "test");

        Assert.Equal(
            """
            ### ✅ build: test succeeded in T

            | Target | Result | Time |
            | --- | --- | ---: |
            | compile | ✅ succeeded | T |
            | test | ✅ succeeded | T |
            | (finally) | ✅ succeeded | T |


            """.ReplaceLineEndings("\n"),
            Summary());
    }

    [Fact]
    public async Task AFailedRun_NamesTheFailedSteps_AndWhatWasSkipped()
    {
        var workflow = new Workflow("build")
            .Target("compile", t => t
                .Step("Lint", _ => throw new LoomTaskException("3 warnings | 1 *error*"), continueOnError: true)
                .Step("Compile", _ => throw new LoomTaskException("CS1002: ; expected\nat line 4")))
            .Target("test", t => t.DependsOn("compile").Step("Test", _ => { }));

        await CaptureAsync(workflow, "--target", "test");

        Assert.Equal(
            """
            ### ❌ build: test failed after T

            | Target | Result | Time |
            | --- | --- | ---: |
            | compile | ❌ failed | T |
            | test | ➖ not run |  |

            Failed:

            - **[compile] Compile**: CS1002: ; expected at line 4

            Failed, but allowed to:

            - **[compile] Lint**: 3 warnings \| 1 \*error\*


            """.ReplaceLineEndings("\n"),
            Summary());
    }

    [Fact]
    public async Task WithContinueOnError_TheRestRuns_AndADependentIsSkipped()
    {
        var workflow = new Workflow("build")
            .Target("compile", t => t.Step("Compile", _ => throw new LoomTaskException("broken")))
            .Target("docs", t => t.Step("Docs", _ => { }))
            .Target("test", t => t.DependsOn("compile").Step("Test", _ => { }))
            .Target("all", t => t.DependsOn("test", "docs"));

        await CaptureAsync(workflow, "--target", "all", "--continue-on-error");

        var summary = Summary();
        Assert.Contains("| docs | ✅ succeeded | T |", summary);
        Assert.Contains("| test | ⏭️ skipped: a dependency failed |  |", summary);
        Assert.Contains("| all | ⏭️ skipped: a dependency failed |  |", summary);
    }

    [Fact]
    public async Task TheRunsTable_ComesAfterWhatItsStepsAdded()
    {
        var workflow = new Workflow("build").Step("Test", context => context.Workflow.AppendCiSummary("### Tests"));

        await CaptureAsync(workflow);

        Assert.StartsWith("### Tests\n\n### ✅ build: default succeeded", Summary(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecretValues_AreRedacted()
    {
        var workflow = new Workflow("build")
            .WithSecret("token", "s3cr3t-value")
            .Step("Deploy", _ => throw new LoomTaskException("login with s3cr3t-value refused"));

        await CaptureAsync(workflow);

        Assert.DoesNotContain("s3cr3t-value", File.ReadAllText(_summary));
        Assert.Contains("login with", File.ReadAllText(_summary));
    }

    [Fact]
    public async Task NoCiSummary_LeavesItOut()
    {
        var workflow = new Workflow("build").Step("Test", _ => { });

        await CaptureAsync(workflow, "--no-ci-summary");

        Assert.Equal("", File.ReadAllText(_summary));
    }

    [Fact]
    public async Task TheWorkflowCanTurnItOff()
    {
        var workflow = new Workflow("build").CiSummary(false).Step("Test", _ => { });

        await CaptureAsync(workflow);

        Assert.Equal("", File.ReadAllText(_summary));
    }

    [Fact]
    public void AJsonProjectCanTurnItOff()
    {
        var path = Path.ChangeExtension(Path.GetTempFileName(), ".loom.json");
        try
        {
            File.WriteAllText(path, """{ "ciSummary": false, "steps": [ { "task": "exec", "inputs": { "program": "dotnet" } } ] }""");
            Assert.False(LoomProjectLoader.Load(path).CiSummary);

            File.WriteAllText(path, """{ "steps": [ { "task": "exec", "inputs": { "program": "dotnet" } } ] }""");
            Assert.True(LoomProjectLoader.Load(path).CiSummary);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InAzurePipelines_TheTableIsInTheUploadedSummary()
    {
        var temp = Directory.CreateTempSubdirectory("loom-agent-temp-").FullName;
        Environment.SetEnvironmentVariable("AGENT_TEMPDIRECTORY", temp);
        try
        {
            var workflow = new Workflow("build").Step("Test", _ => { });

            var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--ci", "azure"]));

            var upload = Assert.Single(output.Split(["\r\n", "\n"], StringSplitOptions.None), line => line.StartsWith("##vso[task.uploadsummary]", StringComparison.Ordinal));
            Assert.StartsWith("### ✅ build: default succeeded", File.ReadAllText(upload["##vso[task.uploadsummary]".Length..]), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENT_TEMPDIRECTORY", null);
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task InAzurePipelines_OffAnAgent_NothingIsWrittenOrUploaded()
    {
        var workflow = new Workflow("build").Step("Test", context => Assert.False(context.Workflow.AppendCiSummary("### hi")));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--ci", "azure"]));

        Assert.DoesNotContain("uploadsummary", output);
    }
}
