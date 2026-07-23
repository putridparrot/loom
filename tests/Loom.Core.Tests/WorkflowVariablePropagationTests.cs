namespace Loom.Core.Tests;

public class WorkflowVariablePropagationTests
{
    [Fact]
    public async Task RunAsync_AStepCanSetAVariableForALaterStepToConsume()
    {
        var task = new RecordingTask("use-version");
        var workflow = new Workflow("test")
            .Step("compute version", ctx => ctx.Workflow.Variables["version"] = "1.2.3")
            .Step("use version", task, s => s.Input("tag", "myapp:$(version)"));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.Equal("myapp:1.2.3", task.Invocations.Single().Inputs["tag"]);
    }

    [Fact]
    public async Task RunAsync_AStepCanSetAVariableForALaterDependentTargetToConsume()
    {
        var task = new RecordingTask("use-version");
        var workflow = new Workflow("test")
            .Target("compute", t => t.Step("compute version", ctx => ctx.Workflow.Variables["version"] = "4.5.6"))
            .Target("use", t => t.DependsOn("compute").Step("use version", task, s => s.Input("tag", "myapp:$(version)")))
            .DefaultTarget("use");

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.Equal("myapp:4.5.6", task.Invocations.Single().Inputs["tag"]);
    }

    [Fact]
    public async Task RunAsync_ASetVariableOverridesTheDefaultForLaterExpansion()
    {
        var task = new RecordingTask("use-version");
        var workflow = new Workflow("test")
            .WithVariable("version", "0.0.0-dev")
            .Step("compute version", ctx => ctx.Workflow.Variables["version"] = "9.9.9")
            .Step("use version", task, s => s.Input("tag", "myapp:$(version)"));

        await workflow.RunAsync([]);

        Assert.Equal("myapp:9.9.9", task.Invocations.Single().Inputs["tag"]);
    }
}
