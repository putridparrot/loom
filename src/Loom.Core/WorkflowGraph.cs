using System.Text;

namespace Loom.Core;

public sealed partial class Workflow
{
    /// <summary>
    /// What <c>--graph</c> prints: the targets as a Mermaid flowchart, with an arrow from each
    /// dependency to the target that needs it, so arrows follow the order things run in. With
    /// <c>--target</c> (and <c>--skip</c>, <c>--no-deps</c>), only the targets that run would be in
    /// the plan; without, every target. The default target is marked.
    /// </summary>
    /// <exception cref="LoomException">An unknown target, or a dependency cycle.</exception>
    internal string Graph(RunArguments options)
    {
        var included = options.Targets.Count > 0
            ? ResolveWaves(options).SelectMany(wave => wave).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : _targets.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Ids rather than names, which may hold characters Mermaid gives a meaning to.
        var targets = _targets.Values.Where(target => included.Contains(target.Name)).ToList();
        var ids = targets.Select((target, index) => (target.Name, Id: $"t{index}"))
            .ToDictionary(entry => entry.Name, entry => entry.Id, StringComparer.OrdinalIgnoreCase);
        var defaultName = DefaultTargetForList();

        var graph = new StringBuilder();
        graph.Append("flowchart LR\n");
        foreach (var target in targets)
        {
            var isDefault = string.Equals(target.Name, defaultName, StringComparison.OrdinalIgnoreCase);
            var label = Escape(target.Name) + (isDefault ? " (default)" : "");
            if (target.DescriptionText is { Length: > 0 } description)
            {
                // <br/> is the one tag every Mermaid renderer keeps, GitHub's included.
                label += $"<br/>{Escape(description)}";
            }

            graph.Append($"  {ids[target.Name]}[\"{label}\"]\n");
        }

        foreach (var target in targets)
        {
            foreach (var dependency in target.Dependencies.Where(ids.ContainsKey))
            {
                graph.Append($"  {ids[dependency]} --> {ids[target.Name]}\n");
            }
        }

        if (defaultName is not null && ids.TryGetValue(defaultName, out var defaultId))
        {
            graph.Append("  classDef defaultTarget stroke-width:3px\n");
            graph.Append($"  class {defaultId} defaultTarget\n");
        }

        return graph.ToString();

        // Mermaid's own entity codes, so a quote or angle bracket can't end the label or start a tag.
        static string Escape(string text) => text
            .Replace("#", "#35;", StringComparison.Ordinal)
            .Replace("\"", "#quot;", StringComparison.Ordinal)
            .Replace("<", "#lt;", StringComparison.Ordinal)
            .Replace(">", "#gt;", StringComparison.Ordinal);
    }
}
