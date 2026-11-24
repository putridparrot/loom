namespace Loom.Core.Tests;

/// <summary>A trivial <see cref="ITask"/> that remembers the contexts it was invoked with, for use across the test suite.</summary>
internal sealed class RecordingTask(string name, Action<StepContext>? onExecute = null) : ITask
{
    public List<StepContext> Invocations { get; } = [];

    public string Name { get; } = name;

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        lock (Invocations)
        {
            Invocations.Add(context);
        }

        onExecute?.Invoke(context);
        return Task.CompletedTask;
    }
}
