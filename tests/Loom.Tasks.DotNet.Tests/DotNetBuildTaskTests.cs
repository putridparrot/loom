using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.DotNet.Tests;

public class DotNetBuildTaskTests
{
    [Fact]
    public async Task ExecuteAsync_ThrowsWhenProjectDoesNotExist()
    {
        var task = new DotNetBuildTask();
        var context = NewStepContext(new Dictionary<string, string> { ["project"] = "does-not-exist.csproj" });

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenProjectInputIsMissing()
    {
        var task = new DotNetBuildTask();
        var context = NewStepContext(new Dictionary<string, string>());

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    private static StepContext NewStepContext(IReadOnlyDictionary<string, string> inputs) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "dotnet-build",
        Inputs = inputs,
    };
}
