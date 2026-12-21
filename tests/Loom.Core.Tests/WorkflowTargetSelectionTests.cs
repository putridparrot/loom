namespace Loom.Core.Tests;

/// <summary>Several targets in one run, <c>--skip</c>, <c>--no-deps</c>, and exporting variables to CI.</summary>
public class WorkflowTargetSelectionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-selection-tests-").FullName;
    private readonly List<string> _ran = [];

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // a <- c, b, d: c depends on a.
    private Workflow Targets() => new Workflow("test")
        .Target("a", t => t.Step("a", _ => Record("a")))
        .Target("b", t => t.Step("b", _ => Record("b")))
        .Target("c", t => t.DependsOn("a").Step("c", _ => Record("c")))
        .Target("d", t => t.Step("d", _ => Record("d")))
        .DefaultTarget("d");

    private void Record(string name)
    {
        lock (_ran)
        {
            _ran.Add(name);
        }
    }

    [Fact]
    public void Parse_CollectsEveryTargetAndSkip()
    {
        var options = RunArguments.Parse(["--target", "b", "--target", "c", "--skip", "a", "--no-deps"]);

        Assert.Equal(["b", "c"], options.Targets);
        Assert.Equal("b", options.Target);
        Assert.Equal(["a"], options.Skip);
        Assert.True(options.NoDependencies);
    }

    [Fact]
    public void Target_SetsASingleTarget() =>
        Assert.Equal(["x"], new RunArguments { Target = "x" }.Targets);

    [Fact]
    public async Task SeveralTargetsRunWithTheirDependencies()
    {
        Assert.Equal(0, await Targets().RunAsync(RunArguments.Parse(["--target", "b", "--target", "c"]), new CapturingLogger()));

        Assert.Equal(["a", "b", "c"], _ran.Order());
        Assert.True(_ran.IndexOf("a") < _ran.IndexOf("c"));
    }

    [Fact]
    public async Task NoDepsRunsOnlyTheRequestedTargets()
    {
        Assert.Equal(0, await Targets().RunAsync(RunArguments.Parse(["--target", "c", "--no-deps"]), new CapturingLogger()));

        Assert.Equal(["c"], _ran);
    }

    [Fact]
    public async Task NoDepsStillOrdersRequestedTargetsThatDependOnEachOther()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.Step("a", async (_, _) =>
            {
                await Task.Delay(100);
                Record("a");
            }))
            .Target("c", t => t.DependsOn("a").Step("c", _ => Record("c")));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--target", "c", "--target", "a", "--no-deps"]), new CapturingLogger()));

        Assert.Equal(["a", "c"], _ran);
    }

    [Fact]
    public async Task SkipLeavesATargetOutButRunsWhatDependsOnIt()
    {
        var logger = new CapturingLogger();

        Assert.Equal(0, await Targets().RunAsync(RunArguments.Parse(["--target", "c", "--skip", "a"]), logger));

        Assert.Equal(["c"], _ran);
        Assert.Contains("Left out with --skip: a", logger.Messages);
    }

    [Fact]
    public async Task SkipOfAnUnknownTargetFails()
    {
        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(1, await Targets().RunAsync(RunArguments.Parse(["--skip", "nope"]), new CapturingLogger())));

        Assert.Contains("Unknown target 'nope' given to --skip", output);
        Assert.Empty(_ran);
    }

    [Fact]
    public async Task TheDryRunNamesEveryTargetAndTheSkips()
    {
        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(0, await Targets().RunAsync(RunArguments.Parse(["--target", "b", "--target", "c", "--skip", "a", "--dry-run"]), new CapturingLogger())));

        Assert.Contains("Dry run for targets 'b', 'c'", output);
        Assert.Contains("Skipped with --skip: a", output);
        Assert.DoesNotContain("[a]", output);
    }

    // ---- Exporting variables to CI ----

    private static Workflow Exporting() => new Workflow("test")
        .WithSecret("token", "s3cret")
        .Step("version", ctx => ctx.Workflow.Variables["version"] = "1.2.3")
        .ExportToCi("version", "token", "never_set");

    [Fact]
    public async Task ExportToGitHubWritesStepOutputsAndMasksSecrets()
    {
        var outputFile = Path.Combine(_root, "github_output");
        Environment.SetEnvironmentVariable("GITHUB_OUTPUT", outputFile);
        try
        {
            var logger = new CapturingLogger();
            var console = await ConsoleCapture.CaptureAsync(async () =>
                Assert.Equal(0, await Exporting().RunAsync(RunArguments.Parse(["--ci", "github"]), logger)));

            var written = (await File.ReadAllTextAsync(outputFile)).Split('\n');
            Assert.Matches("^version<<loom_[0-9a-f]{32}$", written[0]);
            Assert.Equal("1.2.3", written[1]);
            Assert.Equal(written[0]["version<<".Length..], written[2]);
            Assert.Contains("::add-mask::s3cret", console);
            Assert.Contains("Not exported to CI: 'never_set' isn't set.", logger.Messages);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_OUTPUT", null);
        }
    }

    [Fact]
    public async Task ExportToAzureSetsAVariableAndAnOutputVariable()
    {
        var workflow = new Workflow("test")
            .WithSecret("token", "s3cret")
            .WithVariable("notes", "line 1\nline 2")
            .Step("noop", _ => { })
            .ExportToCi("token", "notes");

        var console = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--ci", "azure"]), new CapturingLogger())));

        Assert.Contains("##vso[task.setvariable variable=token;issecret=true]s3cret", console);
        Assert.Contains("##vso[task.setvariable variable=token;isoutput=true;issecret=true]s3cret", console);
        Assert.Contains("##vso[task.setvariable variable=notes]line 1%0Aline 2", console);
    }

    [Fact]
    public async Task OutsideCiNothingIsExported()
    {
        var console = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(0, await Exporting().RunAsync(RunArguments.Parse(["--ci", "none"]), new CapturingLogger())));

        Assert.DoesNotContain("setvariable", console);
        Assert.DoesNotContain("add-mask", console);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a;b")]
    [InlineData("a]b")]
    public void ExportToCi_RejectsAnUnsafeName(string name) =>
        Assert.Throws<LoomException>(() => new Workflow("test").ExportToCi(name));

    [Fact]
    public async Task Json_ExportToCi()
    {
        var path = Path.Combine(_root, "test.loom.json");
        await File.WriteAllTextAsync(path, """{ "variables": { "version": "2.0.0" }, "exportToCi": ["version"], "steps": [ { "task": "noop" } ] }""");
        var workflow = Workflow.FromProject(LoomProjectLoader.Load(path), new TaskRegistry([new DelegateTask("noop", (_, _) => Task.CompletedTask)]));

        var console = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--ci", "azure"]), new CapturingLogger())));

        Assert.Contains("##vso[task.setvariable variable=version]2.0.0", console);
    }
}
