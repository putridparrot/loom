using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class ExecTaskTests
{
    [Fact]
    public async Task ExecuteAsync_RunsTheGivenCommandSuccessfully()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["command"] = "dotnet",
            ["arguments"] = "--version",
        });

        await task.ExecuteAsync(context, CancellationToken.None);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsALoomTaskExceptionWhenTheCommandExitsNonZero()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["command"] = "dotnet",
            ["arguments"] = "nonexistent-verb-xyz",
        });

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenCommandInputIsMissing()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>());

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_CapturesStdoutIntoAWorkflowVariableWhenRequested()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["command"] = "cmd",
            ["arguments"] = "/c echo hello-world",
            ["captureStdoutAs"] = "greeting",
        });

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("hello-world", context.Workflow.Variables["greeting"]);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotSetAnyVariableWhenCaptureStdoutAsIsNotGiven()
    {
        var task = new ExecTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["command"] = "dotnet",
            ["arguments"] = "--version",
        });

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Empty(context.Workflow.Variables);
    }

    private static StepContext NewStepContext(IReadOnlyDictionary<string, string> inputs) => new()
    {
        Workflow = new WorkflowContext
        {
            WorkingDirectory = Directory.GetCurrentDirectory(),
            Logger = NullLogger.Instance,
        },
        DisplayName = "exec",
        Inputs = inputs,
    };
}
