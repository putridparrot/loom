using Loom.Core;
using Loom.Testing;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Tests;

public class DockerBuildSecretsTests
{
    private const string Token = "tok,en-with=commas-123";

    [Fact]
    public async Task EnvAndSrcSecrets_PassStraightToDocker()
    {
        var harness = new TaskHarness().WithInput("tag", "app:1").WithInput("secrets", ["id=nuget,env=NUGET_TOKEN", "id=npmrc,src=.npmrc"]);

        await harness.RunAsync(new DockerBuildTask());

        var request = harness.Processes.Single;
        Assert.Equal(
            ["build", "--file", "Dockerfile", "--tag", "app:1", "--secret", "id=nuget,env=NUGET_TOKEN", "--secret", "id=npmrc,src=.npmrc", "."],
            request.Arguments);
        Assert.Null(request.Options.EnvironmentVariables);
    }

    [Fact]
    public async Task AValueSecret_ReachesDockerThroughAnEnvironmentVariableOnly()
    {
        var harness = new TaskHarness()
            .WithSecret("nuget_token", Token)
            .WithInput("tag", "app:1")
            .WithInput("secrets", ["id=nuget-feed,value=$(nuget_token)"]);

        await harness.RunAsync(new DockerBuildTask());

        var request = harness.Processes.Single;
        Assert.Contains("id=nuget-feed,env=LOOM_SECRET_NUGET_FEED", request.Arguments);
        Assert.Equal(Token, request.Options.EnvironmentVariables!["LOOM_SECRET_NUGET_FEED"]);
        Assert.DoesNotContain(Token, harness.Processes.CommandLines.Single());
        Assert.DoesNotContain(Token, harness.Logger.Text);
    }

    [Fact]
    public async Task SecretsAndEnvironmentVariables_AreSetTogether()
    {
        var harness = new TaskHarness()
            .WithInput("tag", "app:1")
            .WithInput("environmentVariables", ["DOCKER_BUILDKIT=1"])
            .WithInput("secrets", ["id=a,value=one1", "id=b,env=B"]);

        await harness.RunAsync(new DockerBuildTask());

        var environment = harness.Processes.Single.Options.EnvironmentVariables!;
        Assert.Equal("1", environment["DOCKER_BUILDKIT"]);
        Assert.Equal("one1", environment["LOOM_SECRET_A"]);
        Assert.Equal(2, environment.Count);
    }

    [Fact]
    public void TheSecretsProperty_GivesTheSameArgumentsAsTheInput()
    {
        var fromProperty = new DockerBuildTask { Tags = ["app:1"], Secrets = ["id=nuget,env=NUGET_TOKEN"] }
            .BuildArguments(new TaskHarness().CreateContext());
        var fromInput = new DockerBuildTask()
            .BuildArguments(new TaskHarness().WithInput("tag", "app:1").WithInput("secrets", ["id=nuget,env=NUGET_TOKEN"]).CreateContext());

        Assert.Equal(fromInput, fromProperty);
    }

    [Theory]
    [InlineData("env=NUGET_TOKEN", "has no id")]
    [InlineData("id=,env=X", "has no id")]
    [InlineData("nuget", "isn't a list of key=value fields")]
    [InlineData("value=" + Token, "give the id first")]
    [InlineData("id=nuget,env=X,value=" + Token, "value= takes only an id")]
    [InlineData("id=nuget,value=", "has an empty value")]
    public async Task ABadSecret_IsAnErrorThatNeverQuotesTheValue(string secret, string expected)
    {
        var harness = new TaskHarness("Build image").WithInput("tag", "app:1").WithInput("secrets", [secret]);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new DockerBuildTask()));

        Assert.StartsWith("Step 'Build image': secret ", ex.Message);
        Assert.Contains(expected, ex.Message);
        Assert.DoesNotContain(Token, ex.Message);
        Assert.Empty(harness.Processes.Requests);
    }

    [Theory]
    [InlineData("id=nuget,env=A", "id=NUGET,src=b", "more than once")]
    [InlineData("id=my.feed,value=one1", "id=my-feed,value=two2", "LOOM_SECRET_MY_FEED")]
    public async Task SecretsThatClash_AreAnError(string first, string second, string expected)
    {
        var harness = new TaskHarness().WithInput("tag", "app:1").WithInput("secrets", [first, second]);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new DockerBuildTask()));

        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task ABuildArgHoldingASecret_IsWarnedAbout()
    {
        var harness = new TaskHarness()
            .WithSecret("nuget_token", Token)
            .WithInput("tag", "app:1")
            .WithInput("buildArgs", ["VERSION=1.2", "NUGET_TOKEN=$(nuget_token)"]);

        await harness.RunAsync(new DockerBuildTask());

        var warning = Assert.Single(harness.Logger.MessagesAt(LogLevel.Warning));
        Assert.Contains("Build argument 'NUGET_TOKEN' holds a secret", warning);
        Assert.DoesNotContain(Token, harness.Logger.Text);
    }

    [Fact]
    public async Task BuildArgsWithoutSecrets_AreNotWarnedAbout()
    {
        var harness = new TaskHarness()
            .WithSecret("nuget_token", Token)
            .WithVariable("version", "1.2")
            .WithInput("tag", "app:1")
            .WithInput("buildArgs", ["VERSION=$(version)"]);

        await harness.RunAsync(new DockerBuildTask());

        Assert.Empty(harness.Logger.MessagesAt(LogLevel.Warning));
    }
}
