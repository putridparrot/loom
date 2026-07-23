namespace Loom.Core;

public interface ITaskRegistry
{
    ITask Resolve(string taskName);

    IReadOnlyCollection<string> AvailableTaskNames { get; }
}

/// <summary>
/// Looks tasks up by the name used in project files. Built via DI: registering an
/// additional <see cref="ITask"/> implementation is all a new pluggable task needs to do.
/// </summary>
public sealed class TaskRegistry : ITaskRegistry
{
    private readonly Dictionary<string, ITask> _tasksByName;

    public TaskRegistry(IEnumerable<ITask> tasks)
    {
        _tasksByName = new Dictionary<string, ITask>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            if (!_tasksByName.TryAdd(task.Name, task))
            {
                throw new LoomException($"Two tasks are registered with the same name '{task.Name}'.");
            }
        }
    }

    public IReadOnlyCollection<string> AvailableTaskNames => _tasksByName.Keys;

    public ITask Resolve(string taskName) =>
        _tasksByName.TryGetValue(taskName, out var task)
            ? task
            : throw new LoomException(
                $"No task registered with name '{taskName}'. Available tasks: {string.Join(", ", _tasksByName.Keys.Order())}");
}
