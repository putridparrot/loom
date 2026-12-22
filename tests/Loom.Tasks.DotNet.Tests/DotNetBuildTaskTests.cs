using Loom.Core;
using Loom.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.DotNet.Tests;

public class DotNetBuildTaskTests
{
    [Fact]
    public async Task ExecuteAsync_RunsDotnetBuildInTheWorkingDirectory()
    {
        var processes = new FakeProcessRunner();
        var context = NewStepContext(new Dictionary<string, string> { ["project"] = "App.csproj" }, processes);

        await new DotNetBuildTask().ExecuteAsync(context, CancellationToken.None);

        var request = processes.Single;
        Assert.Equal("dotnet", request.FileName);
        Assert.Equal(["build", "App.csproj"], request.Arguments.Take(2));
        Assert.Equal(context.Workflow.WorkingDirectory, request.WorkingDirectory);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenDotnetFails()
    {
        var processes = new FakeProcessRunner().RespondToAll(exitCode: 1);
        var context = NewStepContext(new Dictionary<string, string> { ["project"] = "does-not-exist.csproj" }, processes);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => new DotNetBuildTask().ExecuteAsync(context, CancellationToken.None));

        Assert.Contains("exited with code 1", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenProjectInputIsMissing()
    {
        var processes = new FakeProcessRunner();
        var context = NewStepContext(new Dictionary<string, string>(), processes);

        await Assert.ThrowsAsync<LoomTaskException>(() => new DotNetBuildTask().ExecuteAsync(context, CancellationToken.None));
        Assert.Empty(processes.Requests);
    }

    private static StepContext NewStepContext(IReadOnlyDictionary<string, string> inputs, FakeProcessRunner processes) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance, Processes = processes },
        DisplayName = "dotnet-build",
        Inputs = inputs,
    };
}
