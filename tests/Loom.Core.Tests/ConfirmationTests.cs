using System.Text.Json;

namespace Loom.Core.Tests;

/// <summary><c>.RequireConfirmation(...)</c>: a target that asks before the run starts, and fails rather than waits where nobody can answer.</summary>
public sealed class ConfirmationTests
{
    /// <summary>Answers from a script, and remembers what it was asked.</summary>
    private sealed class ScriptedPrompt(bool canAsk, params string?[] answers) : IConfirmationPrompt
    {
        private readonly Queue<string?> _answers = new(answers);

        public List<string> Questions { get; } = [];

        public bool CanAsk { get; } = canAsk;

        public string? Ask(string question)
        {
            Questions.Add(question);
            return _answers.Count > 0 ? _answers.Dequeue() : null;
        }
    }

    private sealed class Ran
    {
        public List<string> Targets { get; } = [];
    }

    /// <summary>build, then deploy (asking first) which depends on it.</summary>
    private static Workflow DeployWorkflow(Ran ran, IConfirmationPrompt prompt, string? message = null)
    {
        var workflow = new Workflow("test")
            .WithVariable("environment", "production")
            .Target("build", t => t.Step("build", _ => ran.Targets.Add("build")))
            .Target("deploy", t => t
                .DependsOn("build")
                .RequireConfirmation(message)
                .Step("deploy", _ => ran.Targets.Add("deploy")));
        workflow.ConfirmationPrompt = prompt;
        return workflow;
    }

    private static async Task<(int ExitCode, string Output, CapturingLogger Logger)> RunAsync(Workflow workflow, params string[] args)
    {
        var logger = new CapturingLogger();
        var exitCode = 0;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(RunArguments.Parse(args), logger));
        return (exitCode, output, logger);
    }

    [Theory]
    [InlineData("y")]
    [InlineData("yes")]
    [InlineData(" Y ")]
    [InlineData("YES")]
    public async Task AYes_RunsTheTarget(string answer)
    {
        var ran = new Ran();
        var prompt = new ScriptedPrompt(true, answer);

        var (exitCode, _, _) = await RunAsync(DeployWorkflow(ran, prompt), "--target", "deploy");

        Assert.Equal(0, exitCode);
        Assert.Equal(["build", "deploy"], ran.Targets);
        Assert.Equal(["Run 'deploy'? [y/N] "], prompt.Questions);
    }

    [Theory]
    [InlineData("n")]
    [InlineData("")]
    [InlineData("yep")]
    [InlineData(null)]
    public async Task AnythingElse_RunsNothing_NotEvenItsDependencies(string? answer)
    {
        var ran = new Ran();

        var (exitCode, output, _) = await RunAsync(DeployWorkflow(ran, new ScriptedPrompt(true, answer)), "--target", "deploy");

        Assert.Equal(Workflow.CancelledExitCode, exitCode);
        Assert.Empty(ran.Targets);
        Assert.Contains("'deploy' wasn't confirmed, so nothing ran.", output);
    }

    [Fact]
    public async Task TheMessage_IsShownWithVariablesExpanded()
    {
        var prompt = new ScriptedPrompt(true, "y");

        await RunAsync(DeployWorkflow(new Ran(), prompt, "Deploy to $(environment)?"), "--target", "deploy");

        Assert.Equal(["Deploy to production? Run 'deploy'? [y/N] "], prompt.Questions);
    }

    [Fact]
    public async Task AMessageNamingAnUnknownVariable_IsShownAsWritten()
    {
        var prompt = new ScriptedPrompt(true, "y");

        await RunAsync(DeployWorkflow(new Ran(), prompt, "Deploy $(version)?"), "--target", "deploy");

        Assert.Equal(["Deploy $(version)? Run 'deploy'? [y/N] "], prompt.Questions);
    }

    [Fact]
    public async Task ASecretInTheMessage_IsRedacted()
    {
        var prompt = new ScriptedPrompt(true, "y");
        var workflow = DeployWorkflow(new Ran(), prompt, "Deploy with $(token)?").WithSecret("token", "hunter2-token");

        await RunAsync(workflow, "--target", "deploy");

        Assert.DoesNotContain("hunter2-token", prompt.Questions[0]);
        Assert.Contains("***", prompt.Questions[0]);
    }

    [Fact]
    public async Task OnlyTargetsInTheRun_Ask()
    {
        var ran = new Ran();
        var prompt = new ScriptedPrompt(true);

        var (exitCode, _, _) = await RunAsync(DeployWorkflow(ran, prompt), "--target", "build");

        Assert.Equal(0, exitCode);
        Assert.Empty(prompt.Questions);
        Assert.Equal(["build"], ran.Targets);
    }

    [Fact]
    public async Task SeveralTargets_AreAskedInOrder_AndOneNoRunsNothing()
    {
        var ran = new Ran();
        var prompt = new ScriptedPrompt(true, "y", "n");
        var workflow = new Workflow("test")
            .Target("migrate", t => t.RequireConfirmation().Step("migrate", _ => ran.Targets.Add("migrate")))
            .Target("deploy", t => t.DependsOn("migrate").RequireConfirmation().Step("deploy", _ => ran.Targets.Add("deploy")));
        workflow.ConfirmationPrompt = prompt;

        var (exitCode, _, _) = await RunAsync(workflow, "--target", "deploy");

        Assert.Equal(Workflow.CancelledExitCode, exitCode);
        Assert.Equal(["Run 'migrate'? [y/N] ", "Run 'deploy'? [y/N] "], prompt.Questions);
        Assert.Empty(ran.Targets);
    }

    [Fact]
    public async Task WhereNobodyCanAnswer_TheRunFailsAtOnce_WithoutAsking()
    {
        var ran = new Ran();
        var prompt = new ScriptedPrompt(false, "y");

        var (exitCode, output, _) = await RunAsync(DeployWorkflow(ran, prompt), "--target", "deploy");

        Assert.Equal(1, exitCode);
        Assert.Empty(prompt.Questions);
        Assert.Empty(ran.Targets);
        Assert.Contains("'deploy' needs confirmation, and nobody can answer here (input isn't a console). Pass --yes to run it.", output);
    }

    [Theory]
    [InlineData("TF_BUILD", "True")]
    [InlineData("GITHUB_ACTIONS", "true")]
    public async Task InCI_TheRunFailsAtOnce_EvenWithAConsole(string variable, string value)
    {
        var ran = new Ran();
        var prompt = new ScriptedPrompt(true, "y");
        Environment.SetEnvironmentVariable(variable, value);
        try
        {
            var (exitCode, output, _) = await RunAsync(DeployWorkflow(ran, prompt), "--target", "deploy", "--ci", "none");

            Assert.Equal(1, exitCode);
            Assert.Empty(prompt.Questions);
            Assert.Empty(ran.Targets);
            Assert.Contains("(this is a CI run)", output);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public async Task ACiOutputFormat_OnALocalConsole_StillAsks()
    {
        var prompt = new ScriptedPrompt(true, "y");

        var (exitCode, _, _) = await RunAsync(DeployWorkflow(new Ran(), prompt), "--target", "deploy", "--ci", "azure", "--no-ci-summary");

        Assert.Equal(0, exitCode);
        Assert.Single(prompt.Questions);
    }

    [Theory]
    [InlineData("--yes")]
    [InlineData("-y")]
    public async Task Yes_RunsWithoutAsking_AndSaysSo(string yes)
    {
        var ran = new Ran();
        var prompt = new ScriptedPrompt(false);

        var (exitCode, _, logger) = await RunAsync(DeployWorkflow(ran, prompt), "--target", "deploy", yes);

        Assert.Equal(0, exitCode);
        Assert.Empty(prompt.Questions);
        Assert.Equal(["build", "deploy"], ran.Targets);
        Assert.Contains(logger.Messages, m => m.Contains("Target 'deploy' needs confirmation: --yes confirmed it."));
    }

    [Fact]
    public async Task ADryRun_DoesntAsk_ButSaysWhatWould()
    {
        var prompt = new ScriptedPrompt(true);

        var (exitCode, output, _) = await RunAsync(DeployWorkflow(new Ran(), prompt), "--target", "deploy", "--dry-run");

        Assert.Equal(0, exitCode);
        Assert.Empty(prompt.Questions);
        Assert.Contains("Asks before running: 'deploy' (--yes runs them without asking)", output);
    }

    [Fact]
    public async Task List_ShowsWhichTargetsAsk()
    {
        var workflow = DeployWorkflow(new Ran(), new ScriptedPrompt(true));

        var list = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--list"]));
        var json = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--list", "--json"]));

        Assert.Contains("[depends on: build] [asks first]", list);
        using var document = JsonDocument.Parse(json);
        var targets = document.RootElement.GetProperty("targets").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("confirm").GetBoolean());
        Assert.False(targets["build"]);
        Assert.True(targets["deploy"]);
    }

    [Fact]
    public void RequireConfirmation_CantBeUsedInFinally()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new Workflow("test").Target("a", t => t.Step("x", _ => { }).Finally(f => f.RequireConfirmation())));
    }

    [Theory]
    [InlineData("true", "Run 'deploy'? [y/N] ")]
    [InlineData("\"Deploy to $(environment)?\"", "Deploy to production? Run 'deploy'? [y/N] ")]
    public async Task AJsonProject_AsksWithConfirm(string confirm, string question)
    {
        var prompt = new ScriptedPrompt(true, "y");
        var workflow = LoadJson($$"""
            {
              "variables": { "environment": "production" },
              "targets": {
                "deploy": { "confirm": {{confirm}}, "steps": [{ "task": "noop" }] }
              }
            }
            """);
        workflow.ConfirmationPrompt = prompt;

        var (exitCode, _, _) = await RunAsync(workflow, "--target", "deploy");

        Assert.Equal(0, exitCode);
        Assert.Equal([question], prompt.Questions);
    }

    [Fact]
    public async Task AJsonProject_WithConfirmFalse_DoesntAsk()
    {
        var prompt = new ScriptedPrompt(true);
        var workflow = LoadJson("""{ "targets": { "deploy": { "confirm": false, "steps": [{ "task": "noop" }] } } }""");
        workflow.ConfirmationPrompt = prompt;

        var (exitCode, _, _) = await RunAsync(workflow, "--target", "deploy");

        Assert.Equal(0, exitCode);
        Assert.Empty(prompt.Questions);
    }

    [Fact]
    public void AJsonProject_RejectsAnotherKindOfConfirm()
    {
        var ex = Assert.Throws<LoomException>(() => LoadJson("""{ "targets": { "deploy": { "confirm": 1, "steps": [{ "task": "noop" }] } } }"""));

        Assert.Contains("'confirm' must be true, false or the question to ask", ex.Message);
    }

    private sealed class NoopTask : ITask
    {
        public string Name => "noop";

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static Workflow LoadJson(string json)
    {
        var directory = Directory.CreateTempSubdirectory("loom-confirm-").FullName;
        try
        {
            var path = Path.Combine(directory, "build.loom.json");
            File.WriteAllText(path, json);
            return Workflow.FromProject(LoomProjectLoader.Load(path), new TaskRegistry([new NoopTask()]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
