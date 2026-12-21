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
    public async Task JsonRunner_RedactsWhatATaskLogsAndKeepsVariablesShared()
    {
        var logger = new CapturingLogger();
        var task = new RecordingTask("noop", ctx =>
        {
            ctx.Workflow.Logger.LogInformation("connecting with hunter2");
            ctx.Workflow.Variables["produced"] = "value";
        });
        var project = NewProject();
        project.Steps.Add(new TaskStep { Task = "noop", DisplayName = "$(produced)" });
        var context = NewContext(logger);

        await new WorkflowRunner(new TaskRegistry([task])).RunAsync(project, context, azureDevOps: false);

        Assert.Contains("connecting with ***", logger.Messages);
        Assert.DoesNotContain(logger.Messages, m => m.Contains("hunter2"));
        Assert.Equal("value", context.Variables["produced"]);
    }

    [Fact]
    public async Task JsonRunner_RedactsFailuresAnnotationsAndDryRun()
    {
        var runner = new WorkflowRunner(new TaskRegistry([new RecordingTask("noop", _ => throw new LoomTaskException("rejected hunter2"))]));

        var output = await ConsoleCapture.CaptureAsync(async () =>
        {
            var ex = await Assert.ThrowsAsync<LoomTaskException>(() => runner.RunAsync(NewProject(), NewContext(new CapturingLogger()), azureDevOps: true));
            Assert.DoesNotContain("hunter2", ex.ToString());
            await runner.RunAsync(NewProject(), NewContext(new CapturingLogger()), dryRun: true);
        });

        Assert.DoesNotContain("hunter2", output);
    }

    [Fact]
    public async Task JsonRunner_RedactsAnUnexpectedExceptionWithoutMakingItALoomException()
    {
        var runner = new WorkflowRunner(new TaskRegistry([new RecordingTask("noop", _ => throw new FormatException("bad hunter2"))]));

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => runner.RunAsync(NewProject(), NewContext(new CapturingLogger()), azureDevOps: false));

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

        await new WorkflowRunner(new TaskRegistry([task])).RunAsync(project, NewContext(logger), azureDevOps: false);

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

    private static WorkflowContext NewContext(ILogger logger) => new() { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = logger };
}
