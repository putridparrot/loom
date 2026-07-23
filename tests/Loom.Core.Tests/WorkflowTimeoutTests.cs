namespace Loom.Core.Tests;

public class WorkflowTimeoutTests
{
    [Fact]
    public async Task RunAsync_StepThatExceedsItsTimeoutFails()
    {
        var workflow = new Workflow("test")
            .Step("slow", async (_, ct) => await Task.Delay(TimeSpan.FromSeconds(30), ct), timeout: TimeSpan.FromMilliseconds(100));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task RunAsync_TimeoutMessageIsReported()
    {
        var workflow = new Workflow("test")
            .Step("slow", async (_, ct) => await Task.Delay(TimeSpan.FromSeconds(30), ct), timeout: TimeSpan.FromMilliseconds(100));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync([]));

        Assert.Contains("timed out", output);
    }

    [Fact]
    public async Task RunAsync_ATimeoutCountsAsAFailedAttemptAndCanBeRetried()
    {
        var attempts = 0;
        var workflow = new Workflow("test")
            .Step(
                "flaky-slow",
                async (_, ct) =>
                {
                    attempts++;
                    if (attempts < 3)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), ct);
                    }
                },
                retries: 3,
                timeout: TimeSpan.FromMilliseconds(100));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task RunAsync_StepWithinItsTimeoutSucceedsNormally()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .Step("fast", _ => ran = true, timeout: TimeSpan.FromSeconds(30));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.True(ran);
    }

    [Fact]
    public async Task RunAsync_DryRunShowsTheTimeout()
    {
        var workflow = new Workflow("test").Step("slow", new RecordingTask("slow"), timeout: TimeSpan.FromMinutes(5));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--dry-run"]));

        Assert.Contains("timeout", output);
    }
}
