namespace Loom.Core.Tests;

/// <summary>What <c>--dry-run</c> reports about the steps it would run, and its exit code.</summary>
public class WorkflowDryRunCheckTests
{
    [Fact]
    public async Task AMissingRequiredInput_IsAProblem()
    {
        var (exitCode, output) = await DryRunAsync(new Workflow("test").Step("Build", new BuildTask()));

        Assert.Equal(1, exitCode);
        Assert.Contains("[default] Build: missing required input 'project'.", output);
        Assert.Contains("Found 1 problem.", output);
    }

    [Fact]
    public async Task ARequiredInput_CanBeAPropertyOrAnInput()
    {
        var (exitCode, output) = await DryRunAsync(new Workflow("test")
            .Step("As a property", new BuildTask { Project = "a.csproj" })
            .Step("As an input", new BuildTask(), inputs => inputs.Input("project", "a.csproj"))
            .Step("As a list input", new BuildTask(), inputs => inputs.Input("PROJECT", ["a.csproj"])));

        Assert.Equal(0, exitCode);
        Assert.Contains("No problems found.", output);
    }

    [Fact]
    public async Task AnUnknownInput_AndOneSetTwice_AreProblems()
    {
        var (exitCode, output) = await DryRunAsync(new Workflow("test")
            .Step("Build", new BuildTask { Project = "a.csproj" }, inputs => inputs.Input("projct", "b.csproj").Input("project", "c.csproj")));

        Assert.Equal(1, exitCode);
        Assert.Contains("unknown input(s): projct. Valid inputs: project, configuration.", output);
        Assert.Contains("sets 'project' both as a property and as an input; use one.", output);
    }

    [Fact]
    public async Task ATaskThatDoesNotDescribeItsInputs_AcceptsAnyInputs()
    {
        var (exitCode, _) = await DryRunAsync(new Workflow("test").Step("Anything", new RecordingTask("r"), inputs => inputs.Input("whatever", "x")));

        Assert.Equal(0, exitCode);
    }

    [Theory]
    [InlineData("display name")]
    [InlineData("property")]
    [InlineData("input")]
    [InlineData("list input")]
    public async Task AnUndefinedVariable_IsAProblemWherever_ItIsUsed(string where)
    {
        var workflow = where switch
        {
            "display name" => new Workflow("test").Step("Build $(version)", new BuildTask { Project = "a.csproj" }),
            "property" => new Workflow("test").Step("Build", new BuildTask { Project = "$(version).csproj" }),
            "input" => new Workflow("test").Step("Build", new BuildTask(), inputs => inputs.Input("project", "$(version).csproj")),
            _ => new Workflow("test").Step("Build", new BuildTask(), inputs => inputs.Input("project", ["a", "$(version)"])),
        };

        var (exitCode, output) = await DryRunAsync(workflow);

        Assert.Equal(1, exitCode);
        Assert.Contains("$(version) isn't defined", output);
    }

    [Fact]
    public async Task AVariable_IsDefinedByTheWorkflow_AParameter_OrSet()
    {
        var workflow = new Workflow("test")
            .WithVariable("configuration", "Release")
            .WithParameter("version", defaultValue: "1.0.0")
            .Step("Build $(configuration) $(version) $(extra)", new BuildTask { Project = "a.csproj" });

        var (exitCode, output) = await DryRunAsync(workflow, "--set", "extra=x");

        Assert.Equal(0, exitCode);
        Assert.Contains("No problems found.", output);
    }

    [Fact]
    public async Task AVariableAnEarlierStepSets_IsDefined_ButNotBeforeThatStep()
    {
        var workflow = new Workflow("test")
            .Step("Too soon", new BuildTask { Project = "$(stamp)" })
            .Step("Stamp", new StampTask())
            .Step("After", new BuildTask { Project = "$(stamp)" });

        var (exitCode, output) = await DryRunAsync(workflow);

        Assert.Equal(1, exitCode);
        Assert.Contains("[default] Too soon: $(stamp) isn't defined", output);
        Assert.DoesNotContain("After:", output);
    }

    [Fact]
    public async Task AVariableOnlyAnInlineStepCouldSet_IsUnknownUntilRun_NotAProblem()
    {
        var workflow = new Workflow("test")
            .Step("Compute", ctx => ctx.Workflow.Variables["computed"] = "x")
            .Step("Use", new BuildTask { Project = "$(computed)" });

        var (exitCode, output) = await DryRunAsync(workflow);

        Assert.Equal(0, exitCode);
        Assert.Contains("Unknown until run:", output);
        Assert.Contains("[default] Use: $(computed) is unknown until run: nothing defines it, but the inline step 'Compute' runs first and may set it.", output);
        Assert.Contains("No problems found.", output);
    }

    [Fact]
    public async Task EscapedText_IsNotAVariable()
    {
        var (exitCode, _) = await DryRunAsync(new Workflow("test").Step("Build", new BuildTask { Project = "$$(MSBuildProjectName)" }));

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task FinallySteps_AreChecked()
    {
        var workflow = new Workflow("test")
            .Target("build", t => t.Step("Build", new BuildTask { Project = "a" }).Finally(f => f.Step("Tidy", new BuildTask())))
            .Finally(f => f.Step("Report", new BuildTask()));

        var (exitCode, output) = await DryRunAsync(workflow);

        Assert.Equal(1, exitCode);
        Assert.Contains("[build] (finally) Tidy: missing required input 'project'.", output);
        Assert.Contains("(finally) Report: missing required input 'project'.", output);
        Assert.Contains("Found 2 problems.", output);
    }

    [Fact]
    public async Task OnlyTheStepsThatWouldRun_AreChecked()
    {
        var workflow = new Workflow("test")
            .Target("build", t => t.Step("Broken", new BuildTask()).Step("Fine", new BuildTask { Project = "a" }))
            .Target("other", t => t.Step("Also broken", new BuildTask()))
            .DefaultTarget("build");

        var (exitCode, output) = await DryRunAsync(workflow, "--step", "Fine");

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("Broken", output);
    }

    [Fact]
    public async Task AProblemMessage_RedactsSecrets()
    {
        var workflow = new Workflow("test")
            .WithSecret("token", "s3cr3t-value")
            .Step("Push with s3cr3t-value", new BuildTask());

        var (_, output) = await DryRunAsync(workflow);

        Assert.DoesNotContain("s3cr3t-value", output);
    }

    [Fact]
    public async Task TheVariablesAStepSets_AreListedUnderIt()
    {
        var workflow = new Workflow("test")
            .WithVariable("app", "api")
            .Target("build", t => t
                .Step("Stamp", new StampTask())
                .Step("Build", new BuildTask { Project = "a" })
                .Step("Named", new CaptureTask(), inputs => inputs.Input("As", "$(app)_url"))
                .Finally(f => f.Step("Tidy", new StampTask())))
            .Finally(f => f.Step("Report", new StampTask()));

        var (exitCode, output) = await DryRunAsync(workflow);

        Assert.Equal(0, exitCode);
        var lines = output.ReplaceLineEndings("\n");
        Assert.Contains("  [build] Stamp\n      sets stamp\n  [build] Build\n  [build] Named\n      sets api_url, api_url_status\n", lines);
        Assert.Contains("  [build] (finally) Tidy\n      sets stamp\n", lines);
        Assert.Contains("  Report\n      sets stamp\n", lines);
    }

    [Fact]
    public async Task AStepThatSetsNothing_OrIsInline_ListsNoVariables()
    {
        var workflow = new Workflow("test")
            .Step("Inline", ctx => ctx.Workflow.Variables["computed"] = "x")
            .Step("Capture nothing", new CaptureTask());

        var (_, output) = await DryRunAsync(workflow);

        Assert.DoesNotContain("sets", output);
    }

    [Fact]
    public async Task AVariableName_RedactsSecrets()
    {
        var workflow = new Workflow("test")
            .WithSecret("token", "s3cr3t-value")
            .Step("Capture", new CaptureTask(), inputs => inputs.Input("as", "$(token)"));

        var (_, output) = await DryRunAsync(workflow);

        Assert.Contains("      sets ", output);
        Assert.DoesNotContain("s3cr3t-value", output);
    }

    private static async Task<(int ExitCode, string Output)> DryRunAsync(Workflow workflow, params string[] arguments)
    {
        var exitCode = 0;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(["--dry-run", .. arguments]));
        return (exitCode, output);
    }

    private sealed class BuildTask : ITask
    {
        public string Name => "build";

        [TaskInput(Required = true)]
        public InputString Project { get; init; }

        public InputString Configuration { get; init; }

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Sets two variables named by its <c>as</c> input, or none without it.</summary>
    private sealed class CaptureTask : ITask, ISetsVariables
    {
        public string Name => "capture";

        public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs) =>
            inputs.GetValueOrDefault("as") is { } name ? [name, $"{name}_status", name] : [];

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class StampTask : ITask, ISetsVariables
    {
        public string Name => "stamp";

        public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs) => ["stamp"];

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
        {
            context.Workflow.Variables["stamp"] = "now";
            return Task.CompletedTask;
        }
    }
}
