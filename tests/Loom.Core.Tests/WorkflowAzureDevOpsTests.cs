namespace Loom.Core.Tests;

public class WorkflowAzureDevOpsTests
{
    [Fact]
    public async Task RunAsync_EmitsAdoLogIssueOnStepFailureWhenForced()
    {
        var workflow = new Workflow("test").Step("failing", (StepContext _) => throw new LoomTaskException("boom"));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--ado"]));

        Assert.Contains("##vso[task.logissue type=error]failing: boom", output);
    }

    [Fact]
    public async Task RunAsync_NoAdoFlagSuppressesLogIssueEvenOnFailure()
    {
        var workflow = new Workflow("test").Step("failing", (StepContext _) => throw new LoomTaskException("boom"));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--no-ado"]));

        Assert.DoesNotContain("##vso", output);
    }

    [Fact]
    public async Task RunAsync_EmitsAdoWarningWhenSkippingATargetWithAFailedDependency()
    {
        var workflow = new Workflow("test")
            .ContinueOnError()
            .Target("build", t => t.Step("build", (StepContext _) => throw new LoomTaskException("boom")))
            .Target("test", t => t.DependsOn("build").Step("test", _ => { }))
            .Target("all", t => t.DependsOn("build", "test"))
            .DefaultTarget("all");

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--ado"]));

        Assert.Contains("##vso[task.logissue type=warning]Skipping target 'test'", output);
    }

    [Fact]
    public async Task RunAsync_AutoDetectsAzureDevOpsViaEnvironmentVariable()
    {
        var original = Environment.GetEnvironmentVariable("TF_BUILD");
        try
        {
            Environment.SetEnvironmentVariable("TF_BUILD", "True");
            var workflow = new Workflow("test").Step("failing", (StepContext _) => throw new LoomTaskException("boom"));

            var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync([]));

            Assert.Contains("##vso[task.logissue type=error]", output);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TF_BUILD", original);
        }
    }
}
