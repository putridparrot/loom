namespace Loom.Core;

/// <summary>Wraps an inline lambda as an <see cref="ITask"/> so a <see cref="Workflow"/> step can be plain C# without a dedicated task class.</summary>
internal sealed class DelegateTask(string name, Func<StepContext, CancellationToken, Task> action) : ITask
{
    public string Name => name;

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => action(context, cancellationToken);
}
