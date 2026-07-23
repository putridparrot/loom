namespace Loom.Core.Tests;

/// <summary>An <see cref="ITask"/> that throws for its first <paramref name="failuresBeforeSuccess"/> invocations, then succeeds.</summary>
internal sealed class FlakyTask(string name, int failuresBeforeSuccess) : ITask
{
    public int Attempts { get; private set; }

    public string Name { get; } = name;

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        Attempts++;
        if (Attempts <= failuresBeforeSuccess)
        {
            throw new LoomTaskException($"transient failure on attempt {Attempts}");
        }

        return Task.CompletedTask;
    }
}
