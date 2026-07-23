namespace Loom.Core.Tests;

public class WorkflowParallelismTests
{
    private static readonly TimeSpan RendezvousTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task RunAsync_RunsIndependentTargetsConcurrently()
    {
        var aStarted = new TaskCompletionSource();
        var bStarted = new TaskCompletionSource();

        // If "a" and "b" ran sequentially, whichever runs first would block waiting for the
        // other's start signal - which never comes, since the other hasn't been started yet -
        // and time out. Only genuine concurrent execution lets both proceed.
        var workflow = new Workflow("test")
            .Target("a", t => t.Step("a", async (_, ct) =>
            {
                aStarted.SetResult();
                await bStarted.Task.WaitAsync(RendezvousTimeout, ct);
            }))
            .Target("b", t => t.Step("b", async (_, ct) =>
            {
                bStarted.SetResult();
                await aStarted.Task.WaitAsync(RendezvousTimeout, ct);
            }))
            .Target("all", t => t.DependsOn("a", "b"));

        var exitCode = await workflow.RunAsync(["--target", "all"]);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task RunAsync_RunsDependentTargetsSequentially()
    {
        var aCompleted = false;
        var bSawACompleted = false;

        var workflow = new Workflow("test")
            .Target("a", t => t.Step("a", _ => aCompleted = true))
            .Target("b", t => t.DependsOn("a").Step("b", _ => bSawACompleted = aCompleted));

        var exitCode = await workflow.RunAsync(["--target", "b"]);

        Assert.Equal(0, exitCode);
        Assert.True(bSawACompleted, "'b' should only start after 'a' (its dependency) has fully completed.");
    }

    [Fact]
    public async Task RunAsync_ParallelStepsWithinATargetRunConcurrently()
    {
        var aStarted = new TaskCompletionSource();
        var bStarted = new TaskCompletionSource();

        var workflow = new Workflow("test")
            .Target("all", t => t
                .Parallel()
                .Step("a", async (_, ct) =>
                {
                    aStarted.SetResult();
                    await bStarted.Task.WaitAsync(RendezvousTimeout, ct);
                })
                .Step("b", async (_, ct) =>
                {
                    bStarted.SetResult();
                    await aStarted.Task.WaitAsync(RendezvousTimeout, ct);
                }));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task RunAsync_StepsWithinATargetRunSequentiallyByDefault()
    {
        var aCompleted = false;
        var bSawACompleted = false;

        var workflow = new Workflow("test")
            .Target("all", t => t
                .Step("a", _ => aCompleted = true)
                .Step("b", _ => bSawACompleted = aCompleted));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.True(bSawACompleted, "'b' should only start after 'a' (the earlier step in the same target) has completed.");
    }
}
