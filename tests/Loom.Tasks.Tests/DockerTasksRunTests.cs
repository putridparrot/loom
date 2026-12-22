using Loom.Core;
using Loom.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

/// <summary>What the docker tasks run, checked with a fake process runner so no Docker is needed.</summary>
public class DockerTasksRunTests
{
    [Fact]
    public async Task Login_SendsThePasswordOnStandardInputOnly()
    {
        var processes = new FakeProcessRunner();

        await new DockerLoginTask { Registry = "ghcr.io", Username = "me", Password = "s3cret" }
            .ExecuteAsync(NewContext(processes), CancellationToken.None);

        var request = processes.Single;
        Assert.Equal("docker", request.FileName);
        Assert.Equal(["login", "--username", "me", "--password-stdin", "ghcr.io"], request.Arguments);
        Assert.Equal("s3cret", request.Options.StandardInput);
        Assert.DoesNotContain("s3cret", processes.CommandLines.Single());
    }

    [Fact]
    public async Task Login_FailsTheStepWhenDockerFails()
    {
        var processes = new FakeProcessRunner().RespondToAll(exitCode: 1, error: "unauthorized");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new DockerLoginTask { Username = "me", Password = "x" }.ExecuteAsync(NewContext(processes), CancellationToken.None));

        Assert.Contains("'docker login' exited with code 1", ex.Message);
    }

    [Fact]
    public async Task Push_PushesEachTagInTurnAndStopsAtTheFirstFailure()
    {
        var processes = new FakeProcessRunner().RespondWhenArgument("app:2", exitCode: 1);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new DockerPushTask { Tags = ["app:1", "app:2", "app:3"] }.ExecuteAsync(NewContext(processes), CancellationToken.None));

        Assert.Equal(["docker push app:1", "docker push app:2"], processes.CommandLines);
        Assert.Contains("'docker push app:2'", ex.Message);
    }

    [Fact]
    public async Task Build_TreatsStandardErrorAsProgress()
    {
        var processes = new FakeProcessRunner();

        await new DockerBuildTask { Tags = ["app:1"] }.ExecuteAsync(NewContext(processes), CancellationToken.None);

        var request = processes.Single;
        Assert.Equal("build", request.Arguments[0]);
        Assert.True(request.Options.StandardErrorIsProgress);
    }

    [Fact]
    public async Task ComposeUpAndDown_RunDockerCompose()
    {
        var processes = new FakeProcessRunner();

        await new DockerComposeUpTask().ExecuteAsync(NewContext(processes), CancellationToken.None);
        await new DockerComposeDownTask().ExecuteAsync(NewContext(processes), CancellationToken.None);

        Assert.Equal(["compose", "up"], processes.Requests[0].Arguments.Take(2));
        Assert.Equal(["compose", "down"], processes.Requests[1].Arguments.Take(2));
        Assert.All(processes.Requests, request => Assert.True(request.Options.StandardErrorIsProgress));
    }

    private static StepContext NewContext(FakeProcessRunner processes) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance, Processes = processes },
        DisplayName = "docker",
        Inputs = new Dictionary<string, string>(),
    };
}
