using Loom.Core;
using Loom.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.DotNet.Tests;

public class DotNetTestTaskTests
{
    [Fact]
    public async Task ExecuteAsync_ThrowsWhenDotnetTestFails()
    {
        var processes = new FakeProcessRunner().RespondToAll(exitCode: 1);
        var context = NewStepContext(new() { ["project"] = "App.Tests.csproj" }, processes: processes);

        await Assert.ThrowsAsync<LoomTaskException>(() => new DotNetTestTask().ExecuteAsync(context, CancellationToken.None));
        Assert.Equal("test", processes.Single.Arguments[0]);
    }

    [Fact]
    public async Task ExecuteAsync_RunsEveryProjectAndCollatesTheFailures()
    {
        var processes = new FakeProcessRunner()
            .RespondWhenArgument("a.csproj", exitCode: 1)
            .RespondWhenArgument("c.csproj", exitCode: 3);
        var task = new DotNetTestTask { Projects = ["a.csproj", "b.csproj", "c.csproj"] };

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(NewStepContext(processes: processes), CancellationToken.None));

        Assert.Equal(["a.csproj", "b.csproj", "c.csproj"], processes.Requests.Select(request => request.Arguments[1]));
        Assert.Contains("'a.csproj' exited with code 1", ex.Message);
        Assert.Contains("'c.csproj' exited with code 3", ex.Message);
        Assert.DoesNotContain("b.csproj", ex.Message);
        Assert.Contains("failed for 2 project(s)", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_SucceedsWhenEveryProjectPasses()
    {
        var processes = new FakeProcessRunner();
        var task = new DotNetTestTask { Projects = ["a.csproj", "b.csproj"] };

        await task.ExecuteAsync(NewStepContext(processes: processes), CancellationToken.None);

        Assert.Equal(2, processes.Requests.Count);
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

    private static StepContext NewStepContext(Dictionary<string, string>? inputs = null, Dictionary<string, IReadOnlyList<string>>? lists = null, FakeProcessRunner? processes = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance, Processes = processes ?? new FakeProcessRunner() },
        DisplayName = "dotnet-test",
        Inputs = inputs ?? [],
        ListInputs = lists ?? [],
    };
}
