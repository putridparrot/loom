using Loom.Core;

namespace Loom.Cli.Tests;

public class CancellableRunTests
{
    [Fact]
    public async Task RunAsync_ReturnsZeroWhenTheRunCompletes() =>
        Assert.Equal(0, await CancellableRun.RunAsync(_ => Task.CompletedTask));

    [Fact]
    public async Task RunAsync_Returns130WhenCancelled()
    {
        using var cts = new CancellationTokenSource();

        Assert.Equal(130, await CancellableRun.RunAsync(token =>
        {
            cts.Cancel();
            return Task.Delay(Timeout.Infinite, token);
        }, cts.Token));
    }

    [Fact]
    public async Task RunAsync_Returns130WhenAStepFailsBecauseOfTheCancellation()
    {
        using var cts = new CancellationTokenSource();

        Assert.Equal(130, await CancellableRun.RunAsync(_ =>
        {
            cts.Cancel();
            throw new LoomTaskException("child exited");
        }, cts.Token));
    }

    [Fact]
    public async Task RunAsync_LetsFailuresThroughWhenNotCancelled()
    {
        await Assert.ThrowsAsync<LoomTaskException>(() => CancellableRun.RunAsync(_ => throw new LoomTaskException("failed")));
        await Assert.ThrowsAsync<OperationCanceledException>(() => CancellableRun.RunAsync(_ => throw new OperationCanceledException()));
    }
}
