namespace Loom.Core.Tests;

public class WorkflowUnhandledErrorTests
{
    [Fact]
    public async Task RunAsync_ReturnsOneForAnUndefinedVariableInADisplayName() =>
        Assert.Equal(1, await new Workflow("test").Step("Deploy $(nope)", new RecordingTask("noop")).RunAsync([]));

    [Fact]
    public async Task RunAsync_ReturnsOneForAnUndefinedVariableInAnInput() =>
        Assert.Equal(1, await new Workflow("test")
            .Step("a", new RecordingTask("noop"), s => s.Input("x", "$(nope)")).RunAsync([]));

    [Fact]
    public async Task RunAsync_ReportsAThrowingConditionAsAFailureAndSkipsDependents()
    {
        var dependent = new RecordingTask("b");
        var workflow = new Workflow("test")
            .ContinueOnError()
            .Target("a", t => t.When(ctx => ctx.Variables["missing"] == "x").Step("a", new RecordingTask("a")))
            .Target("b", t => t.DependsOn("a").Step("b", dependent));

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(2, await workflow.RunAsync(["--target", "b"])));

        Assert.Empty(dependent.Invocations);
        Assert.Contains("[a] condition", output);
    }

    [Fact]
    public async Task RunAsync_DryRunToleratesAThrowingCondition()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.When(ctx => ctx.Variables["missing"] == "x").Step("a", new RecordingTask("a")));

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--dry-run"])));

        Assert.Contains("condition could not be evaluated", output);
    }

    [Fact]
    public async Task RunAsync_LogsTheStackTraceOfAnUnexpectedErrorWithSecretsRedacted()
    {
        var task = new RecordingTask("boom", _ => throw new InvalidOperationException("bad hunter2"));
        var workflow = new Workflow("test").WithSecret("password", "hunter2").Step("a", task);

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(2, await workflow.RunAsync(["--ado"])));

        Assert.Contains(nameof(InvalidOperationException), output);
        Assert.Contains("   at ", output);
        Assert.DoesNotContain("hunter2", output);
    }
}
