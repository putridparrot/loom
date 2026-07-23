using Loom.Core;
using Microsoft.Extensions.Logging;

namespace LoomSamplePlugin;

/// <summary>
/// A trivial task proving the plugin mechanism end-to-end: logs a greeting and stores it as
/// a workflow variable. Everything it needs (<see cref="ITask"/>, <see cref="StepContext"/>)
/// comes from the <c>Loom.Core</c> package - nothing here references Loom's own source.
/// </summary>
public sealed class GreetingTask : ITask
{
    public string Name => "greet";

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var name = context.GetInput("name", "world");
        var greeting = $"Hello, {name}! (from a Loom plugin)";

        context.Workflow.Logger.LogInformation("{Greeting}", greeting);
        context.Workflow.Variables["greeting"] = greeting;

        return Task.CompletedTask;
    }
}
