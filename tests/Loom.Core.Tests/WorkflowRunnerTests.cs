using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core.Tests;

public class WorkflowRunnerTests
{
    [Fact]
    public async Task RunAsync_ExpandsVariablesFromProjectDefaults()
    {
        var task = new RecordingTask("greet");
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject
        {
            Variables = new Dictionary<string, string> { ["environment"] = "dev" },
            Steps = [new TaskStep { Task = "greet", Inputs = new Dictionary<string, string> { ["target"] = "$(environment)" } }],
        };

        await runner.RunAsync(project, NewWorkflowContext());

        Assert.Equal("dev", task.Invocations.Single().Inputs["target"]);
    }

    [Fact]
    public async Task RunAsync_OverrideWinsOverProjectDefault()
    {
        var task = new RecordingTask("greet");
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject
        {
            Variables = new Dictionary<string, string> { ["environment"] = "dev" },
            Steps = [new TaskStep { Task = "greet", Inputs = new Dictionary<string, string> { ["target"] = "$(environment)" } }],
        };

        await runner.RunAsync(project, NewWorkflowContext(overrides: new Dictionary<string, string> { ["environment"] = "staging" }));

        Assert.Equal("staging", task.Invocations.Single().Inputs["target"]);
    }

    [Fact]
    public async Task RunAsync_OnlyTaskFiltersSteps()
    {
        var build = new RecordingTask("build");
        var test = new RecordingTask("test");
        var runner = new WorkflowRunner(new TaskRegistry([build, test]));
        var project = new LoomProject
        {
            Steps = [new TaskStep { Task = "build" }, new TaskStep { Task = "test" }],
        };

        await runner.RunAsync(project, NewWorkflowContext(), onlyTask: "test");

        Assert.Empty(build.Invocations);
        Assert.Single(test.Invocations);
    }

    [Fact]
    public async Task RunAsync_ThrowsWhenOnlyTaskMatchesNoStep()
    {
        var runner = new WorkflowRunner(new TaskRegistry([new RecordingTask("build")]));
        var project = new LoomProject { Steps = [new TaskStep { Task = "build" }] };

        await Assert.ThrowsAsync<LoomException>(() => runner.RunAsync(project, NewWorkflowContext(), onlyTask: "does-not-exist"));
    }

    [Fact]
    public async Task RunAsync_RetriesAndSucceeds()
    {
        var task = new FlakyTask("build", failuresBeforeSuccess: 2);
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", Retries = 2 }] };

        await runner.RunAsync(project, NewWorkflowContext());

        Assert.Equal(3, task.Attempts);
    }

    [Fact]
    public async Task RunAsync_ThrowsAfterExhaustingRetries()
    {
        var task = new FlakyTask("build", failuresBeforeSuccess: int.MaxValue);
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", Retries = 2 }] };

        await Assert.ThrowsAsync<LoomTaskException>(() => runner.RunAsync(project, NewWorkflowContext()));
        Assert.Equal(3, task.Attempts);
    }

    [Fact]
    public async Task RunAsync_StepTimesOutAndThrows()
    {
        var task = new SlowTask("slow", TimeSpan.FromSeconds(30));
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject { Steps = [new TaskStep { Task = "slow", TimeoutSeconds = 1 }] };

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => runner.RunAsync(project, NewWorkflowContext()));
        Assert.Contains("timed out", ex.Message);
    }

    [Fact]
    public async Task RunAsync_DryRunShowsTheTimeout()
    {
        var task = new RecordingTask("build");
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", DisplayName = "Build it", TimeoutSeconds = 300 }] };

        var output = await ConsoleCapture.CaptureAsync(() => runner.RunAsync(project, NewWorkflowContext(), dryRun: true));

        Assert.Contains("timeout", output);
    }

    [Fact]
    public async Task RunAsync_RedactsSecretsListedInTheProject()
    {
        var capturingLogger = new CapturingLogger();
        var task = new RecordingTask("noop");
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject
        {
            Variables = new Dictionary<string, string> { ["password"] = "hunter2" },
            Secrets = ["password"],
            Steps = [new TaskStep { Task = "noop", DisplayName = "Connecting with $(password)" }],
        };

        await runner.RunAsync(project, NewWorkflowContext(logger: capturingLogger));

        Assert.DoesNotContain(capturingLogger.Messages, m => m.Contains("hunter2"));
        Assert.Contains(capturingLogger.Messages, m => m.Contains("***"));
    }

    [Fact]
    public async Task RunAsync_DryRunPrintsThePlanWithoutInvokingTasks()
    {
        var task = new RecordingTask("build");
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", DisplayName = "Build it" }] };

        var output = await ConsoleCapture.CaptureAsync(() => runner.RunAsync(project, NewWorkflowContext(), dryRun: true));

        Assert.Empty(task.Invocations);
        Assert.Contains("Build it", output);
    }

    [Fact]
    public async Task RunAsync_DryRunShowsRetryCount()
    {
        var task = new RecordingTask("build");
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", DisplayName = "Build it", Retries = 2 }] };

        var output = await ConsoleCapture.CaptureAsync(() => runner.RunAsync(project, NewWorkflowContext(), dryRun: true));

        Assert.Contains("up to 2 retries", output);
    }

    [Fact]
    public async Task RunAsync_EmitsAdoLogIssueOnFailureWhenForced()
    {
        var task = new FlakyTask("build", failuresBeforeSuccess: int.MaxValue);
        var runner = new WorkflowRunner(new TaskRegistry([task]));
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", DisplayName = "Build it" }] };

        var output = await ConsoleCapture.CaptureAsync(async () =>
            await Assert.ThrowsAsync<LoomTaskException>(() => runner.RunAsync(project, NewWorkflowContext(), azureDevOps: true)));

        Assert.Contains("##vso[task.logissue type=error]Build it:", output);
    }

    private static WorkflowContext NewWorkflowContext(IReadOnlyDictionary<string, string>? overrides = null, ILogger? logger = null) => new()
    {
        WorkingDirectory = Directory.GetCurrentDirectory(),
        Logger = logger ?? NullLogger.Instance,
        VariableOverrides = overrides ?? new Dictionary<string, string>(),
    };
}
