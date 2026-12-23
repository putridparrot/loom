using Loom.Core;
using Loom.Testing;

namespace Loom.Tasks.Azure.Tests;

public class AcrBuildTaskTests
{
    [Theory]
    [InlineData("myregistry")]
    [InlineData("myregistry.azurecr.io")]
    public async Task RunsAzAcrBuild_WithTheRegistrysName_AndTheContextLast(string registry)
    {
        var harness = new TaskHarness();

        await harness.RunAsync(new AcrBuildTask { Registry = registry, Tags = ["app:1.2"] });

        var az = Assert.Single(harness.Processes.Requests);
        Assert.Equal("az", az.FileName);
        Assert.Equal(["acr", "build", "--registry", "myregistry", "--image", "app:1.2", "."], az.Arguments);
        Assert.Contains(harness.Logger.Messages, m => m.Contains("Built and pushed app:1.2 to myregistry."));
    }

    [Fact]
    public async Task PassesEveryOption()
    {
        var harness = new TaskHarness();

        await harness.RunAsync(new AcrBuildTask
        {
            Registry = "myregistry",
            Tags = ["app:1.2", "app:latest"],
            Dockerfile = "src/App/Dockerfile",
            Context = "src",
            Target = "runtime",
            Platform = "linux/arm64",
            BuildArgs = ["VERSION=1.2", "CONFIG=Release"],
            SecretBuildArgs = ["NUGET_TOKEN=abc123"],
            NoCache = true,
            NoPush = true,
        });

        Assert.Equal(
            [
                "acr", "build", "--registry", "myregistry",
                "--image", "app:1.2", "--image", "app:latest",
                "--file", "src/App/Dockerfile",
                "--target", "runtime",
                "--platform", "linux/arm64",
                "--build-arg", "VERSION=1.2", "--build-arg", "CONFIG=Release",
                "--secret-build-arg", "NUGET_TOKEN=abc123",
                "--no-cache", "--no-push",
                "src",
            ],
            harness.Processes.Requests[0].Arguments);
        Assert.Contains(harness.Logger.Messages, m => m.Contains("Built app:1.2, app:latest in myregistry, without pushing."));
    }

    [Fact]
    public async Task TakesItsOptionsAsInputs()
    {
        var harness = new TaskHarness()
            .WithInput("registry", "myregistry")
            .WithInput("tag", ["app:$(version)", "app:latest"])
            .WithInput("buildArgs", ["VERSION=$(version)"])
            .WithInput("noPush", "true")
            .WithVariable("version", "2.0");

        await harness.RunAsync(new AcrBuildTask());

        Assert.Equal(
            ["acr", "build", "--registry", "myregistry", "--image", "app:2.0", "--image", "app:latest", "--build-arg", "VERSION=2.0", "--no-push", "."],
            harness.Processes.Requests[0].Arguments);
    }

    [Fact]
    public async Task AnImageNamedWithTheRegistrysLoginServer_IsNamedWithinTheRegistry()
    {
        var harness = new TaskHarness();

        await harness.RunAsync(new AcrBuildTask { Registry = "myregistry", Tags = ["MyRegistry.azurecr.io/team/app:1.2", "team/app:latest"] });

        Assert.Equal(
            ["acr", "build", "--registry", "myregistry", "--image", "team/app:1.2", "--image", "team/app:latest", "."],
            harness.Processes.Requests[0].Arguments);
    }

    [Fact]
    public async Task AnImageNamedWithAnotherRegistry_IsRejected()
    {
        var harness = new TaskHarness();

        var error = await Assert.ThrowsAsync<LoomTaskException>(() =>
            harness.RunAsync(new AcrBuildTask { Registry = "myregistry", Tags = ["other.azurecr.io/app:1.2"] }));

        Assert.Contains("names the registry 'other.azurecr.io', but this builds in 'myregistry'", error.Message);
        Assert.Contains("'app:1.2'", error.Message);
        Assert.Empty(harness.Processes.Requests);
    }

    [Theory]
    [InlineData("buildArgs")]
    [InlineData("secretBuildArgs")]
    public async Task ABuildArgWithoutAValue_IsRejected_WithoutQuotingIt(string input)
    {
        var harness = new TaskHarness()
            .WithInput("registry", "myregistry")
            .WithInput("tag", "app:1")
            .WithInput(input, ["s3cr3t-without-a-name"]);

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new AcrBuildTask()));

        Assert.Contains($"every item of '{input}' must be KEY=VALUE", error.Message);
        Assert.DoesNotContain("s3cr3t", error.Message);
    }

    [Fact]
    public async Task ASecretInAPlainBuildArg_IsWarnedAbout()
    {
        var harness = new TaskHarness().WithSecret("nuget_token", "abc123secret");

        await harness.RunAsync(new AcrBuildTask { Registry = "myregistry", Tags = ["app:1"], BuildArgs = ["NUGET_TOKEN=$(nuget_token)"] });

        Assert.Contains(harness.Logger.Messages, m => m.Contains("Build argument 'NUGET_TOKEN' holds a secret") && m.Contains("secretBuildArgs"));
        Assert.DoesNotContain(harness.Logger.Messages, m => m.Contains("abc123secret"));
    }

    [Fact]
    public async Task ASecretBuildArg_IsNotWarnedAbout()
    {
        var harness = new TaskHarness().WithSecret("nuget_token", "abc123secret");

        await harness.RunAsync(new AcrBuildTask { Registry = "myregistry", Tags = ["app:1"], SecretBuildArgs = ["NUGET_TOKEN=$(nuget_token)"] });

        Assert.DoesNotContain(harness.Logger.Messages, m => m.Contains("holds a secret"));
        Assert.Equal("NUGET_TOKEN=abc123secret", harness.Processes.Requests[0].Arguments[^2]);
    }

    [Fact]
    public async Task AzFailure_FailsTheStep()
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", exitCode: 1);

        var error = await Assert.ThrowsAsync<LoomTaskException>(() =>
            harness.RunAsync(new AcrBuildTask { Registry = "myregistry", Tags = ["app:1"] }));

        Assert.Contains("'az acr build' exited with code 1", error.Message);
    }

    [Fact]
    public async Task StreamsTheBuildLog_AndSetsEnvironmentVariables()
    {
        var harness = new TaskHarness();

        await harness.RunAsync(new AcrBuildTask { Registry = "myregistry", Tags = ["app:1"], EnvironmentVariables = ["AZURE_CONFIG_DIR=/tmp/az"] });

        var options = harness.Processes.Requests[0].Options;
        Assert.True(options.LogStandardOutput);
        Assert.True(options.StandardErrorIsProgress);
        Assert.Equal("/tmp/az", options.EnvironmentVariables!["AZURE_CONFIG_DIR"]);
    }

    [Fact]
    public async Task MissingTags_AreReported()
    {
        var harness = new TaskHarness();

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new AcrBuildTask { Registry = "myregistry" }));

        Assert.Contains("missing required input 'tag'", error.Message);
    }
}
