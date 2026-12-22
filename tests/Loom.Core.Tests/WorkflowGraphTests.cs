namespace Loom.Core.Tests;

public class WorkflowGraphTests
{
    private static Workflow Sample() => new Workflow("test")
        .Target("build", t => t.Description("Build it").Step("Build", _ => { }))
        .Target("test", t => t.DependsOn("build").Step("Test", _ => { }))
        .Target("pack", t => t.DependsOn("test").Step("Pack", _ => { }))
        .Target("docs", t => t.Step("Docs", _ => { }))
        .DefaultTarget("test");

    [Fact]
    public async Task Graph_ShowsEveryTarget_WithArrowsInRunOrder_AndMarksTheDefault()
    {
        var (exitCode, output) = await RunAsync(Sample(), "--graph");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            """
            flowchart LR
              t0["build<br/>Build it"]
              t1["test (default)"]
              t2["pack"]
              t3["docs"]
              t0 --> t1
              t1 --> t2
              classDef defaultTarget stroke-width:3px
              class t1 defaultTarget

            """.ReplaceLineEndings("\n"),
            output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Graph_WithATarget_ShowsOnlyWhatItPullsIn()
    {
        var (_, output) = await RunAsync(Sample(), "--graph", "--target", "test");

        Assert.Contains("build", output);
        Assert.Contains("test (default)", output);
        Assert.DoesNotContain("pack", output);
        Assert.DoesNotContain("docs", output);
    }

    [Fact]
    public async Task Graph_HonoursSkip()
    {
        var (_, output) = await RunAsync(Sample(), "--graph", "--target", "pack", "--skip", "build");

        Assert.DoesNotContain("build", output);
        Assert.Contains("t0[\"test (default)\"]", output);
        Assert.Contains("t0 --> t1", output);
    }

    [Fact]
    public async Task Graph_EscapesTextMermaidWouldReadAsSyntax()
    {
        var workflow = new Workflow("test").Target("a", t => t.Description("Say \"hi\" <b>now</b> #1").Step("A", _ => { }));

        var (_, output) = await RunAsync(workflow, "--graph");

        Assert.Contains("t0[\"a (default)<br/>Say #quot;hi#quot; #lt;b#gt;now#lt;/b#gt; #35;1\"]", output);
    }

    [Fact]
    public async Task Graph_DoesNotNeedRequiredParameters_OrRunAnything()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .WithParameter("token")
            .Target("deploy", t => t.Requires("token").Step("Deploy", _ => ran = true));

        var (exitCode, _) = await RunAsync(workflow, "--graph");

        Assert.Equal(0, exitCode);
        Assert.False(ran);
    }

    [Fact]
    public async Task Graph_WithAnUnknownTarget_Fails()
    {
        var exitCode = 0;
        await ConsoleCapture.CaptureAsync(async () => exitCode = await Sample().RunAsync(["--graph", "--target", "nope"]));

        Assert.Equal(1, exitCode);
    }

    [Theory]
    [InlineData("--list")]
    [InlineData("--dry-run")]
    public void Graph_CannotBeCombinedWithListOrDryRun(string other) =>
        Assert.Throws<LoomException>(() => RunArguments.Parse(["--graph", other]));

    private static async Task<(int ExitCode, string Output)> RunAsync(Workflow workflow, params string[] arguments)
    {
        var exitCode = 0;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(arguments));
        return (exitCode, output);
    }
}
