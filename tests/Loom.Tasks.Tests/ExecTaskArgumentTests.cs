using Loom.Core;

namespace Loom.Tasks.Tests;

public class ExecTaskArgumentTests
{
    [Fact]
    public async Task Arguments_AVariableStaysOneArgumentWhateverItContains()
    {
        IReadOnlyList<string>? resolved = null;
        var workflow = new Workflow("test")
            .WithVariable("message", "two \"quoted\" words")
            .WithVariable("empty", "")
            .Step("exec", new CapturingTask(ctx => resolved = ExecTask.ResolveArguments(ctx)), s => s
                .Input("arguments", "commit -m $(message) --tag=$(message) \"literal words\" $(empty)"));

        Assert.Equal(0, await workflow.RunAsync([]));

        Assert.Equal(["commit", "-m", "two \"quoted\" words", "--tag=two \"quoted\" words", "literal words", ""], resolved);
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
