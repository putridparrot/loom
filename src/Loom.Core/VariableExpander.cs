using System.Text.RegularExpressions;

namespace Loom.Core;

/// <summary>
/// Expands <c>$(name)</c> tokens against a variable set — the same token syntax MSBuild
/// and Azure DevOps pipelines use, so project files read naturally alongside YAML pipelines.
/// </summary>
public static partial class VariableExpander
{
    public static string Expand(string input, IReadOnlyDictionary<string, string> variables) =>
        TokenPattern().Replace(input, match =>
        {
            var name = match.Groups[1].Value;
            return variables.TryGetValue(name, out var value)
                ? value
                : throw new LoomException($"Variable '{name}' referenced in \"{input}\" is not defined.");
        });

    public static Dictionary<string, string> ExpandAll(
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string> variables)
    {
        var result = new Dictionary<string, string>(values.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            result[key] = Expand(value, variables);
        }

        return result;
    }

    /// <summary>Expands every item of every list on its own, so a value never splits or merges items.</summary>
    public static Dictionary<string, IReadOnlyList<string>> ExpandLists(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? lists,
        IReadOnlyDictionary<string, string> variables)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, items) in lists ?? new Dictionary<string, IReadOnlyList<string>>())
        {
            result[key] = items.Select(item => Expand(item, variables)).ToList();
        }

        return result;
    }

    /// <summary>
    /// Like <see cref="Expand"/>, but tolerant of an undefined variable: returns <paramref name="input"/>
    /// unexpanded instead of throwing. For dry-run listings, where a token might reference a
    /// variable an earlier step would only set at runtime (e.g. via <c>captureStdoutAs</c>) -
    /// nothing has actually executed yet, so that value genuinely isn't known.
    /// </summary>
    public static string ExpandOrDefault(string input, IReadOnlyDictionary<string, string> variables)
    {
        try
        {
            return Expand(input, variables);
        }
        catch (LoomException)
        {
            return input;
        }
    }

    [GeneratedRegex(@"\$\(([^)]+)\)")]
    private static partial Regex TokenPattern();
}
