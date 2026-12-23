using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Testing.Tests;

public class TaskHarnessTests
{
    [Fact]
    public void TheContext_ExpandsInputsFromVariablesAndKeepsTheRawOnes()
    {
        var context = new TaskHarness()
            .WithVariable("version", "1.2.3")
            .WithInput("tag", "app:$(version)")
            .WithInput("tags", ["app:$(version)", "app:latest"])
            .CreateContext();

        Assert.Equal("app:1.2.3", context.Inputs["tag"]);
        Assert.Equal("app:$(version)", context.RawInputs["tag"]);
        Assert.Equal(["app:1.2.3", "app:latest"], context.ListInputs["tags"]);
    }

    [Fact]
    public void TheContext_RejectsAnUndefinedVariableAsARunWould() =>
        Assert.Contains("'missing'", Assert.Throws<LoomException>(() => new TaskHarness().WithInput("x", "$(missing)").CreateContext()).Message);

    [Fact]
    public void AnInputGivenAgain_ReplacesTheEarlierOneWhetherSingleOrList()
    {
        var context = new TaskHarness().WithInput("x", ["a"]).WithInput("x", "b").CreateContext();

        Assert.Equal("b", context.Inputs["x"]);
        Assert.False(context.ListInputs.ContainsKey("x"));
    }

    [Fact]
    public void TheContext_UsesTheHarnessDirectoryNameAndOverrides()
    {
        var directory = Path.Combine(Path.GetTempPath(), "harness");
        var context = new TaskHarness("Deploy").InDirectory(directory).WithOverride("environment", "prod").CreateContext();

        Assert.Equal("Deploy", context.DisplayName);
        Assert.Equal(Path.GetFullPath(directory), context.Workflow.WorkingDirectory);
        Assert.Equal("prod", context.Workflow.VariableOverrides["environment"]);
        Assert.Equal("prod", context.Workflow.Variables["environment"]);
    }

    [Fact]
    public async Task Secrets_AreRedactedFromTheLogIncludingOnesTheTaskSets()
    {
        var harness = new TaskHarness().WithSecret("token", "abc123secret").WithSecret("produced");

        await harness.RunAsync(new InlineTask(context =>
        {
            Assert.True(context.Workflow.IsSecret("token"));
            context.Workflow.Logger.LogInformation("Using abc123secret");
            context.Workflow.Variables["produced"] = "fresh-value-9";
            context.Workflow.Logger.LogInformation("Made fresh-value-9");
        }));

        Assert.Equal(["Using ***", "Made ***"], harness.Logger.Messages);
        Assert.Equal("fresh-value-9", harness.Variables["produced"]);
    }

    [Fact]
    public async Task ASecretTheTaskMakes_IsRememberedAndRedacted()
    {
        var harness = new TaskHarness().WithSecret("given");

        await harness.RunAsync(new InlineTask(context =>
        {
            context.Workflow.SetSecret("fetched", "vault-value-7");
            context.Workflow.Logger.LogInformation("Got vault-value-7");
        }));

        Assert.Equal(["Got ***"], harness.Logger.Messages);
        Assert.Equal("vault-value-7", harness.Variables["fetched"]);
        Assert.True(harness.IsSecret("fetched"));
        Assert.True(harness.IsSecret("given"));
        Assert.False(harness.IsSecret("other"));
    }

    [Fact]
    public async Task ProcessesTheTaskStarts_GoToTheFake()
    {
        var harness = new TaskHarness().InDirectory(Path.GetTempPath());
        harness.Processes.RespondToProgram("git", output: "abc123");

        await harness.RunAsync(new InlineTask(async context =>
        {
            var output = new System.Text.StringBuilder();
            await ProcessRunner.RunCheckedAsync(context, "git rev-parse", "git", ["rev-parse", "HEAD"], new ProcessRunOptions { CapturedOutput = output }, CancellationToken.None);
            context.Workflow.Variables["sha"] = output.ToString().Trim();
        }));

        Assert.Equal(["git rev-parse HEAD"], harness.Processes.CommandLines);
        Assert.Equal(Path.GetFullPath(Path.GetTempPath()), harness.Processes.Single.WorkingDirectory);
        Assert.Equal("abc123", harness.Variables["sha"]);
        Assert.Contains("abc123", harness.Logger.MessagesAt(LogLevel.Information));
    }

    [Fact]
    public async Task AFailingProcess_FailsTheTaskWithTheStepName()
    {
        var harness = new TaskHarness("Tag release");
        harness.Processes.RespondToAll(exitCode: 128);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new InlineTask(context =>
            ProcessRunner.RunCheckedAsync(context, "git tag", "git", ["tag", "v1"], null, CancellationToken.None))));

        Assert.Equal("Step 'Tag release': 'git tag' exited with code 128.", ex.Message);
    }

    private sealed class InlineTask(Func<StepContext, Task> run) : ITask
    {
        public InlineTask(Action<StepContext> run)
            : this(context =>
            {
                run(context);
                return Task.CompletedTask;
            })
        {
        }

        public string Name => "inline";

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => run(context);
    }
}
