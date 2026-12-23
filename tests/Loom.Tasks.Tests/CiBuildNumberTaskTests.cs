using Loom.Core;
using Loom.Testing;

namespace Loom.Tasks.Tests;

public class CiBuildNumberTaskTests
{
    [Fact]
    public async Task OutsideCi_SaysTheNumberWasNotSet()
    {
        var harness = new TaskHarness().WithVariable("build_version", "1.2.3-alpha.4");

        await harness.RunAsync(new CiBuildNumberTask { Number = "$(build_version)" });

        Assert.Contains(harness.Logger.Messages, m => m.Contains("Build number not set to 1.2.3-alpha.4: not running in Azure Pipelines"));
    }

    [Fact]
    public async Task InAzurePipelines_SetsTheNumber()
    {
        var logger = new RecordingLogger();
        var workflow = new Workflow("test").Step("Number", new CiBuildNumberTask { Number = "1.2.3+build.7" });

        Assert.Equal(0, await workflow.RunAsync(new RunArguments { Ci = CiSystem.AzurePipelines }, logger));

        Assert.Contains(logger.Messages, m => m.Contains("Set the build number to 1.2.3+build.7."));
    }

    [Fact]
    public async Task InGitHubActions_ExplainsThereIsNoBuildNumber()
    {
        var logger = new RecordingLogger();
        var workflow = new Workflow("test").Step("Number", new CiBuildNumberTask { Number = "1.2.3" });

        Assert.Equal(0, await workflow.RunAsync(new RunArguments { Ci = CiSystem.GitHubActions }, logger));

        Assert.Contains(logger.Messages, m => m.Contains("GitHub Actions has no build number"));
    }

    [Fact]
    public async Task Number_IsRequired()
    {
        var error = await Assert.ThrowsAsync<LoomTaskException>(() => new TaskHarness().RunAsync(new CiBuildNumberTask()));

        Assert.Contains("number", error.Message);
    }

    [Theory]
    [InlineData("release/1.2.3", "contains '/'")]
    [InlineData("1.2.3:4", "contains ':'")]
    [InlineData("build@1", "contains '@'")]
    [InlineData("1.2.3.", "can't end with '.'")]
    public async Task Number_MustBeAValidAzurePipelinesBuildNumber(string number, string expected)
    {
        var error = await Assert.ThrowsAsync<LoomTaskException>(() => new TaskHarness().RunAsync(new CiBuildNumberTask { Number = number }));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Check_LimitsLengthAndLines()
    {
        Assert.Null(CiBuildNumberTask.Check(new string('1', 255)));
        Assert.Contains("the most is 255", CiBuildNumberTask.Check(new string('1', 256)));
        Assert.Contains("one line", CiBuildNumberTask.Check("1\n2"));
        Assert.Null(CiBuildNumberTask.Check("MyApp_1.2.3-rc.1+sha.abc123 (main)"));
    }
}
