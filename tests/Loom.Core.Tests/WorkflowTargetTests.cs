namespace Loom.Core.Tests;

public class WorkflowTargetTests
{
    [Fact]
    public async Task RunAsync_TargetOptionRunsOnlyThatTargetsSteps()
    {
        var transform = new RecordingTask("transform");
        var build = new RecordingTask("build");
        var workflow = new Workflow("test")
            .Target("transform", t => t.Step("transform", transform))
            .Target("build", t => t.Step("build", build));

        var exitCode = await workflow.RunAsync(["--target", "transform"]);

        Assert.Equal(0, exitCode);
        Assert.Single(transform.Invocations);
        Assert.Empty(build.Invocations);
    }

    [Fact]
    public async Task RunAsync_DependenciesRunBeforeDependents()
    {
        var order = new List<string>();
        var workflow = new Workflow("test")
            .Target("build", t => t.Step("build", _ => order.Add("build")))
            .Target("test", t => t.DependsOn("build").Step("test", _ => order.Add("test")));

        await workflow.RunAsync(["--target", "test"]);

        Assert.Equal(["build", "test"], order);
    }

    [Fact]
    public async Task RunAsync_SharedDependencyRunsOnlyOnce()
    {
        var order = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var workflow = new Workflow("test")
            .Target("transform", t => t.Step("transform", _ => order.Enqueue("transform")))
            .Target("build", t => t.Step("build", _ => order.Enqueue("build")))
            .Target("test", t => t.DependsOn("build").Step("test", _ => order.Enqueue("test")))
            .Target("package", t => t.DependsOn("transform", "build").Step("package", _ => order.Enqueue("package")))
            .Target("all", t => t.DependsOn("transform", "test", "package"));

        var exitCode = await workflow.RunAsync(["--target", "all"]);

        Assert.Equal(0, exitCode);
        // "transform" and "build" are independent, so their relative order isn't defined.
        var ran = order.ToList();
        Assert.Equal(["build", "package", "test", "transform"], ran.Order());
        Assert.True(ran.IndexOf("build") < ran.IndexOf("test"));
        Assert.True(ran.IndexOf("build") < ran.IndexOf("package"));
        Assert.True(ran.IndexOf("transform") < ran.IndexOf("package"));
    }

    [Fact]
    public async Task RunAsync_DefaultTargetRunsWhenNoTargetOptionGiven()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .Target("transform", t => t.Step("transform", _ => { }))
            .Target("all", t => t.DependsOn("transform").Step("mark", _ => ran = true))
            .DefaultTarget("all");

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.True(ran);
    }

    [Fact]
    public async Task RunAsync_SingleTargetIsUsedAsDefaultWithoutExplicitDefaultTarget()
    {
        var ran = false;
        var workflow = new Workflow("test").Target("only", t => t.Step("mark", _ => ran = true));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.True(ran);
    }

    [Fact]
    public async Task RunAsync_ReturnsOneWhenMultipleTargetsExistAndNoneIsSelected()
    {
        var workflow = new Workflow("test")
            .Target("build", t => t.Step("build", _ => { }))
            .Target("test", t => t.Step("test", _ => { }));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task RunAsync_ReturnsOneForUnknownTarget()
    {
        var workflow = new Workflow("test").Target("build", t => t.Step("build", _ => { }));

        var exitCode = await workflow.RunAsync(["--target", "does-not-exist"]);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task RunAsync_ReturnsOneForADependencyCycle()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.DependsOn("b").Step("a", _ => { }))
            .Target("b", t => t.DependsOn("a").Step("b", _ => { }));

        var exitCode = await workflow.RunAsync(["--target", "a"]);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public void Target_ThrowsWhenTheSameNameIsDefinedTwice()
    {
        var workflow = new Workflow("test").Target("build", t => t.Step("build", _ => { }));

        Assert.Throws<LoomException>(() => workflow.Target("build", t => t.Step("build-again", _ => { })));
    }

    [Fact]
    public async Task RunAsync_StepOptionFiltersWithinResolvedTargets()
    {
        var order = new List<string>();
        var workflow = new Workflow("test")
            .Target("build", t => t.Step("compile", _ => order.Add("compile")))
            .Target("test", t => t.DependsOn("build").Step("run-tests", _ => order.Add("run-tests")));

        await workflow.RunAsync(["--target", "test", "--step", "run-tests"]);

        Assert.Equal(["run-tests"], order);
    }
}
