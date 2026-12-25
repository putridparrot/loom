using System.Runtime.Loader;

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
/// <remarks>
/// A name that more than one task has is an error only when it's looked up, so a clash doesn't stop
/// a workflow that uses neither task. Neither is picked, since it could be the wrong one.
/// </remarks>
public sealed class TaskRegistry : ITaskRegistry
{
    private readonly Dictionary<string, ITask> _tasksByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _clashes = new(StringComparer.OrdinalIgnoreCase);

    public TaskRegistry(IEnumerable<ITask> tasks)
    {
        foreach (var sameName in tasks.GroupBy(task => task.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (sameName.Count() == 1)
            {
                _tasksByName.Add(sameName.Key, sameName.Single());
            }
            else
            {
                _clashes.Add(sameName.Key, DescribeClash([.. sameName]));
            }
        }
    }

    /// <summary>The names a step can use, without those that more than one task has.</summary>
    public IReadOnlyCollection<string> AvailableTaskNames => _tasksByName.Keys;

    /// <summary>The tasks a step can use.</summary>
    internal IReadOnlyCollection<ITask> Tasks => _tasksByName.Values;

    /// <summary>For each name that more than one task has, which tasks they are and how to fix it.</summary>
    internal IReadOnlyCollection<string> Clashes => _clashes.Values;

    /// <summary>Whether any task has the name, even if more than one does.</summary>
    internal bool HasName(string taskName) => _tasksByName.ContainsKey(taskName) || _clashes.ContainsKey(taskName);

    /// <exception cref="LoomException">No task has the name, or more than one does.</exception>
    public ITask Resolve(string taskName) =>
        _tasksByName.TryGetValue(taskName, out var task) ? task
        : _clashes.TryGetValue(taskName, out var clash) ? throw new LoomException(clash)
        : throw new LoomException(
            $"No task registered with name '{taskName}'. Available tasks: {string.Join(", ", _tasksByName.Keys.Order())}");

    private static string DescribeClash(List<ITask> tasks)
    {
        var name = tasks[0].Name;
        var ignoringCase = tasks.Any(task => task.Name != name) ? ", ignoring case" : "";
        var rename = tasks.Any(IsPlugin) && !tasks.All(IsPlugin) ? "Rename the plugin's task" : "Rename one of them";
        return $"More than one task is called '{name}'{ignoringCase}: {string.Join(" and ", tasks.Select(Describe))}. " +
            $"{rename}, with a prefix of your own such as 'my-{name.ToLowerInvariant()}'.";
    }

    private static string Describe(ITask task)
    {
        var assembly = task.GetType().Assembly;
        var assemblyName = assembly.GetName().Name ?? "";
        var from = IsPlugin(task) ? assembly.Location
            : assemblyName.StartsWith("Loom.Tasks", StringComparison.Ordinal) ? "built in"
            : assemblyName;
        return $"{task.GetType().FullName} ({from})";
    }

    private static bool IsPlugin(ITask task) => AssemblyLoadContext.GetLoadContext(task.GetType().Assembly) is PluginLoadContext;
}
