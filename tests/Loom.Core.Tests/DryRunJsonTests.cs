using System.Text.Json;

namespace Loom.Core.Tests;

/// <summary><c>--dry-run --json</c>: the plan for editors and other tools.</summary>
public class DryRunJsonTests
{
    [Fact]
    public async Task HasTheTargets_TheirSteps_AndWhatEachSets()
    {
        var (exitCode, plan) = await DryRunAsync(new Workflow("shop")
            .Target("build", t => t
                .Step("Version", new StampTask())
                .Step("Inline", _ => { })
                .Step("Push $(stamp)", new RecordingTask("push"), retries: 2, timeout: TimeSpan.FromMinutes(1), when: _ => true, continueOnError: true)
                .Finally(f => f.Step("Tidy", new RecordingTask("tidy"))))
            .Target("test", t => t.DependsOn("build").Parallel().Step("Test", new RecordingTask("test")))
            .Finally(f => f.Step("Report", new StampTask())), "--target", "test");

        Assert.Equal(0, exitCode);
        Assert.Equal(1, plan.GetProperty("version").GetInt32());
        Assert.Equal("shop", plan.GetProperty("workflow").GetString());
        Assert.True(plan.GetProperty("ok").GetBoolean());
        Assert.Equal(["test"], Strings(plan.GetProperty("requested")));

        var targets = plan.GetProperty("targets").EnumerateArray().ToList();
        Assert.Equal(["build", "test"], targets.Select(target => target.GetProperty("name").GetString()));
        Assert.Equal([1, 2], targets.Select(target => target.GetProperty("wave").GetInt32()));
        Assert.Equal(["build"], Strings(targets[1].GetProperty("dependsOn")));
        Assert.True(targets[1].GetProperty("parallelSteps").GetBoolean());

        var steps = targets[0].GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal(["stamp", null, "push"], steps.Select(step => step.GetProperty("task").GetString()));
        Assert.Equal(["stamp"], Strings(steps[0].GetProperty("sets")));
        Assert.Equal("Push $(stamp)", steps[2].GetProperty("name").GetString());
        Assert.Equal(2, steps[2].GetProperty("retries").GetInt32());
        Assert.Equal(60, steps[2].GetProperty("timeoutSeconds").GetDouble());
        Assert.True(steps[2].GetProperty("conditional").GetBoolean());
        Assert.True(steps[2].GetProperty("continueOnError").GetBoolean());
        Assert.Equal("Tidy", targets[0].GetProperty("finally")[0].GetProperty("name").GetString());
        Assert.Equal("Report", plan.GetProperty("finally")[0].GetProperty("name").GetString());
        Assert.StartsWith("stamp: ", Assert.Single(Strings(plan.GetProperty("setInOrder"))));
    }

    [Fact]
    public async Task ASkippedTarget_StillHasItsSteps()
    {
        var (_, plan) = await DryRunAsync(new Workflow("test").Target("deploy", t => t.When(_ => false).Step("Version", new StampTask())));

        var target = plan.GetProperty("targets")[0];
        Assert.Equal("conditionNotMet", target.GetProperty("status").GetString());
        Assert.Equal(["stamp"], Strings(target.GetProperty("steps")[0].GetProperty("sets")));
    }

    [Fact]
    public async Task AConditionThatThrows_IsReported()
    {
        var (_, plan) = await DryRunAsync(new Workflow("test").Target("deploy", t => t.When(_ => throw new InvalidOperationException("no such variable")).Step("Go", new RecordingTask("go"))));

        var target = plan.GetProperty("targets")[0];
        Assert.Equal("runs", target.GetProperty("status").GetString());
        Assert.Equal("no such variable", target.GetProperty("conditionError").GetString());
    }

    [Fact]
    public async Task AMissingParameter_IsAProblem_NotTheEndOfThePlan()
    {
        // The variable uses the parameter, so it can't be worked out either.
        var workflow = new Workflow("test")
            .WithParameter("registry", "where images go")
            .WithVariable("image", "$(registry)/app")
            .Step("Push $(image)", new StampTask());

        var (exitCode, plan) = await DryRunAsync(workflow);

        Assert.Equal(1, exitCode);
        Assert.False(plan.GetProperty("ok").GetBoolean());
        var problem = Assert.Single(plan.GetProperty("problems").EnumerateArray());
        Assert.Equal("parameter registry", problem.GetProperty("location").GetString());
        Assert.Equal("missing a value - where images go", problem.GetProperty("message").GetString());
        Assert.Equal("Push $(registry)/app", plan.GetProperty("targets")[0].GetProperty("steps")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task ProblemsUnknownsAndCollisions_AreListed()
    {
        var (exitCode, plan) = await DryRunAsync(new Workflow("test")
            .Target("a", t => t.Step("A", new StampTask()).Step("Uses $(nothing)", new RecordingTask("r")))
            .Target("b", t => t.Step("B", new StampTask()).Step("Inline", _ => { }).Step("Uses $(maybe)", new RecordingTask("r")))
            .Target("all", t => t.DependsOn("a", "b")), "--target", "all");

        Assert.Equal(1, exitCode);
        Assert.Contains("$(nothing) isn't defined", Assert.Single(plan.GetProperty("problems").EnumerateArray()).GetProperty("message").GetString());
        Assert.Equal("[b] Uses $(maybe)", Assert.Single(plan.GetProperty("unknownUntilRun").EnumerateArray()).GetProperty("location").GetString());
        Assert.StartsWith("stamp: set by [a] A and [b] B", Assert.Single(Strings(plan.GetProperty("collisions"))));
    }

    [Fact]
    public async Task Secrets_AreRedacted()
    {
        var output = await OutputAsync(new Workflow("test").WithSecret("token", "s3cr3t-value").Step("Push with $(token)", new RecordingTask("push")));

        Assert.Contains("Push with ***", output);
        Assert.DoesNotContain("s3cr3t-value", output);
    }

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString()!)];

    private static async Task<(int ExitCode, JsonElement Plan)> DryRunAsync(Workflow workflow, params string[] arguments)
    {
        var exitCode = -1;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(["--dry-run", "--json", .. arguments]));
        using var document = JsonDocument.Parse(output);
        return (exitCode, document.RootElement.Clone());
    }

    private static Task<string> OutputAsync(Workflow workflow) => ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--dry-run", "--json"]));

    private sealed class StampTask : ITask, ISetsVariables
    {
        public string Name => "stamp";

        public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs) => ["stamp"];

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
