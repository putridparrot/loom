using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Loom.Core;

/// <summary>
/// Expands <c>$(name)</c> tokens against a variable set — the same token syntax MSBuild
/// and Azure DevOps pipelines use, so project files read naturally alongside YAML pipelines.
/// <c>$$(name)</c> is the text <c>$(name)</c> itself, e.g. for an MSBuild property passed to a tool.
/// </summary>
public static partial class VariableExpander
{
    public static string Expand(string input, IReadOnlyDictionary<string, string> variables) =>
        TokenPattern().Replace(input, match =>
        {
            var name = match.Groups[2].Value;
            if (match.Groups[1].Length > 0)
            {
                return $"$({name})";
            }

            return variables.TryGetValue(name, out var value)
                ? value
                : throw new LoomException($"Variable '{name}' referenced in \"{input}\" is not defined. To pass the text itself, write $$({name}).{HookFileList.Hint(name)}");
        });

    /// <summary>
    /// Expands the <c>$(name)</c> tokens in the values of the variables named in <paramref name="templated"/>,
    /// which may refer to each other in any order. Other values are used as they are, never expanded.
    /// </summary>
    /// <param name="only">When given, resolve just these and what they refer to, leaving the rest.</param>
    /// <exception cref="LoomException">A value refers to a variable that isn't there, or variables refer to each other in a loop.</exception>
    internal static void ResolveReferences(ConcurrentDictionary<string, string> variables, IEnumerable<string> templated, IEnumerable<string>? only = null)
    {
        var pending = new HashSet<string>(templated, StringComparer.OrdinalIgnoreCase);
        var resolving = new List<string>();

        foreach (var name in (only ?? pending).ToList())
        {
            Resolve(name);
        }

        void Resolve(string name)
        {
            if (!pending.Contains(name))
            {
                return;
            }

            var loopStart = resolving.FindIndex(item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase));
            if (loopStart >= 0)
            {
                throw new LoomException($"Variables refer to each other in a loop: {string.Join(" -> ", resolving.Skip(loopStart).Append(name))}.");
            }

            resolving.Add(name);
            variables[name] = TokenPattern().Replace(variables[name], match =>
            {
                var reference = match.Groups[2].Value;
                if (match.Groups[1].Length > 0)
                {
                    return $"$({reference})";
                }

                Resolve(reference);
                return variables.TryGetValue(reference, out var value)
                    ? value
                    : throw new LoomException(
                        $"'{name}' refers to $({reference}), which isn't defined when the run starts. A variable can use other variables and parameters; " +
                        $"for a value a step sets, use $({reference}) in the step itself. To keep the text, write $$({reference}).");
            });
            resolving.RemoveAt(resolving.Count - 1);
            pending.Remove(name);
        }
    }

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
        IReadOnlyDictionary<string, string> variables) => ExpandLists(lists, variables, hookFiles: null);

    internal static Dictionary<string, IReadOnlyList<string>> ExpandLists(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? lists,
        IReadOnlyDictionary<string, string> variables,
        IReadOnlyList<string>? hookFiles)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, items) in lists ?? new Dictionary<string, IReadOnlyList<string>>())
        {
            result[key] = items.SelectMany(item => HookFileList.ExpandItem(item, hookFiles, variables)).ToList();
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

    /// <summary>The names of the variables <paramref name="input"/> refers to, leaving out escaped <c>$$(name)</c> text.</summary>
    internal static IEnumerable<string> References(string input) =>
        TokenPattern().Matches(input).Where(match => match.Groups[1].Length == 0).Select(match => match.Groups[2].Value);

    // Group 1 is the escaping second "$", if any; group 2 is the name.
    [GeneratedRegex(@"\$(\$?)\(([^)]+)\)")]
    private static partial Regex TokenPattern();
}
