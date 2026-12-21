using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.DotNet.Tests;

public class DotNetTestTaskTests
{
    [Fact]
    public async Task ExecuteAsync_ThrowsWhenProjectDoesNotExist()
    {
        var task = new DotNetTestTask();
        var context = NewStepContext(new Dictionary<string, string> { ["project"] = "does-not-exist.csproj" });

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_CollatesFailuresAcrossACommaSeparatedListOfProjects()
    {
        var task = new DotNetTestTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["project"] = "does-not-exist-a.csproj, does-not-exist-b.csproj",
        });

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));

        Assert.Contains("does-not-exist-a.csproj", ex.Message);
        Assert.Contains("does-not-exist-b.csproj", ex.Message);
        Assert.Contains("2 project(s)", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenProjectInputIsMissing()
    {
        var task = new DotNetTestTask();
        var context = NewStepContext(new Dictionary<string, string>());

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public void BuildArguments_AddsNoBuildAndFilterOnlyWhenRequested()
    {
        Assert.Equal(["test", "a.csproj", "--configuration", "Release"],
            DotNetTestTask.BuildArguments(NewStepContext(new Dictionary<string, string>()), "a.csproj"));

        var context = NewStepContext(new Dictionary<string, string> { ["noBuild"] = "True", ["filter"] = "Fast" });
        Assert.Equal(["test", "a.csproj", "--configuration", "Release", "--no-build", "--filter", "Fast"],
            DotNetTestTask.BuildArguments(context, "a.csproj"));
    }

    private static StepContext NewStepContext(IReadOnlyDictionary<string, string> inputs) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "dotnet-test",
        Inputs = inputs,
    };
}
