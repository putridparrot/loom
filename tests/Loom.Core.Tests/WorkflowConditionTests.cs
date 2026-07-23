namespace Loom.Core.Tests;

public class WorkflowConditionTests
{
    [Fact]
    public async Task RunAsync_SkipsATargetWhenItsConditionIsFalse()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .Target("docker", t => t.When(ctx => ctx.Variables["build_reason"] != "PullRequest").Step("push", _ => ran = true))
            .WithVariable("build_reason", "PullRequest")
            .DefaultTarget("docker");

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.False(ran);
    }

    [Fact]
    public async Task RunAsync_RunsATargetWhenItsConditionIsTrue()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .Target("docker", t => t.When(ctx => ctx.Variables["build_reason"] != "PullRequest").Step("push", _ => ran = true))
            .WithVariable("build_reason", "Manual")
            .DefaultTarget("docker");

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.True(ran);
    }

    [Fact]
    public async Task RunAsync_ConditionSeesCommandLineOverrides()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .WithVariable("build_reason", "Manual")
            .Target("docker", t => t.When(ctx => ctx.Variables["build_reason"] != "PullRequest").Step("push", _ => ran = true))
            .DefaultTarget("docker");

        var exitCode = await workflow.RunAsync(["--set", "build_reason=PullRequest"]);

        Assert.Equal(0, exitCode);
        Assert.False(ran);
    }

    [Fact]
    public async Task RunAsync_SkippedTargetDoesNotCascadeAsAFailureToDependents()
    {
        var dependentRan = false;
        var workflow = new Workflow("test")
            .Target("docker", t => t.When(_ => false).Step("push", _ => { }))
            .Target("notify", t => t.DependsOn("docker").Step("notify", _ => dependentRan = true))
            .Target("all", t => t.DependsOn("docker", "notify"))
            .DefaultTarget("all");

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.True(dependentRan);
    }

    [Fact]
    public async Task RunAsync_DryRunReportsASkippedTargetWithoutEvaluatingItsSteps()
    {
        var workflow = new Workflow("test")
            .Target("docker", t => t.When(ctx => ctx.Variables["build_reason"] != "PullRequest").Step("Push image", new RecordingTask("push")))
            .WithVariable("build_reason", "PullRequest")
            .DefaultTarget("docker");

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--dry-run"]));

        Assert.Contains("[docker] (skipped: condition not met)", output);
        Assert.DoesNotContain("Push image", output);
    }

    [Fact]
    public async Task When_OnWorkflowAppliesToTheImplicitDefaultTarget()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .When(ctx => ctx.Variables["run_it"] == "true")
            .Step("maybe", _ => ran = true);

        var exitCode = await workflow.RunAsync(["--set", "run_it=false"]);

        Assert.Equal(0, exitCode);
        Assert.False(ran);
    }
}
