using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class DockerBuildTaskTests
{
    [Fact]
    public void BuildArguments_DefaultsDockerfileAndContext()
    {
        var arguments = new DockerBuildTask().BuildArguments(NewContext(new() { ["tag"] = "myapp:latest" }));

        Assert.Equal(["build", "--file", "Dockerfile", "--tag", "myapp:latest", "."], arguments);
    }

    [Fact]
    public void BuildArguments_UsesCustomDockerfileAndContext()
    {
        var arguments = new DockerBuildTask().BuildArguments(NewContext(new()
        {
            ["dockerfile"] = "samples/Dockerfile",
            ["context"] = "samples",
            ["tag"] = "myapp:latest",
        }));

        Assert.Equal(["build", "--file", "samples/Dockerfile", "--tag", "myapp:latest", "samples"], arguments);
    }

    [Fact]
    public void BuildArguments_AddsATagFlagPerListedTag()
    {
        var arguments = new DockerBuildTask().BuildArguments(NewContext(lists: new() { ["tag"] = ["myapp:latest", "myapp:1.2.3"] }));

        Assert.Equal(["build", "--file", "Dockerfile", "--tag", "myapp:latest", "--tag", "myapp:1.2.3", "."], arguments);
    }

    [Fact]
    public void BuildArguments_NoLongerSplitsAStringOnCommas()
    {
        var arguments = new DockerBuildTask().BuildArguments(NewContext(new() { ["tag"] = "x", ["buildArgs"] = "NOTE=a, b" }));

        Assert.Equal(["build", "--file", "Dockerfile", "--tag", "x", "--build-arg", "NOTE=a, b", "."], arguments);
    }

    [Fact]
    public void BuildArguments_IncludesTargetAndPlatformWhenGiven()
    {
        var arguments = new DockerBuildTask().BuildArguments(NewContext(new() { ["tag"] = "x", ["target"] = "runtime", ["platform"] = "linux/amd64" }));

        Assert.Equal(["build", "--file", "Dockerfile", "--tag", "x", "--target", "runtime", "--platform", "linux/amd64", "."], arguments);
    }

    [Fact]
    public void BuildArguments_IncludesNoCacheOnlyWhenTrue()
    {
        Assert.Contains("--no-cache", new DockerBuildTask().BuildArguments(NewContext(new() { ["tag"] = "x", ["noCache"] = "true" })));
        Assert.DoesNotContain("--no-cache", new DockerBuildTask().BuildArguments(NewContext(new() { ["tag"] = "x" })));
    }

    [Fact]
    public void BuildArguments_AddsABuildArgFlagPerListedPair()
    {
        var arguments = new DockerBuildTask().BuildArguments(NewContext(new() { ["tag"] = "x" }, new() { ["buildArgs"] = ["APP_VERSION=1.2.3", "GIT_SHA=abc123"] }));

        Assert.Equal(
            ["build", "--file", "Dockerfile", "--tag", "x", "--build-arg", "APP_VERSION=1.2.3", "--build-arg", "GIT_SHA=abc123", "."],
            arguments);
    }

    [Fact]
    public void Properties_GiveTheSameArgumentsAsInputs()
    {
        var context = NewContext();
        context.Workflow.Variables["version"] = "1.2.3";
        var task = new DockerBuildTask
        {
            Dockerfile = "samples/Dockerfile",
            Context = "samples",
            Tags = ["myapp:latest", "myapp:$(version)"],
            Target = "runtime",
            Platform = "linux/amd64",
            BuildArgs = ["APP_VERSION=$(version)"],
            NoCache = true,
        };

        Assert.Equal(
            ["build", "--file", "samples/Dockerfile", "--tag", "myapp:latest", "--tag", "myapp:1.2.3", "--target", "runtime",
             "--platform", "linux/amd64", "--no-cache", "--build-arg", "APP_VERSION=1.2.3", "samples"],
            task.BuildArguments(context));
    }

    [Fact]
    public void BuildArguments_ThrowsWhenTagIsMissing()
    {
        Assert.Throws<LoomTaskException>(() => new DockerBuildTask().BuildArguments(NewContext(new())));
        Assert.Throws<LoomTaskException>(() => new DockerBuildTask { Tags = [] }.BuildArguments(NewContext()));
    }

    [Fact]
    public void BuildArguments_ThrowsForAnUnknownInput() =>
        Assert.Contains("tags", Assert.Throws<LoomTaskException>(() => new DockerBuildTask().BuildArguments(NewContext(new() { ["tags"] = "x" }))).Message);

    private static StepContext NewContext(Dictionary<string, string>? inputs = null, Dictionary<string, IReadOnlyList<string>>? lists = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "docker-build",
        Inputs = inputs ?? [],
        ListInputs = lists ?? [],
    };
}
