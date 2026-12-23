using Loom.Core;

namespace Loom.Tasks;

internal static class TaskOptionsExtensions
{
    /// <summary>
    /// An option that may be set to an empty value, unlike <see cref="TaskOptions.GetOptional"/>,
    /// which treats empty as unset. Null only when it isn't given at all.
    /// </summary>
    public static string? GetAllowingEmpty(this TaskOptions options, StepContext context, string name, InputString property)
    {
        if (options.GetOptional(name, property) is { } value)
        {
            return value;
        }

        if (property.Template is not null)
        {
            return VariableExpander.Expand(property.Template, context.Workflow.Variables);
        }

        return context.Inputs.TryGetValue(name, out var input) ? input : null;
    }
}
