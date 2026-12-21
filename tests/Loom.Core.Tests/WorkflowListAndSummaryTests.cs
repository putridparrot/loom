namespace Loom.Core.Tests;

public class WorkflowListAndSummaryTests
{
    private static Workflow Sample() => new Workflow("Sample")
        .WithParameter("version", "The package version")
        .WithParameter("api_key", "NuGet API key", fromEnvironment: "NUGET_API_KEY", secret: true)
        .WithParameter("configuration", defaultValue: "Release")
        .Target("build", t => t.Description("Compile everything").Step("compile", _ => { }))
        .Target("test", t => t.Description("Run the tests").DependsOn("build").Step("test", _ => { }))
        .Target("all", t => t.DependsOn("test"))
        .DefaultTarget("all");

    [Fact]
    public async Task List_ShowsTargetsAndParameters_WithoutRunningOrNeedingParameters()
    {
        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await Sample().RunAsync(["--list"])));

        Assert.Contains("Targets:", output);
        Assert.Contains("build          Compile everything", output);
        Assert.Contains("test           Run the tests [depends on: build]", output);
        Assert.Contains("all (default)  [depends on: test]", output);
        Assert.Contains("Parameters (set with --set <name>=<value>):", output);
        Assert.Contains("version        The package version (required)", output);
        Assert.Contains("api_key        NuGet API key (required, secret, or environment variable NUGET_API_KEY)", output);
        Assert.Contains("configuration  (default: Release)", output);
        Assert.DoesNotContain("==>", output);
    }

    [Fact]
    public async Task List_MarksTheOnlyTargetAsTheDefault()
    {
        var workflow = new Workflow("test").Step("build", _ => { });

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--list"])));

        Assert.Contains("  default (default)", output);
    }

    [Fact]
    public async Task Help_ShowsTheOptionsAndTheList()
    {
        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await Sample().RunAsync(["--help"])));

        Assert.Contains("Sample - a Loom workflow", output);
        Assert.Contains("--dry-run", output);
        Assert.Contains("--list", output);
        Assert.Contains("all (default)", output);
    }

    [Fact]
    public async Task ShortHelp_Works()
    {
        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await Sample().RunAsync(["-h"])));

        Assert.Contains("Usage:", output);
    }

    [Fact]
    public async Task Summary_ShowsEachTargetsOutcome()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .WithVariable("reason", "PullRequest")
            .Target("build", t => t.Step("compile", _ => { }))
            .Target("lint", t => t.Step("lint", _ => throw new LoomTaskException("lint failed")))
            .Target("publish", t => t.DependsOn("lint").Step("publish", _ => { }))
            .Target("docs", t => t.When(ctx => ctx.Variables["reason"] != "PullRequest").Step("docs", _ => { }))
            .Target("all", t => t.DependsOn("build", "publish", "docs"))
            .DefaultTarget("all")
            .Finally(f => f.Step("cleanup", _ => { }));

        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse(["--continue-on-error"]), logger));

        var summaryIndex = logger.Messages.IndexOf("Summary:");
        Assert.True(summaryIndex >= 0);
        var summary = logger.Messages.Skip(summaryIndex + 1).Take(7).ToList();

        Assert.Contains(summary, m => m.StartsWith("  build ") && m.Contains("succeeded in "));
        Assert.Contains(summary, m => m.StartsWith("  lint ") && m.Contains("failed after "));
        Assert.Contains(summary, m => m.StartsWith("  publish ") && m.EndsWith("skipped: a dependency failed"));
        Assert.Contains(summary, m => m.StartsWith("  docs ") && m.EndsWith("skipped: condition not met"));
        Assert.Contains(summary, m => m.StartsWith("  all ") && m.EndsWith("skipped: a dependency failed"));
        Assert.Contains(summary, m => m.StartsWith("  (finally) ") && m.Contains("succeeded in "));
    }

    [Fact]
    public async Task Summary_ShowsTargetsNotRunAfterFailFast()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .Target("lint", t => t.Step("lint", _ => throw new LoomTaskException("lint failed")))
            .Target("publish", t => t.DependsOn("lint").Step("publish", _ => { }))
            .DefaultTarget("publish");

        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), logger));
        Assert.Contains(logger.Messages, m => m.StartsWith("  publish ") && m.EndsWith("not run"));
    }

    [Theory]
    [InlineData(1.25, "1.3s")]
    [InlineData(59.9, "59.9s")]
    [InlineData(125, "2m 05s")]
    public void FormatDuration_ShowsSecondsOrMinutes(double seconds, string expected) =>
        Assert.Equal(expected, Workflow.FormatDuration(TimeSpan.FromSeconds(seconds)));
}
