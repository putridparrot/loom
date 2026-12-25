namespace Loom.Core.Tests;

/// <summary>What <c>--dry-run</c> says about variables set more than once, and which value a run keeps.</summary>
public class VariableCollisionTests
{
    private const string Collisions = "Variable name collisions:";
    private const string InOrder = "Set more than once, in this order (the last value is kept):";

    [Fact]
    public async Task TargetsWithNoOrder_ThatSetTheSameNames_Collide()
    {
        var output = await DryRunAsync(new Workflow("test")
            .Target("api", t => t.Step("Version", new VersionTask()))
            .Target("web", t => t.Step("Version", new VersionTask()))
            .Target("all", t => t.DependsOn("api", "web")), "--target", "all");

        Assert.Contains(Collisions, output);
        Assert.Contains("  build_version, build_tag: set by [api] Version and [web] Version, which can run at the same time or in either order, so the value kept depends on timing. Give each its own variablePrefix, or make one run after the other.", output);
        Assert.DoesNotContain(InOrder, output);
        Assert.Contains("No problems found.", output);
    }

    [Fact]
    public async Task DifferentPrefixes_DoNotCollide()
    {
        var output = await DryRunAsync(new Workflow("test")
            .Target("api", t => t.Step("Version", new VersionTask { VariablePrefix = "api_" }))
            .Target("web", t => t.Step("Version", new VersionTask { VariablePrefix = "web_" }))
            .Target("all", t => t.DependsOn("api", "web")), "--target", "all");

        AssertNothingReported(output);
    }

    [Fact]
    public async Task TargetsInDifferentWaves_CollideUnlessOneWaitsForTheOther()
    {
        // "late" is in the second wave, but only waits for "first", so it can still overlap with "other".
        var output = await DryRunAsync(new Workflow("test")
            .Target("first", t => t.Step("First", new RecordingTask("r")))
            .Target("other", t => t.Step("Other", new CaptureTask { As = "x" }))
            .Target("late", t => t.DependsOn("first").Step("Late", new CaptureTask { As = "X" }))
            .Target("all", t => t.DependsOn("late", "other")), "--target", "all");

        Assert.Contains("set by [other] Other and [late] Late, which can run at the same time", output);
        Assert.Contains("Have each set its own name, or make one run after the other.", output);
    }

    [Fact]
    public async Task ATargetThatWaitsThroughAnother_IsOnlyListed()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.Step("A", new CaptureTask { As = "x" }))
            .Target("b", t => t.DependsOn("a").Step("B", new RecordingTask("r")))
            .Target("c", t => t.DependsOn("b").Step("C", new CaptureTask { As = "x" }));

        var output = await DryRunAsync(workflow, "--target", "c");
        Assert.Contains($"{InOrder}\n  x: [a] A, then [c] C\n", output);
        Assert.DoesNotContain(Collisions, output);

        // Without "b", nothing makes "c" wait for "a".
        Assert.Contains(Collisions, await DryRunAsync(workflow, "--target", "a", "--target", "c", "--no-deps"));
    }

    [Fact]
    public async Task StepsInOneTarget_CollideOnlyWhenParallel()
    {
        var sequential = await DryRunAsync(new Workflow("test")
            .Target("build", t => t.Step("One", new CaptureTask { As = "x" }).Step("Two", new CaptureTask { As = "x" })), "--target", "build");
        var parallel = await DryRunAsync(new Workflow("test")
            .Target("build", t => t.Parallel().ForEach(["One", "Two", "Three"], item => item, _ => new CaptureTask { As = "x" })), "--target", "build");

        Assert.Contains($"{InOrder}\n  x: [build] One, then [build] Two\n", sequential);
        Assert.DoesNotContain(Collisions, sequential);
        Assert.Contains("x: set by [build] One and [build] Two and [build] Three, which", parallel);
        Assert.DoesNotContain(InOrder, parallel);
    }

    [Fact]
    public async Task FinallySteps_RunAfterTheirTarget_ButNotAfterOthers()
    {
        var output = await DryRunAsync(new Workflow("test")
            .Target("a", t => t.Parallel().Step("A", new CaptureTask { As = "own" }).Finally(f => f.Step("Tidy", new CaptureTask { As = "own" }).Step("Shared", new CaptureTask { As = "shared" })))
            .Target("b", t => t.Step("B", new CaptureTask { As = "shared" }))
            .Target("all", t => t.DependsOn("a", "b"))
            .Finally(f => f.Step("Report", new CaptureTask { As = "own" })), "--target", "all");

        Assert.Contains("own: [a] A, then [a] (finally) Tidy, then (finally) Report", output);
        Assert.Contains("shared: set by [a] (finally) Shared and [b] B, which", output);
    }

    [Fact]
    public async Task ReplacingADeclaredVariableOrParameter_IsReported_UnlessSetIsGiven()
    {
        var workflow = new Workflow("test")
            .WithVariable("build_version", "1.0.0")
            .WithParameter("url", defaultValue: "http://a")
            .Step("Version", new VersionTask())
            .Step("Deploy", new CaptureTask { As = "URL" });

        var output = await DryRunAsync(workflow);

        Assert.Contains("  [default] Version replaces the workflow's variable build_version. Set its variablePrefix, or rename the variable.", output);
        Assert.Contains("  [default] Deploy replaces the workflow's parameter URL. Have it set another name, or rename the parameter.", output);
        AssertNothingReported(await DryRunAsync(workflow, "--set", "build_version=2", "--set", "url=http://b"));
    }

    [Fact]
    public async Task ADeclaredSecretWithoutAValue_IsNotReplaced()
    {
        AssertNothingReported(await DryRunAsync(new Workflow("test").WithSecret("token").Step("Fetch", new CaptureTask { As = "token" })));
    }

    [Fact]
    public async Task SetVariable_AndSetSecret_KeepAValueGivenWithSet()
    {
        var workflow = new Workflow("test")
            .Step("Set", context =>
            {
                context.Workflow.SetVariable("free", "from-step");
                context.Workflow.SetVariable("GIVEN", "from-step");
                context.Workflow.SetSecret("token", "fetched-token");
            })
            .Step("Check", context =>
            {
                Assert.Equal("from-step", context.Workflow.Variables["free"]);
                Assert.Equal("from-set", context.Workflow.Variables["given"]);
                Assert.Equal("given-token", context.Workflow.Variables["token"]);
                Console.WriteLine("checked");
            })
            .Step("Echo $(token)", new RecordingTask("echo"));

        var exitCode = -1;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(["--set", "given=from-set", "--set", "token=given-token"]));

        Assert.Equal(0, exitCode);
        Assert.Contains("checked", output);
        Assert.DoesNotContain("given-token", output);
    }

    private static void AssertNothingReported(string output)
    {
        Assert.DoesNotContain(Collisions, output);
        Assert.DoesNotContain(InOrder, output);
    }

    /// <summary>The dry run's output. Collisions never fail it.</summary>
    private static async Task<string> DryRunAsync(Workflow workflow, params string[] arguments)
    {
        var exitCode = -1;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(["--dry-run", .. arguments]));
        Assert.Equal(0, exitCode);
        return output.ReplaceLineEndings("\n");
    }

    private sealed class VersionTask : ITask, ISetsVariables
    {
        public string Name => "version";

        public InputString VariablePrefix { get; init; }

        public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
        {
            var prefix = VariablePrefix.IsSet ? VariablePrefix.Template : "build_";
            return [prefix + "version", prefix + "tag"];
        }

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class CaptureTask : ITask, ISetsVariables
    {
        public string Name => "capture";

        public InputString As { get; init; }

        public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs) => [As.Template!];

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
