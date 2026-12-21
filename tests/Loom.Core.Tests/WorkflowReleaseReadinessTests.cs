using System.Text.Json;

namespace Loom.Core.Tests;

/// <summary>Literal <c>$$(name)</c>, variables that use other variables, and step conditions and allowed failures.</summary>
public class WorkflowReleaseReadinessTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-release-tests-").FullName;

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

    // ---- $$(name) ----

    [Fact]
    public void Expand_KeepsAnEscapedTokenAsText()
    {
        var variables = new Dictionary<string, string> { ["Configuration"] = "Release" };

        Assert.Equal("-p:OutDir=$(Configuration)/x Release", VariableExpander.Expand("-p:OutDir=$$(Configuration)/x $(Configuration)", variables));
        Assert.Equal("$(undefined)", VariableExpander.Expand("$$(undefined)", variables));
    }

    [Fact]
    public void Expand_SuggestsTheEscapeForAnUndefinedVariable() =>
        Assert.Contains("$$(OutDir)", Assert.Throws<LoomException>(() => VariableExpander.Expand("$(OutDir)", new Dictionary<string, string>())).Message);

    [Fact]
    public async Task AStepInputCanPassATokenThroughToATool()
    {
        string? seen = null;
        var workflow = new Workflow("test")
            .WithVariable("configuration", "Release")
            .Step("build", new DelegateTask("build", (ctx, _) =>
            {
                seen = ctx.Inputs["arguments"];
                return Task.CompletedTask;
            }), s => s.Input("arguments", "-c $(configuration) -p:Out=$$(OutDir)"));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.Equal("-c Release -p:Out=$(OutDir)", seen);
    }

    // ---- Variables that use other variables ----

    [Fact]
    public async Task AVariableCanUseOthersInAnyOrder()
    {
        var variables = await RunAndReadVariables(new Workflow("test")
            .WithVariable("image", "$(registry)/app:$(tag)")
            .WithVariable("registry", "$(host):5000")
            .WithVariable("host", "localhost")
            .WithParameter("tag", defaultValue: "dev-$(host)"));

        Assert.Equal("localhost:5000/app:dev-localhost", variables["image"]);
    }

    [Fact]
    public async Task AValueFromTheCommandLineIsUsedAsItIs()
    {
        var variables = await RunAndReadVariables(
            new Workflow("test").WithVariable("host", "localhost").WithVariable("url", "http://$(host)/"),
            "--set", "host=$(not_expanded)");

        Assert.Equal("$(not_expanded)", variables["host"]);
        Assert.Equal("http://$(not_expanded)/", variables["url"]);
    }

    [Fact]
    public async Task AnEscapedTokenInAVariableStaysText()
    {
        var variables = await RunAndReadVariables(new Workflow("test").WithVariable("msbuild", "-p:Out=$$(OutDir)"));

        Assert.Equal("-p:Out=$(OutDir)", variables["msbuild"]);
    }

    [Fact]
    public async Task ASecretUsedByAVariableIsStillRedacted()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .WithSecret("password", "hunter2")
            .WithVariable("connection", "Server=db;Password=$(password)")
            .Step("connect", ctx => ctx.Workflow.Logger.LogInformationText(ctx.Workflow.Variables["connection"]));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));
        Assert.Contains("Server=db;Password=***", logger.Messages);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("hunter2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALoopFailsBeforeAnythingRuns()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .WithVariable("a", "$(b)")
            .WithVariable("b", "x$(a)")
            .Step("never", _ => ran = true);

        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger())));

        Assert.False(ran);
        Assert.Contains("loop: a -> b -> a", output);
    }

    [Fact]
    public async Task AnUndefinedReferenceFailsBeforeAnythingRuns()
    {
        var workflow = new Workflow("test").WithVariable("tag", "$(git_version)").Step("never", _ => { });

        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger())));

        Assert.Contains("'tag' refers to $(git_version), which isn't defined when the run starts", output);
    }

    // ---- Step conditions ----

    [Fact]
    public async Task AStepIsSkippedWhenItsConditionDoesNotHold()
    {
        var ran = new List<string>();
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .WithVariable("branch", "feature")
            .Step("always", _ => ran.Add("always"))
            .Step("push", _ => ran.Add("push"), when: ctx => ctx.Variables["branch"] == "main")
            .Step("after", _ => ran.Add("after"));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));
        Assert.Equal(["always", "after"], ran);
        Assert.Contains("Skipping step 'push': condition not met.", logger.Messages);
    }

    [Fact]
    public async Task AStepConditionSeesWhatAnEarlierStepSet()
    {
        var ran = false;
        var workflow = new Workflow("test")
            .Step("decide", ctx => ctx.Workflow.Variables["changed"] = "true")
            .Step("deploy", _ => ran = true, when: ctx => ctx.Variables.TryGetValue("changed", out var value) && value == "true");

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.True(ran);
    }

    [Fact]
    public async Task AConditionThatThrowsFailsTheStep()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test").Step("x", _ => { }, when: ctx => ctx.Variables["missing"] == "x");

        Assert.Equal(2, await workflow.RunAsync(RunArguments.Parse([]), logger));
    }

    // ---- Allowed failures ----

    [Fact]
    public async Task AnAllowedFailureDoesNotFailTheTarget()
    {
        var ran = new List<string>();
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .Target("build", t => t
                .Step("upload coverage", _ => throw new LoomTaskException("service unavailable"), continueOnError: true)
                .Step("after", _ => ran.Add("after")))
            .Target("release", t => t.DependsOn("build").Step("release", _ => ran.Add("release")))
            .DefaultTarget("release");

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));
        Assert.Equal(["after", "release"], ran);
        Assert.Contains("Step 'upload coverage' failed, but is allowed to: service unavailable", logger.Messages);
        Assert.Contains("1 step(s) failed but were allowed to:", logger.Messages);
    }

    [Fact]
    public async Task AnAllowedFailureIsRetriedFirst()
    {
        var attempts = 0;
        var workflow = new Workflow("test").Step("flaky", _ =>
        {
            attempts++;
            throw new LoomTaskException("no");
        }, retries: 2, continueOnError: true);

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task TheReportShowsSkippedAndAllowedSteps()
    {
        var reportPath = Path.Combine(_root, "report.json");
        var workflow = new Workflow("test")
            .Step("skipped", _ => { }, when: _ => false)
            .Step("allowed", _ => throw new LoomTaskException("no"), continueOnError: true);

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--report", reportPath]), new CapturingLogger()));

        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
        var statuses = report.RootElement.GetProperty("steps").EnumerateArray()
            .ToDictionary(step => step.GetProperty("name").GetString()!, step => step.GetProperty("status").GetString());
        Assert.Equal("skipped-condition", statuses["skipped"]);
        Assert.Equal("failed-allowed", statuses["allowed"]);
    }

    [Fact]
    public async Task TheDryRunMarksConditionalAndAllowedSteps()
    {
        var workflow = new Workflow("test")
            .Step("maybe", _ => { }, when: _ => false)
            .Step("optional", _ => { }, continueOnError: true);

        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--dry-run"]), new CapturingLogger())));

        Assert.Contains("maybe (if its condition holds)", output);
        Assert.Contains("optional (allowed to fail)", output);
    }

    // ---- In JSON ----

    [Fact]
    public async Task Json_StepConditionsAndAllowedFailures()
    {
        var path = Path.Combine(_root, "test.loom.json");
        await File.WriteAllTextAsync(path, """
            {
              "variables": { "branch": "feature", "registry": "localhost", "image": "$(registry)/app" },
              "targets": {
                "ci": {
                  "steps": [
                    { "task": "record", "displayName": "push", "when": { "branch": { "equals": "main" } } },
                    { "task": "fail", "displayName": "optional", "continueOnError": true },
                    { "task": "record", "displayName": "$(image)", "when": { "branch": { "notEquals": "main" } } }
                  ]
                }
              }
            }
            """);

        var recorded = new List<string>();
        var registry = new TaskRegistry([
            new DelegateTask("record", (ctx, _) =>
            {
                recorded.Add(ctx.DisplayName);
                return Task.CompletedTask;
            }),
            new DelegateTask("fail", (_, _) => throw new LoomTaskException("no")),
        ]);

        var workflow = Workflow.FromProject(LoomProjectLoader.Load(path), registry);

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.Equal(["localhost/app"], recorded);
    }

    [Fact]
    public async Task Json_RejectsABadStepCondition()
    {
        var path = Path.Combine(_root, "bad.loom.json");
        await File.WriteAllTextAsync(path, """{ "steps": [ { "task": "x", "when": { "v": { "equal": "a" } } } ] }""");

        Assert.Contains("step 'x': condition on 'v' has unknown properties: equal.", Assert.Throws<LoomException>(() => LoomProjectLoader.Load(path)).Message);
    }

    private static async Task<IReadOnlyDictionary<string, string>> RunAndReadVariables(Workflow workflow, params string[] args)
    {
        Dictionary<string, string>? seen = null;
        workflow.Step("read", ctx => seen = new Dictionary<string, string>(ctx.Workflow.Variables, StringComparer.OrdinalIgnoreCase));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(args), new CapturingLogger()));
        return seen!;
    }
}

internal static class LoggerTextExtensions
{
    public static void LogInformationText(this Microsoft.Extensions.Logging.ILogger logger, string text) =>
        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(logger, "{Text}", text);
}
