namespace Loom.Core.Tests;

public class WorkflowRetryTests
{
    [Fact]
    public async Task RunAsync_RetriesAndSucceedsBeforeExhaustingAttempts()
    {
        var task = new FlakyTask("flaky", failuresBeforeSuccess: 2);
        var workflow = new Workflow("test").Step("flaky step", task, retries: 3);

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.Equal(3, task.Attempts);
    }

    [Fact]
    public async Task RunAsync_FailsAfterExhaustingAllRetries()
    {
        var task = new FlakyTask("always-fails", failuresBeforeSuccess: int.MaxValue);
        var workflow = new Workflow("test").Step("flaky step", task, retries: 2);

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(1, exitCode);
        Assert.Equal(3, task.Attempts);
    }

    [Fact]
    public async Task RunAsync_NoRetriesByDefault()
    {
        var task = new FlakyTask("fails-once", failuresBeforeSuccess: int.MaxValue);
        var workflow = new Workflow("test").Step("flaky step", task);

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(1, exitCode);
        Assert.Equal(1, task.Attempts);
    }
}
