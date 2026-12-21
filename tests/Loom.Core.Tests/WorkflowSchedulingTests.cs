namespace Loom.Core.Tests;

public class WorkflowSchedulingTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task RunAsync_SynchronousParallelStepsRunConcurrently()
    {
        using var barrier = new Barrier(2);
        var task = new RecordingTask("rendezvous", _ => Rendezvous(barrier));
        var workflow = new Workflow("test").Target("all", t => t.Parallel().Step("a", task).Step("b", task));

        Assert.Equal(0, await workflow.RunAsync([]));
    }

    [Fact]
    public async Task RunAsync_SynchronousIndependentTargetsRunConcurrently()
    {
        using var barrier = new Barrier(2);
        var task = new RecordingTask("rendezvous", _ => Rendezvous(barrier));
        var workflow = new Workflow("test")
            .Target("a", t => t.Step("a", task))
            .Target("b", t => t.Step("b", task))
            .Target("all", t => t.DependsOn("a", "b"));

        Assert.Equal(0, await workflow.RunAsync(["--target", "all"]));
    }

    [Fact]
    public async Task RunAsync_ATargetDoesNotWaitForTargetsItDoesNotDependOn()
    {
        // "slow" only finishes once "afterFast" has run, so a barrier between waves would time out.
        var afterFastRan = new TaskCompletionSource();
        var workflow = new Workflow("test")
            .Target("slow", t => t.Step("slow", (_, ct) => afterFastRan.Task.WaitAsync(Wait, ct)))
            .Target("fast", t => t.Step("fast", new RecordingTask("fast")))
            .Target("afterFast", t => t.DependsOn("fast").Step("afterFast", new RecordingTask("x", _ => afterFastRan.SetResult())))
            .Target("all", t => t.DependsOn("slow", "afterFast"));

        Assert.Equal(0, await workflow.RunAsync(["--target", "all"]));
    }

    private static void Rendezvous(Barrier barrier)
    {
        if (!barrier.SignalAndWait(Wait))
        {
            throw new LoomTaskException("The other step never started.");
        }
    }
}
