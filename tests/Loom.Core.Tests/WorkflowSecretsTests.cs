namespace Loom.Core.Tests;

public class WorkflowSecretsTests
{
    [Fact]
    public async Task RunAsync_RedactsASecretUsedInAStepDisplayName()
    {
        var task = new RecordingTask("noop");
        var workflow = new Workflow("test")
            .WithSecret("password", "hunter2")
            .Step("Connecting with $(password)", task);

        var output = await ConsoleCapture.CaptureAsync(async () =>
        {
            var exitCode = await workflow.RunAsync([]);
            Assert.Equal(0, exitCode);
        });

        Assert.DoesNotContain("hunter2", output);
        Assert.Contains("***", output);
    }

    [Fact]
    public async Task RunAsync_RedactsAnOverriddenSecretValueToo()
    {
        var task = new RecordingTask("noop");
        var workflow = new Workflow("test")
            .WithSecret("password", "default-secret")
            .Step("Connecting with $(password)", task);

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--set", "password=overridden-secret"]));

        Assert.DoesNotContain("overridden-secret", output);
        Assert.Contains("***", output);
    }

    [Fact]
    public async Task RunAsync_DoesNotRedactPlainVariablesThatArentSecrets()
    {
        var task = new RecordingTask("noop");
        var workflow = new Workflow("test")
            .WithVariable("environment", "staging")
            .Step("Deploying to $(environment)", task);

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync([]));

        Assert.Contains("staging", output);
    }
}
