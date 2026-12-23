using Loom.Core;
using Loom.Testing;

namespace Loom.Tasks.Tests;

public class CiBuildTagTaskTests
{
    [Fact]
    public async Task OutsideCi_SaysTheRunWasNotTagged()
    {
        var harness = new TaskHarness().WithVariable("build_version", "1.2.3");

        await harness.RunAsync(new CiBuildTagTask { Tags = ["$(build_version)", "release"] });

        Assert.Contains(harness.Logger.Messages, m => m.Contains("Run not tagged with 1.2.3, release: not running in Azure Pipelines"));
    }

    [Fact]
    public async Task InAzurePipelines_TagsTheRun_OncePerTag()
    {
        var logger = new RecordingLogger();
        var workflow = new Workflow("test").Step("Tag", new CiBuildTagTask { Tags = [" 1.2.3 ", "release", "1.2.3"] });
        var output = new StringWriter();
        var original = Console.Out;
        Console.SetOut(output);
        try
        {
            Assert.Equal(0, await workflow.RunAsync(new RunArguments { Ci = CiSystem.AzurePipelines, CiSummary = false }, logger));
        }
        finally
        {
            Console.SetOut(original);
        }

        var lines = output.ToString().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["##vso[build.addbuildtag]1.2.3", "##vso[build.addbuildtag]release"], lines.Where(line => line.Contains("addbuildtag")));
        Assert.Contains(logger.Messages, m => m.Contains("Tagged the run: 1.2.3, release."));
    }

    [Fact]
    public async Task InGitHubActions_ExplainsThereAreNoTags()
    {
        var logger = new RecordingLogger();
        var workflow = new Workflow("test").Step("Tag", new CiBuildTagTask { Tags = ["release"] });

        Assert.Equal(0, await workflow.RunAsync(new RunArguments { Ci = CiSystem.GitHubActions, CiSummary = false }, logger));

        Assert.Contains(logger.Messages, m => m.Contains("GitHub Actions has no run tags"));
    }

    [Fact]
    public async Task Tag_IsRequired()
    {
        var error = await Assert.ThrowsAsync<LoomTaskException>(() => new TaskHarness().RunAsync(new CiBuildTagTask()));

        Assert.Contains("tag", error.Message);
    }

    [Theory]
    [InlineData("  ", "can't be empty")]
    [InlineData("two\nlines", "must be one line")]
    public async Task ATag_MustBeOneNonEmptyLine(string tag, string expected)
    {
        var error = await Assert.ThrowsAsync<LoomTaskException>(() => new TaskHarness().RunAsync(new CiBuildTagTask { Tags = [tag] }));

        Assert.Contains(expected, error.Message);
    }
}
