using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.DotNet.Tests;

public class DotNetTestTaskTests
{
    [Fact]
    public async Task ExecuteAsync_ThrowsWhenProjectDoesNotExist()
    {
        var context = NewStepContext(new() { ["project"] = "does-not-exist.csproj" });

        await Assert.ThrowsAsync<LoomTaskException>(() => new DotNetTestTask().ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_CollatesFailuresAcrossAListOfProjects()
    {
        var task = new DotNetTestTask { Projects = ["does-not-exist-a.csproj", "does-not-exist-b.csproj"] };

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(NewStepContext(), CancellationToken.None));

        Assert.Contains("does-not-exist-a.csproj", ex.Message);
        Assert.Contains("does-not-exist-b.csproj", ex.Message);
        Assert.Contains("2 project(s)", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenProjectInputIsMissing() =>
        await Assert.ThrowsAsync<LoomTaskException>(() => new DotNetTestTask().ExecuteAsync(NewStepContext(), CancellationToken.None));

    [Fact]
    public void BuildCommands_AddsNoBuildAndFilterOnlyWhenRequested()
    {
        Assert.Equal(["test", "a.csproj", "--configuration", "Release"],
            Assert.Single(new DotNetTestTask().BuildCommands(NewStepContext(new() { ["project"] = "a.csproj" }))).Arguments);

        var context = NewStepContext(new() { ["project"] = "a.csproj", ["noBuild"] = "True", ["filter"] = "Fast" });
        Assert.Equal(["test", "a.csproj", "--configuration", "Release", "--no-build", "--filter", "Fast"],
            Assert.Single(new DotNetTestTask().BuildCommands(context)).Arguments);
    }

    [Fact]
    public void BuildCommands_OnePerProjectFromAListInput()
    {
        var context = NewStepContext(lists: new() { ["project"] = ["a.csproj", "b.csproj"] });

        Assert.Equal(["a.csproj", "b.csproj"], new DotNetTestTask().BuildCommands(context).Select(c => c.Project));
    }

    [Fact]
    public void Properties_GiveTheSameArgumentsAsInputs()
    {
        var task = new DotNetTestTask { Projects = ["a.csproj"], Configuration = "Debug", NoBuild = true, Filter = "Fast" };

        Assert.Equal(["test", "a.csproj", "--configuration", "Debug", "--no-build", "--filter", "Fast"],
            Assert.Single(task.BuildCommands(NewStepContext())).Arguments);
    }

    [Fact]
    public void BuildCommands_ThrowsForAnUnknownInput() =>
        Assert.Contains("projects", Assert.Throws<LoomTaskException>(() =>
            new DotNetTestTask().BuildCommands(NewStepContext(new() { ["projects"] = "a.csproj" }))).Message);

    private static StepContext NewStepContext(Dictionary<string, string>? inputs = null, Dictionary<string, IReadOnlyList<string>>? lists = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "dotnet-test",
        Inputs = inputs ?? [],
        ListInputs = lists ?? [],
    };
}
