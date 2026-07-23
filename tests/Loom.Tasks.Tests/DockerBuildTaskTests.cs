using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class DockerBuildTaskTests
{
    [Fact]
    public void BuildArguments_DefaultsDockerfileAndContext()
    {
        var arguments = DockerBuildTask.BuildArguments(NewContext(new() { ["tag"] = "myapp:latest" }));

        Assert.Equal(["build", "--file", "Dockerfile", "--tag", "myapp:latest", "."], arguments);
    }

    [Fact]
    public void BuildArguments_UsesCustomDockerfileAndContext()
    {
        var arguments = DockerBuildTask.BuildArguments(NewContext(new()
        {
            ["dockerfile"] = "samples/Dockerfile",
            ["context"] = "samples",
            ["tag"] = "myapp:latest",
        }));

        Assert.Equal(["build", "--file", "samples/Dockerfile", "--tag", "myapp:latest", "samples"], arguments);
    }

    [Fact]
    public void BuildArguments_AddsATagFlagPerCommaSeparatedTag()
    {
        var arguments = DockerBuildTask.BuildArguments(NewContext(new() { ["tag"] = "myapp:latest, myapp:1.2.3" }));

        Assert.Equal(["build", "--file", "Dockerfile", "--tag", "myapp:latest", "--tag", "myapp:1.2.3", "."], arguments);
    }

    [Fact]
    public void BuildArguments_IncludesTargetWhenGiven()
    {
        var arguments = DockerBuildTask.BuildArguments(NewContext(new() { ["tag"] = "x", ["target"] = "runtime" }));

        Assert.Contains("--target", arguments);
        Assert.Contains("runtime", arguments);
    }

    [Fact]
    public void BuildArguments_IncludesPlatformWhenGiven()
    {
        var arguments = DockerBuildTask.BuildArguments(NewContext(new() { ["tag"] = "x", ["platform"] = "linux/amd64" }));

        Assert.Contains("--platform", arguments);
        Assert.Contains("linux/amd64", arguments);
    }

    [Fact]
    public void BuildArguments_IncludesNoCacheOnlyWhenTrue()
    {
        var withNoCache = DockerBuildTask.BuildArguments(NewContext(new() { ["tag"] = "x", ["noCache"] = "true" }));
        var withoutNoCache = DockerBuildTask.BuildArguments(NewContext(new() { ["tag"] = "x" }));

        Assert.Contains("--no-cache", withNoCache);
        Assert.DoesNotContain("--no-cache", withoutNoCache);
    }

    [Fact]
    public void BuildArguments_AddsABuildArgFlagPerCommaSeparatedPair()
    {
        var arguments = DockerBuildTask.BuildArguments(NewContext(new()
        {
            ["tag"] = "x",
            ["buildArgs"] = "APP_VERSION=1.2.3, GIT_SHA=abc123",
        }));

        Assert.Equal(
            ["build", "--file", "Dockerfile", "--tag", "x", "--build-arg", "APP_VERSION=1.2.3", "--build-arg", "GIT_SHA=abc123", "."],
            arguments);
    }

    [Fact]
    public void BuildArguments_ThrowsWhenTagIsMissing()
    {
        Assert.Throws<LoomTaskException>(() => DockerBuildTask.BuildArguments(NewContext(new())));
    }

    private static StepContext NewContext(Dictionary<string, string> inputs) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "docker-build",
        Inputs = inputs,
    };
}
