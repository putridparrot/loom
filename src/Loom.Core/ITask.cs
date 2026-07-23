namespace Loom.Core;

/// <summary>
/// A pluggable unit of work that a Loom project's workflow can invoke by name.
/// Implementations are registered once (see <see cref="ITaskRegistry"/>) and can be
/// reused across any number of steps and projects.
/// </summary>
public interface ITask
{
    /// <summary>The task-type name referenced from a project file's <c>"task"</c> field, e.g. "dotnet-build".</summary>
    string Name { get; }

    Task ExecuteAsync(StepContext context, CancellationToken cancellationToken);
}
