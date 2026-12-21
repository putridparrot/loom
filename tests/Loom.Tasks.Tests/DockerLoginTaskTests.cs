using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class DockerLoginTaskTests
{
    [Fact]
    public void BuildArguments_ReadsThePasswordFromStandardInput()
    {
        var arguments = new DockerLoginTask().BuildArguments(NewContext(new() { ["username"] = "me", ["password"] = "s3cret" }));

        Assert.Equal(["login", "--username", "me", "--password-stdin"], arguments);
    }

    [Fact]
    public void BuildArguments_AddsTheRegistryLast()
    {
        var context = NewContext();
        context.Workflow.Variables["registry"] = "ghcr.io";

        var arguments = new DockerLoginTask { Registry = "$(registry)", Username = "me", Password = "x" }.BuildArguments(context);

        Assert.Equal(["login", "--username", "me", "--password-stdin", "ghcr.io"], arguments);
    }

    [Fact]
    public void BuildArguments_NeverPutsThePasswordOnTheCommandLine()
    {
        var arguments = new DockerLoginTask().BuildArguments(NewContext(new() { ["username"] = "me", ["password"] = "s3cret" }));

        Assert.DoesNotContain(arguments, a => a.Contains("s3cret", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildArguments_ThrowsWhenUsernameIsMissing() =>
        Assert.Contains("username", Assert.Throws<LoomTaskException>(() => new DockerLoginTask().BuildArguments(NewContext(new() { ["password"] = "x" }))).Message);

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenPasswordIsMissing()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new DockerLoginTask { Username = "me" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("password", ex.Message);
    }

    private static StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "docker-login",
        Inputs = inputs ?? [],
    };
}
