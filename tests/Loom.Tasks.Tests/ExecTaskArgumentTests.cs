using Loom.Core;

namespace Loom.Tasks.Tests;

public class ExecTaskArgumentTests
{
    [Fact]
    public async Task Arguments_AVariableStaysOneArgumentWhateverItContains()
    {
        var resolved = await ResolveAsync(new ExecTask(), s => s
            .Input("arguments", "commit -m $(message) --tag=$(message) \"literal words\" $(empty)"));

        Assert.Equal(["commit", "-m", "two \"quoted\" words", "--tag=two \"quoted\" words", "literal words", ""], resolved);
    }

    [Fact]
    public async Task Arguments_AListIsPassedAsIsWithoutSplitting()
    {
        var resolved = await ResolveAsync(new ExecTask(), s => s
            .Input("arguments", ["commit", "-m", "$(message)", "has spaces", "", "\"quotes\""]));

        Assert.Equal(["commit", "-m", "two \"quoted\" words", "has spaces", "", "\"quotes\""], resolved);
    }

    [Fact]
    public async Task Arguments_TheListPropertyIsPassedAsIsWithoutSplitting()
    {
        var resolved = await ResolveAsync(new ExecTask { Arguments = ["commit", "-m", "$(message)", "has spaces"] });

        Assert.Equal(["commit", "-m", "two \"quoted\" words", "has spaces"], resolved);
    }

    [Fact]
    public async Task Arguments_FromAJsonArray()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{ "steps": [ { "task": "exec", "inputs": { "arguments": ["a b", "$(message)", 3, true] } } ] }""");
            var step = Assert.Single(LoomProjectLoader.Load(path).Steps);

            var resolved = await ResolveAsync(new ExecTask(), s => s.Input("arguments", step.ListInputs["arguments"]));

            Assert.Equal(["a b", "two \"quoted\" words", "3", "true"], resolved);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task<IReadOnlyList<string>?> ResolveAsync(ExecTask exec, Action<StepInputs>? configure = null)
    {
        IReadOnlyList<string>? resolved = null;
        var workflow = new Workflow("test")
            .WithVariable("message", "two \"quoted\" words")
            .WithVariable("empty", "")
            .Step("exec", new CapturingTask(ctx => resolved = exec.ResolveArguments(ctx)), configure);

        Assert.Equal(0, await workflow.RunAsync([]));
        return resolved;
    }

    private sealed class CapturingTask(Action<StepContext> capture) : ITask
    {
        public string Name => "capture";

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
        {
            capture(context);
            return Task.CompletedTask;
        }
    }
}
