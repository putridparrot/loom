using System.Diagnostics;

namespace Loom.Core.Tests;

public class RetryDelayTests
{
    [Theory]
    [InlineData(null, 1, 0)]
    [InlineData(0, 3, 0)]
    [InlineData(5, 1, 5)]
    [InlineData(5, 2, 10)]
    [InlineData(5, 3, 20)]
    [InlineData(5, 1000, 300)]
    [InlineData(600, 4, 600)]
    public void DelayAfter_DoublesUpToTheCap(int? delaySeconds, int failedAttempt, int expectedSeconds)
    {
        TimeSpan? delay = delaySeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), RetryBackoff.DelayAfter(delay, failedAttempt));
    }

    [Fact]
    public async Task Workflow_WaitsBeforeRetrying()
    {
        var task = new FlakyTask("flaky", failuresBeforeSuccess: 1);
        var stopwatch = Stopwatch.StartNew();

        Assert.Equal(0, await new Workflow("test").Step("flaky", task, retries: 1, retryDelay: TimeSpan.FromMilliseconds(300)).RunAsync([]));

        Assert.Equal(2, task.Attempts);
        Assert.True(stopwatch.ElapsedMilliseconds >= 250);
    }

    [Fact]
    public async Task Workflow_CancellingDuringTheDelayStopsWithoutRetrying()
    {
        using var cts = new CancellationTokenSource();
        var attempts = 0;
        Action<StepContext> failing = _ =>
        {
            attempts++;
            cts.CancelAfter(300);
            throw new LoomTaskException("failed");
        };

        Assert.Equal(130, await new Workflow("test").Step("flaky", failing, retries: 1, retryDelay: TimeSpan.FromHours(1)).RunAsync([], cts.Token));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Runner_CancellingDuringTheDelayStopsWithoutRetrying()
    {
        using var cts = new CancellationTokenSource();
        var task = new RecordingTask("flaky", _ =>
        {
            cts.CancelAfter(300);
            throw new LoomTaskException("failed");
        });
        var project = new LoomProject { Steps = [new TaskStep { Task = "flaky", Retries = 1, RetryDelaySeconds = 3600 }] };
        var context = new WorkflowContext
        {
            WorkingDirectory = Directory.GetCurrentDirectory(),
            Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WorkflowRunner(new TaskRegistry([task])).RunAsync(project, context, cancellationToken: cts.Token));
        Assert.Single(task.Invocations);
    }

    [Fact]
    public void Step_RejectsANegativeDelay() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Workflow("test").Step("a", new RecordingTask("a"), retryDelay: TimeSpan.FromSeconds(-1)));

    [Fact]
    public async Task DryRun_ShowsTheDelay()
    {
        var workflow = new Workflow("test").Step("flaky", new RecordingTask("a"), retries: 2, retryDelay: TimeSpan.FromSeconds(5));

        var output = await ConsoleCapture.CaptureAsync(() => workflow.RunAsync(["--dry-run"]));

        Assert.Contains("up to 2 retries, first after 00:00:05", output);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void Load_RejectsAnOutOfRangeDelay(int seconds)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, $$"""{ "steps": [{ "task": "exec", "retries": 1, "retryDelaySeconds": {{seconds}} }] }""");
            Assert.Contains("retryDelaySeconds", Assert.Throws<LoomException>(() => LoomProjectLoader.Load(path)).Message);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
