using Loom.Core;
using Microsoft.Extensions.Logging;

namespace LoomSamplePlugin;

/// <summary>
/// A trivial task proving the plugin mechanism end-to-end: logs a greeting and stores it as
/// a workflow variable. Everything it needs (<see cref="ITask"/>, <see cref="TaskOptions"/>)
/// comes from the <c>LoomRunner.Core</c> package - nothing here references Loom's own source.
/// </summary>
[TaskDescription("Logs a greeting and stores it in the greeting variable.")]
public sealed class GreetingTask : ITask, ISetsVariables
{
    // The prefix keeps the name from clashing with a built-in task's, now or in a later version of Loom.
    public string Name => "sample-greet";

    /// <summary>Who to greet; the input is named <c>name</c>. Defaults to "world".</summary>
    [TaskInput(Name = "name", Description = "Who to greet. Defaults to world.")]
    public InputString Person { get; init; }

    /// <summary>Tells <c>--dry-run</c> that a later step can use <c>$(greeting)</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs) => ["greeting"];

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        // Naming every input this task takes makes a misspelled one an error, as with built-in tasks.
        var options = new TaskOptions(context, "name");
        var name = options.GetOptional("name", Person) ?? "world";
        var greeting = $"Hello, {name}! (from a Loom plugin)";

        context.Workflow.Logger.LogInformation("{Greeting}", greeting);
        context.Workflow.SetVariable("greeting", greeting);

        return Task.CompletedTask;
    }
}
