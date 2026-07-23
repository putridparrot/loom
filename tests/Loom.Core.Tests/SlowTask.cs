namespace Loom.Core.Tests;

/// <summary>An <see cref="ITask"/> that waits for <paramref name="delay"/>, observing cancellation - for exercising step timeouts.</summary>
internal sealed class SlowTask(string name, TimeSpan delay) : ITask
{
    public int Attempts { get; private set; }

    public string Name { get; } = name;

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        Attempts++;
        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
    }
}
