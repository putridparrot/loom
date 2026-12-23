using Loom.Core;
using Loom.Testing;

namespace Loom.Tasks.Azure.Tests;

public class AcrLoginTaskTests
{
    private const string TokenJson = """{ "accessToken": "acr-token-value", "loginServer": "myregistry.azurecr.io" }""";

    [Theory]
    [InlineData("myregistry")]
    [InlineData("myregistry.azurecr.io")]
    public async Task GetsATokenFromAz_AndLogsDockerInWithItOnStandardInput(string registry)
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", output: TokenJson);

        await harness.RunAsync(new AcrLoginTask { Registry = registry });

        var az = harness.Processes.Requests[0];
        Assert.Equal("az", az.FileName);
        Assert.Equal(["acr", "login", "--name", "myregistry", "--expose-token", "--output", "json"], az.Arguments);
        Assert.False(az.Options.LogStandardOutput);

        var docker = harness.Processes.Requests[1];
        Assert.Equal("docker", docker.FileName);
        Assert.Equal(["login", "myregistry.azurecr.io", "--username", AcrLoginTask.TokenUser, "--password-stdin"], docker.Arguments);
        Assert.Equal("acr-token-value", docker.Options.StandardInput);

        Assert.DoesNotContain(harness.Logger.Messages, m => m.Contains("acr-token-value"));
        Assert.Contains(harness.Logger.Messages, m => m.Contains("Logged Docker in to myregistry.azurecr.io."));
    }

    [Fact]
    public async Task AzFailure_IsReportedWithWhatAzSaid()
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", exitCode: 1, error: "ERROR: Please run 'az login' to setup account.");

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new AcrLoginTask { Registry = "myregistry" }));

        Assert.Contains("'az acr login' exited with code 1: ERROR: Please run 'az login'", error.Message);
        Assert.Single(harness.Processes.Requests);
    }

    [Theory]
    [InlineData("not json acr-token-value")]
    [InlineData("""{ "accessToken": "acr-token-value" }""")]
    [InlineData("""{ "loginServer": "myregistry.azurecr.io" }""")]
    public async Task UnexpectedAzOutput_FailsWithoutQuotingIt(string output)
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", output: output);

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new AcrLoginTask { Registry = "myregistry" }));

        Assert.Contains("didn't give an accessToken and loginServer", error.Message);
        Assert.DoesNotContain("acr-token-value", error.Message);
    }

    [Fact]
    public async Task DockerFailure_FailsTheStep()
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", output: TokenJson).RespondToProgram("docker", exitCode: 1);

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new AcrLoginTask { Registry = "myregistry" }));

        Assert.Contains("'docker login' exited with code 1", error.Message);
    }

    [Fact]
    public async Task EnvironmentVariables_AreSetForAzAndDocker()
    {
        var harness = new TaskHarness();
        harness.Processes.RespondToProgram("az", output: TokenJson);

        await harness.RunAsync(new AcrLoginTask { Registry = "myregistry", EnvironmentVariables = ["DOCKER_CONFIG=/tmp/docker"] });

        Assert.All(harness.Processes.Requests, request => Assert.Equal("/tmp/docker", request.Options.EnvironmentVariables!["DOCKER_CONFIG"]));
    }
}
