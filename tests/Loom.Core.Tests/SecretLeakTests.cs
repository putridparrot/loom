using Microsoft.Extensions.Logging;

namespace Loom.Core.Tests;

public class SecretLeakTests
{
    [Fact]
    public async Task Workflow_DryRunRedactsDisplayNames()
    {
        var workflow = new Workflow("test").WithSecret("password", "hunter2").Step("Use $(password)", new RecordingTask("noop"));

        var output = await ConsoleCapture.CaptureAsync(() => workflow.RunAsync(["--dry-run"]));

        Assert.Contains("Use ***", output);
        Assert.DoesNotContain("hunter2", output);
    }

    [Fact]
    public async Task Workflow_AdoAnnotationIsRedacted()
    {
        var workflow = new Workflow("test").WithSecret("password", "hunter2")
            .Step("Use $(password)", new RecordingTask("noop", _ => throw new LoomTaskException("rejected hunter2")));

        var output = await ConsoleCapture.CaptureAsync(() => workflow.RunAsync(["--ado"]));

        Assert.Contains("##vso[task.logissue", output);
        Assert.DoesNotContain("hunter2", output);
    }

    [Fact]
    public async Task JsonRunner_RedactsWhatATaskLogsAndSharesVariablesBetweenSteps()
    {
        var logger = new CapturingLogger();
        var task = new RecordingTask("noop", ctx =>
        {
            ctx.Workflow.Logger.LogInformation("connecting with hunter2");
            ctx.Workflow.Variables["produced"] = "value";
        });
        var project = NewProject();
        project.Steps.Add(new TaskStep { Task = "noop", DisplayName = "Then $(produced)" });

        Assert.Equal(0, await RunAsync(project, task, logger));

        Assert.Contains("connecting with ***", logger.Messages);
        Assert.Contains(logger.Messages, m => m.Contains("Then value"));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("hunter2"));
    }

    [Fact]
    public async Task JsonRunner_RedactsFailuresAnnotationsAndDryRun()
    {
        var logger = new CapturingLogger();
        var task = new RecordingTask("noop", _ => throw new LoomTaskException("rejected hunter2"));

        var output = await ConsoleCapture.CaptureAsync(async () =>
        {
            Assert.Equal(1, await RunAsync(NewProject(), task, logger, "--ado"));
            Assert.Equal(0, await RunAsync(NewProject(), task, logger, "--dry-run"));
        });

        Assert.Contains("##vso[task.logissue", output);
        Assert.DoesNotContain("hunter2", output);
        Assert.Contains(logger.Messages, m => m.Contains("rejected ***"));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("hunter2"));
    }

    [Fact]
    public async Task JsonRunner_RedactsAnUnexpectedExceptionWithoutMakingItALoomException()
    {
        var logger = new CapturingLogger();

        Assert.Equal(2, await RunAsync(NewProject(), new RecordingTask("noop", _ => throw new FormatException("bad hunter2")), logger));

        var ex = Assert.Single(logger.Exceptions);
        Assert.IsNotAssignableFrom<LoomException>(ex);
        Assert.DoesNotContain("hunter2", ex.ToString());
        Assert.Contains(nameof(FormatException), ex.ToString());
    }

    [Fact]
    public async Task Workflow_RedactsASecretProducedWhileRunning()
    {
        var workflow = new Workflow("test").WithSecret("token")
            .Step("Fetch", ctx =>
            {
                Assert.True(ctx.Workflow.IsSecret("TOKEN"));
                ctx.Workflow.Variables["token"] = "hunter2";
            })
            .Step("Use $(token)", new RecordingTask("noop", _ => throw new LoomTaskException("rejected hunter2")));

        var output = await ConsoleCapture.CaptureAsync(() => workflow.RunAsync(["--ado"]));

        Assert.Contains("Use ***", output);
        Assert.Contains("rejected ***", output);
        Assert.DoesNotContain("hunter2", output);
    }

    [Fact]
    public async Task JsonRunner_RedactsASecretProducedWhileRunning()
    {
        var logger = new CapturingLogger();
        var task = new RecordingTask("noop", ctx =>
        {
            ctx.Workflow.Variables["token"] = "first-value";
            ctx.Workflow.Logger.LogInformation("got first-value");
            ctx.Workflow.Variables["token"] = "second-value";
            ctx.Workflow.Logger.LogInformation("replaced first-value with second-value");
        });
        var project = new LoomProject { Secrets = ["token"], Steps = [new TaskStep { Task = "noop" }] };

        Assert.Equal(0, await RunAsync(project, task, logger));

        Assert.Contains("got ***", logger.Messages);
        Assert.Contains("replaced *** with ***", logger.Messages);
    }

    [Fact]
    public void RedactingLogger_ReplacesTheLongestSecretFirst()
    {
        var inner = new CapturingLogger();
        new RedactingLogger(inner, ["abc", "abcdef"]).LogInformation("value abcdef");

        Assert.Equal("value ***", Assert.Single(inner.Messages));
    }

    private static LoomProject NewProject() => new()
    {
        Variables = new Dictionary<string, string> { ["password"] = "hunter2" },
        Secrets = ["password"],
        Steps = [new TaskStep { Task = "noop", DisplayName = "Use $(password)" }],
    };

    private static Task<int> RunAsync(LoomProject project, ITask task, ILogger logger, params string[] args) =>
        Workflow.FromProject(project, new TaskRegistry([task])).RunAsync(RunArguments.Parse(args), logger);
}
