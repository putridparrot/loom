namespace Loom.Core.Tests;

public class WorkflowForEachTests
{
    [Fact]
    public async Task RunAsync_ForEachRunsOneStepPerItem()
    {
        var seen = new List<string>();
        var workflow = new Workflow("test")
            .ForEach(["a", "b", "c"], item => $"Process {item}", (string item, StepContext _) => seen.Add(item));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.Equal(["a", "b", "c"], seen);
    }

    [Fact]
    public async Task RunAsync_ForEachCanCreateATaskPerItem()
    {
        var tasks = new List<RecordingTask>();
        var workflow = new Workflow("test").ForEach(["a", "b"], item => $"Process {item}", item =>
        {
            var task = new RecordingTask($"task-{item}");
            tasks.Add(task);
            return task;
        });

        Assert.Equal(0, await workflow.RunAsync([]));

        Assert.Equal(["task-a", "task-b"], tasks.Select(t => t.Name));
        Assert.All(tasks, task => Assert.Single(task.Invocations));
    }

    [Fact]
    public async Task RunAsync_ExpandsEachItemOfAListInputOnItsOwn()
    {
        var task = new RecordingTask("noop");
        var workflow = new Workflow("test")
            .WithVariable("v", "a, b")
            .Step("Use list", task, s => s.Input("items", ["$(v)", "c"]).Input("name", "x"));

        Assert.Equal(0, await workflow.RunAsync([]));

        var context = Assert.Single(task.Invocations);
        Assert.Equal(["a, b", "c"], context.ListInputs["ITEMS"]);
        Assert.Equal("x", context.Inputs["name"]);
    }

    [Fact]
    public async Task RunAsync_ForEachGeneratesIndependentlyFilterableSteps()
    {
        var seen = new List<string>();
        var workflow = new Workflow("test")
            .ForEach(["a", "b", "c"], item => $"Process {item}", (string item, StepContext _) => seen.Add(item));

        var exitCode = await workflow.RunAsync(["--step", "Process b"]);

        Assert.Equal(0, exitCode);
        Assert.Equal(["b"], seen);
    }

    [Fact]
    public async Task RunAsync_ForEachStepsAppearIndividuallyInDryRun()
    {
        var workflow = new Workflow("test")
            .ForEach(["tests/A.csproj", "tests/B.csproj"], item => $"Test {item}", new RecordingTask("dotnet-test"),
                (item, s) => s.Input("project", item));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--dry-run"]));

        Assert.Contains("Test tests/A.csproj", output);
        Assert.Contains("Test tests/B.csproj", output);
    }

    [Fact]
    public async Task RunAsync_ForEachPassesPerItemInputsToTheTask()
    {
        var task = new RecordingTask("dotnet-test");
        var workflow = new Workflow("test")
            .ForEach(["tests/A.csproj", "tests/B.csproj"], item => $"Test {item}", task,
                (item, s) => s.Input("project", item));

        await workflow.RunAsync([]);

        Assert.Equal(2, task.Invocations.Count);
        Assert.Equal("tests/A.csproj", task.Invocations[0].Inputs["project"]);
        Assert.Equal("tests/B.csproj", task.Invocations[1].Inputs["project"]);
    }

    [Fact]
    public async Task RunAsync_ForEachItemsRunConcurrentlyWhenTargetIsParallel()
    {
        var aStarted = new TaskCompletionSource();
        var bStarted = new TaskCompletionSource();
        var gates = new Dictionary<string, TaskCompletionSource> { ["a"] = aStarted, ["b"] = bStarted };
        var others = new Dictionary<string, TaskCompletionSource> { ["a"] = bStarted, ["b"] = aStarted };

        var workflow = new Workflow("test")
            .Target("all", t => t
                .Parallel()
                .ForEach(["a", "b"], item => $"Process {item}", async (string item, StepContext _, CancellationToken ct) =>
                {
                    gates[item].SetResult();
                    await others[item].Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                }));

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task RunAsync_ForEachSupportsPerItemRetries()
    {
        var task = new FlakyTask("flaky", failuresBeforeSuccess: 2);
        var workflow = new Workflow("test")
            .ForEach(["only-item"], item => $"Process {item}", task, retries: 3);

        var exitCode = await workflow.RunAsync([]);

        Assert.Equal(0, exitCode);
        Assert.Equal(3, task.Attempts);
    }
}
