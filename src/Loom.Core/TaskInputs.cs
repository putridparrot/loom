using System.Reflection;

namespace Loom.Core;

/// <summary>
/// Describes a task option property for <c>loom tasks</c> and <c>loom schema</c>. Without it, a
/// property's input name is its own name in camelCase, the input is optional and has no description.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class TaskInputAttribute : Attribute
{
    /// <summary>The input's name in <c>"inputs"</c>, when it isn't the property's name in camelCase (e.g. <c>tag</c> for <c>Tags</c>).</summary>
    public string? Name { get; init; }

    /// <summary>The task fails when the input isn't given.</summary>
    public bool Required { get; init; }

    /// <summary>
    /// What the input does, for people writing a project file: shown by <c>loom tasks &lt;name&gt;</c>
    /// and in editors through the schema. One or two sentences, including the default if there is one.
    /// </summary>
    public string? Description { get; init; }
}

/// <summary>
/// What a task does, in a sentence or two, for <c>loom tasks</c> and editors (through <c>loom schema</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class TaskDescriptionAttribute(string description) : Attribute
{
    public string Description { get; } = description;
}

/// <summary>What kind of value an input takes, from the type of its option property.</summary>
public enum TaskInputKind
{
    /// <summary><see cref="InputString"/>: one value.</summary>
    Text,

    /// <summary><c>bool?</c>: true or false.</summary>
    Flag,

    /// <summary><c>int?</c>: a whole number.</summary>
    Number,

    /// <summary><c>IReadOnlyList&lt;InputString&gt;</c>: a list, or a single string as a one-item list.</summary>
    List,

    /// <summary><c>IReadOnlyList&lt;int&gt;</c>: a list of whole numbers.</summary>
    NumberList,
}

/// <summary>One input a task accepts.</summary>
public sealed record TaskInputDescriptor(string Name, TaskInputKind Kind, bool Required, string? Description = null);

public static class TaskInputs
{
    /// <summary>The task's <see cref="TaskDescriptionAttribute"/> text, or null when it has none.</summary>
    public static string? DescriptionOf(ITask task) =>
        task.GetType().GetCustomAttribute<TaskDescriptionAttribute>()?.Description;

    /// <summary>
    /// The inputs a task accepts, read from its public option properties (see the typed task options
    /// in the README), in declaration order. Empty for a task that has none, such as one that only
    /// reads string inputs: what it accepts can't be known without running it.
    /// </summary>
    public static IReadOnlyList<TaskInputDescriptor> Describe(ITask task) =>
        DescribeWithProperties(task).Select(input => input.Descriptor).ToList();

    /// <summary>Like <see cref="Describe"/>, with the property each input comes from.</summary>
    internal static IReadOnlyList<(TaskInputDescriptor Descriptor, PropertyInfo Property)> DescribeWithProperties(ITask task)
    {
        var inputs = new List<(TaskInputDescriptor, PropertyInfo)>();

        foreach (var property in task.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.SetMethod is not { IsPublic: true } || KindOf(property.PropertyType) is not { } kind)
            {
                continue;
            }

            var attribute = property.GetCustomAttribute<TaskInputAttribute>();
            var name = attribute?.Name ?? char.ToLowerInvariant(property.Name[0]) + property.Name[1..];
            inputs.Add((new TaskInputDescriptor(name, kind, attribute?.Required ?? false, attribute?.Description), property));
        }

        return inputs;
    }

    private static TaskInputKind? KindOf(Type type) =>
        type == typeof(InputString) ? TaskInputKind.Text
        : type == typeof(bool?) ? TaskInputKind.Flag
        : type == typeof(int?) ? TaskInputKind.Number
        : type == typeof(IReadOnlyList<InputString>) ? TaskInputKind.List
        : type == typeof(IReadOnlyList<int>) ? TaskInputKind.NumberList
        : null;
}
