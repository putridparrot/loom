namespace Loom.Core.Tests;

public class WorkflowDryRunTests
{
    [Fact]
    public async Task RunAsync_DryRunDoesNotExecuteAnySteps()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .Target("build", t => t.Step("Build", _ => ran = true))
            .Target("test", t => t.DependsOn("build").Step("Test", _ => ran = true));

        var output = await ConsoleCapture.CaptureAsync(async () =>
        {
            var exitCode = await workflow.RunAsync(["--target", "test", "--dry-run"]);
            Assert.Equal(0, exitCode);
        });

        Assert.False(ran);
        Assert.Contains("Dry run", output);
        Assert.Contains("Build", output);
        Assert.Contains("Test", output);
    }

    [Fact]
    public async Task RunAsync_DryRunShowsRetryCount()
    {
        var workflow = new Workflow("test").Step("Flaky step", new RecordingTask("flaky"), retries: 3);

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--dry-run"]));

        Assert.Contains("up to 3 retries", output);
    }

    [Fact]
    public async Task RunAsync_DryRunHonorsStepFilter()
    {
        var workflow = new Workflow("test")
            .Target("all", t => t
                .Step("Build", new RecordingTask("build"))
                .Step("Test", new RecordingTask("test")));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--dry-run", "--step", "Test"]));

        Assert.DoesNotContain("Build", output);
        Assert.Contains("Test", output);
    }

    [Fact]
    public async Task RunAsync_DryRunDoesNotFailWhenADisplayNameReferencesARuntimeOnlyVariable()
    {
        // "captured" is only ever set by the first step's own execution - dry-run never runs
        // anything, so it genuinely can't resolve $(captured) and must degrade gracefully
        // instead of throwing.
        var workflow = new Workflow("test")
            .Step("capture", ctx => ctx.Workflow.Variables["captured"] = "whatever")
            .Step("use $(captured)", new RecordingTask("use"));

        var output = await ConsoleCapture.CaptureAsync(async () =>
        {
            var exitCode = await workflow.RunAsync(["--dry-run"]);
            Assert.Equal(0, exitCode);
        });

        Assert.Contains("use $(captured)", output);
    }

    [Fact]
    public async Task RunAsync_DryRunMarksConcurrentWavesAndParallelSteps()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.Step("Step A", new RecordingTask("a")))
            .Target("b", t => t.Parallel().Step("Step B1", new RecordingTask("b1")).Step("Step B2", new RecordingTask("b2")))
            .Target("all", t => t.DependsOn("a", "b"))
            .DefaultTarget("all");

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--dry-run"]));

        Assert.Contains("concurrently", output);
        Assert.Contains("steps run in parallel", output);
    }
}
