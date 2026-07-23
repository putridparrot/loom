namespace Loom.Core.Tests;

public class WorkflowTests
{
    [Fact]
    public async Task RunAsync_RunsInlineStepsInOrder()
    {
        var order = new List<string>();
        var workflow = new Workflow("test")
            .Step("first", _ => order.Add("first"))
            .Step("second", _ => order.Add("second"));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.Equal(["first", "second"], order);
    }

    [Fact]
    public async Task RunAsync_ExpandsDefaultVariableIntoTaskInput()
    {
        var task = new RecordingTask("greet");
        var workflow = new Workflow("test")
            .WithVariable("environment", "dev")
            .Step("greet", task, s => s.Input("target", "$(environment)"));

        await workflow.RunAsync([]);

        Assert.Equal("dev", task.Invocations.Single().Inputs["target"]);
    }

    [Fact]
    public async Task RunAsync_CommandLineSetOverridesDefaultVariable()
    {
        var task = new RecordingTask("greet");
        var workflow = new Workflow("test")
            .WithVariable("environment", "dev")
            .Step("greet", task, s => s.Input("target", "$(environment)"));

        await workflow.RunAsync(["--set", "environment=staging"]);

        Assert.Equal("staging", task.Invocations.Single().Inputs["target"]);
    }

    [Fact]
    public async Task RunAsync_StepOptionFiltersByDisplayName()
    {
        var build = new RecordingTask("build");
        var test = new RecordingTask("test");
        var workflow = new Workflow("test")
            .Step("Build step", build)
            .Step("Test step", test);

        await workflow.RunAsync(["--step", "Test step"]);

        Assert.Empty(build.Invocations);
        Assert.Single(test.Invocations);
    }

    [Fact]
    public async Task RunAsync_StepOptionFiltersByTaskName()
    {
        var build = new RecordingTask("dotnet-build");
        var test = new RecordingTask("dotnet-test");
        var workflow = new Workflow("test")
            .Step("Build step", build)
            .Step("Test step", test);

        await workflow.RunAsync(["--step", "dotnet-test"]);

        Assert.Empty(build.Invocations);
        Assert.Single(test.Invocations);
    }

    [Fact]
    public async Task RunAsync_ReturnsOneWhenNoStepMatchesFilter()
    {
        var workflow = new Workflow("test").Step("Build step", new RecordingTask("build"));

        var exitCode = await workflow.RunAsync(["--step", "does-not-exist"]);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task RunAsync_ReturnsOneWhenArgumentsAreInvalid()
    {
        var ran = false;
        var workflow = new Workflow("test").Step("step", _ => ran = true);

        var exitCode = await workflow.RunAsync(["--not-a-real-option"]);

        Assert.Equal(1, exitCode);
        Assert.False(ran);
    }

    [Fact]
    public async Task RunAsync_ReturnsOneWhenAStepThrowsALoomTaskException()
    {
        var workflow = new Workflow("test").Step("failing", (StepContext _) => throw new LoomTaskException("boom"));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task RunAsync_ReturnsTwoWhenAStepThrowsAnUnexpectedException()
    {
        var workflow = new Workflow("test").Step("failing", (StepContext _) => throw new InvalidOperationException("boom"));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(2, exitCode);
    }
}
