namespace Loom.Core.Tests;

public class WorkflowErrorHandlingTests
{
    [Fact]
    public async Task RunAsync_FailFastStopsRemainingStepsInTheSameTargetByDefault()
    {
        var ranSecondStep = false;
        var workflow = new Workflow("test")
            .Target("all", t => t
                .Step("first", (StepContext _) => throw new LoomTaskException("boom"))
                .Step("second", _ => ranSecondStep = true));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(1, exitCode);
        Assert.False(ranSecondStep);
    }

    [Fact]
    public async Task RunAsync_ContinueOnErrorStillRunsIndependentTargets()
    {
        var independentRan = false;
        var workflow = new Workflow("test")
            .ContinueOnError()
            .Target("build", t => t.Step("build", (StepContext _) => throw new LoomTaskException("build failed")))
            .Target("lint", t => t.Step("lint", _ => independentRan = true))
            .Target("all", t => t.DependsOn("build", "lint"))
            .DefaultTarget("all");

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(1, exitCode);
        Assert.True(independentRan);
    }

    [Fact]
    public async Task RunAsync_ContinueOnErrorSkipsTargetsThatDependOnAFailedOne()
    {
        var dependentRan = false;
        var workflow = new Workflow("test")
            .ContinueOnError()
            .Target("build", t => t.Step("build", (StepContext _) => throw new LoomTaskException("build failed")))
            .Target("test", t => t.DependsOn("build").Step("test", _ => dependentRan = true))
            .Target("all", t => t.DependsOn("build", "test"))
            .DefaultTarget("all");

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(1, exitCode);
        Assert.False(dependentRan);
    }

    [Fact]
    public async Task RunAsync_ContinueOnErrorCollatesEveryFailure()
    {
        var workflow = new Workflow("test")
            .ContinueOnError()
            .Target("a", t => t.Step("a-step", (StepContext _) => throw new LoomTaskException("a failed")))
            .Target("b", t => t.Step("b-step", (StepContext _) => throw new LoomTaskException("b failed")))
            .Target("all", t => t.DependsOn("a", "b"))
            .DefaultTarget("all");

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task RunAsync_ReturnsTwoWhenAnyCollatedFailureWasUnexpected()
    {
        var workflow = new Workflow("test")
            .ContinueOnError()
            .Target("a", t => t.Step("a-step", (StepContext _) => throw new LoomTaskException("expected")))
            .Target("b", t => t.Step("b-step", (StepContext _) => throw new InvalidOperationException("unexpected")))
            .Target("all", t => t.DependsOn("a", "b"))
            .DefaultTarget("all");

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(2, exitCode);
    }

    [Fact]
    public async Task RunAsync_ContinueOnErrorCliFlagOverridesFailFastFluentDefault()
    {
        var independentRan = false;
        var workflow = new Workflow("test")
            // No .ContinueOnError() - the fluent default is fail-fast.
            .Target("a", t => t.Step("a", (StepContext _) => throw new LoomTaskException("boom")))
            .Target("b", t => t.Step("b", _ => independentRan = true))
            .Target("all", t => t.DependsOn("a", "b"))
            .DefaultTarget("all");

        var exitCode = await workflow.RunAsync(["--continue-on-error"]);

        Assert.Equal(1, exitCode);
        Assert.True(independentRan);
    }

    [Fact]
    public async Task RunAsync_FailFastCliFlagOverridesContinueOnErrorFluentDefault()
    {
        var ranSecondStep = false;
        var workflow = new Workflow("test")
            .ContinueOnError()
            .Target("all", t => t
                .Step("first", (StepContext _) => throw new LoomTaskException("boom"))
                .Step("second", _ => ranSecondStep = true));

        var exitCode = await workflow.RunAsync(["--fail-fast"]);

        Assert.Equal(1, exitCode);
        Assert.False(ranSecondStep);
    }
}
