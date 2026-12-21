namespace Loom.Core.Tests;

public class WorkflowCancellationTests
{
    [Fact]
    public async Task RunAsync_ReturnsNonZeroWhenCancelledMidStep()
    {
        using var cts = new CancellationTokenSource();
        var laterRan = false;
        var workflow = new Workflow("test")
            .Step("slow", async (_, ct) =>
            {
                cts.Cancel();
                await Task.Delay(Timeout.Infinite, ct);
            })
            .Step("later", _ => laterRan = true);

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(130, await workflow.RunAsync([], cts.Token)));

        Assert.False(laterRan);
        Assert.DoesNotContain("completed successfully", output);
    }

    [Fact]
    public async Task RunAsync_RunsNothingWhenAlreadyCancelled()
    {
        var ran = false;
        var workflow = new Workflow("test").Target("all", t => t.Parallel().Step("a", _ => ran = true));

        Assert.Equal(130, await workflow.RunAsync([], new CancellationToken(canceled: true)));
        Assert.False(ran);
    }

    [Fact]
    public async Task RunAsync_DoesNotRetryAfterCancellation()
    {
        using var cts = new CancellationTokenSource();
        var attempts = 0;
        Action<StepContext> flaky = _ =>
        {
            attempts++;
            cts.Cancel();
            throw new LoomTaskException("child exited because of Ctrl+C");
        };
        var workflow = new Workflow("test").Step("flaky", flaky, retries: 3);

        Assert.Equal(130, await workflow.RunAsync([], cts.Token));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task RunAsync_ReturnsCancelledNotFailedWhenAStepFailsBecauseOfTheCancellation()
    {
        using var cts = new CancellationTokenSource();
        var workflow = new Workflow("test").Step("child", _ =>
        {
            cts.Cancel();
            throw new LoomTaskException("child exited with code 1 after Ctrl+C");
        });

        Assert.Equal(130, await workflow.RunAsync(new RunArguments(), new CapturingLogger(), cts.Token));
    }
}
